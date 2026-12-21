namespace SAV.Core;

public sealed record VerificationOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(150);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Consecutive identical readings required before deciding. A single reading
    /// can be torn.
    /// </summary>
    public int StableReads { get; init; } = 3;

    /// <summary>
    /// How long "nobody signed in" must persist before it counts as a real
    /// prompt. Measured on real Steam: the not-signed-in state is normal for
    /// 2-4 seconds during <i>every</i> successful start, so deciding on the
    /// first such reading reports false failures.
    /// </summary>
    public TimeSpan NotSignedInDwell { get; init; } = TimeSpan.FromSeconds(25);

    /// <summary>Shorter dwell for a target that will never sign in anyway.</summary>
    public TimeSpan OfflineDwell { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>
    /// After the offline dwell expires, how much longer to keep watching for
    /// Steam's login record before giving up and reporting "could not tell".
    ///
    /// <para>The one real measurement put Steam's write about three seconds
    /// after the client process started, comfortably inside
    /// <see cref="OfflineDwell"/>. But that is a single machine, and the
    /// evidence was originally checked exactly ONCE, the instant the dwell
    /// expired: on a slower machine a write arriving a second late would have
    /// made every offline switch unverifiable for ever. Polling costs one
    /// file read per tick and the switch ends the moment the record appears,
    /// so this only extends the UNVERIFIABLE case.</para>
    /// </summary>
    public TimeSpan OfflineEvidenceGrace { get; init; } = TimeSpan.FromSeconds(20);
}

public sealed record VerificationResult
{
    public required SwitchOutcome Outcome { get; init; }

    /// <summary>
    /// When Steam recorded the offline sign-in, on
    /// <see cref="SwitchOutcome.OfflineSessionVerified"/> only. Null
    /// everywhere else. Kept so the report can say what the verdict rests on
    /// rather than asking the user to take it on faith.
    /// </summary>
    public DateTimeOffset? OfflineSignInAt { get; init; }
    public SteamIdentity? Observed { get; init; }
    public required TimeSpan Elapsed { get; init; }
    public IReadOnlyList<VerificationObservation> Observations { get; init; } = [];
}

/// <summary>
/// Decides whether the requested account actually became active.
///
/// This is the step TcNo Account Switcher does not have — its terminal state is
/// literally <c>launch_requested_login_unverified</c>. Three hazards are guarded
/// against, all of which were observed on real Steam rather than imagined:
///
/// <list type="number">
///   <item><b>Stale state.</b> <c>ActiveProcess</c> keeps the previous PID and
///   ActiveUser after the old client exits, and can keep a dead PID after a
///   crash. A reading is trusted only when the recorded PID is a live
///   <c>steam.exe</c> that is not one of the pre-shutdown PIDs.</item>
///
///   <item><b>Startup zero.</b> Nobody is signed in for the first few seconds of
///   every normal start. Treating that as "authentication required" would have
///   mis-reported both of the first two successful live switches.</item>
///
///   <item><b>Offline-mode accounts.</b> Accounts flagged
///   <c>WantsOfflineMode</c> never contact a CM and so <i>never</i> populate
///   ActiveUser at all. On the test machine three of six accounts were affected,
///   and every switch to them was initially reported as a false failure.</item>
/// </list>
/// </summary>
public sealed class ActiveAccountVerifier(ISteamAdapter adapter)
{
    private readonly ISteamAdapter _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));

    /// <summary>
    /// Whether Steam itself recorded a sign-in for <paramref name="expected"/>
    /// during the session of the client with <paramref name="processId"/>, and
    /// after <paramref name="before"/> was read.
    ///
    /// <para>The decision lives in <see cref="OfflineSessionEvidence"/>,
    /// which the account list's poll uses as well. It was briefly a private
    /// copy here; a copied predicate is the mistake this repository has
    /// already paid for twice.</para>
    /// </summary>
    private bool OfflineSignInLooksVerified(
        SteamIdentity expected, int processId, OfflineSignInBaseline before, out DateTimeOffset? at)
    {
        at = null;
        if (OfflineSessionEvidence.Identify(_adapter, processId) is not { } signIn) return false;
        if (signIn.Identity.AccountId != expected.AccountId) return false;

        // The record must be NEW, not merely recent. After a quick restart or a
        // clock change an old one can be dated inside this session; it cannot
        // differ from what was there before the client was started.
        if (!before.IsOlderThan(signIn.At)) return false;

        at = signIn.At;
        return true;
    }

    /// <param name="signInBefore">
    /// The target's login record as it was before this client was started.
    /// Required, with no default: a caller that has none must say so, and an
    /// offline session is then never reported as verified.
    /// </param>
    public async Task<VerificationResult> VerifyAsync(
        SteamIdentity expected,
        IReadOnlyCollection<int> previousProcessIds,
        bool targetWantsOfflineMode,
        OfflineSignInBaseline signInBefore,
        VerificationOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        previousProcessIds ??= [];

        var started = Environment.TickCount64;
        TimeSpan Elapsed() => TimeSpan.FromMilliseconds(Environment.TickCount64 - started);

        var observations = new List<VerificationObservation>();
        var dwell = targetWantsOfflineMode
            ? (options.OfflineDwell < options.NotSignedInDwell ? options.OfflineDwell : options.NotSignedInDwell)
            : options.NotSignedInDwell;

        uint? lastSeenAccount = null;
        var run = 0;
        TimeSpan? notSignedInSince = null;
        var clientPid = 0;
        var sawTrustedReading = false;

        while (Elapsed() < options.Timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var state = _adapter.GetActiveState();
            var livePids = _adapter.GetSteamProcessIds();
            var running = livePids.Count > 0;

            // Hazard 1: only trust a reading from a live, *new* client.
            var trusted = state.ProcessId > 0
                          && livePids.Contains(state.ProcessId)
                          && !previousProcessIds.Contains(state.ProcessId);

            var observedAccount = state.Identity?.AccountId ?? 0u;
            observations.Add(new VerificationObservation(Elapsed(), observedAccount, state.ProcessId, running, trusted));

            // "Consecutive" means consecutive, and from one client. A reading
            // that cannot be trusted, or that comes from another process, ends
            // the run and the dwell. Skipping it instead let three readings
            // with gaps between them, or from three different clients, pass as
            // three in a row.
            if (!trusted || state.ProcessId != clientPid)
            {
                lastSeenAccount = null;
                run = 0;
                notSignedInSince = null;
                clientPid = trusted ? state.ProcessId : 0;
            }

            if (trusted)
            {
                sawTrustedReading = true;

                if (state.Kind == ActiveStateKind.SignedIn && state.Identity is { IsValid: true } identity)
                {
                    notSignedInSince = null;
                    if (lastSeenAccount == identity.AccountId) run++;
                    else { lastSeenAccount = identity.AccountId; run = 1; }

                    // Hazard: a torn reading must not decide on its own.
                    if (run >= options.StableReads)
                    {
                        return new VerificationResult
                        {
                            Outcome = identity.AccountId == expected.AccountId
                                ? SwitchOutcome.Completed
                                : SwitchOutcome.IdentityMismatch,
                            Observed = identity,
                            Elapsed = Elapsed(),
                            Observations = observations,
                        };
                    }
                }
                else
                {
                    // Hazards 2 and 3: nobody signed in. Normal for a while.
                    lastSeenAccount = null;
                    run = 0;
                    notSignedInSince ??= Elapsed();

                    if (Elapsed() - notSignedInSince.Value >= dwell)
                    {
                        if (!targetWantsOfflineMode)
                        {
                            return new VerificationResult
                            {
                                Outcome = SwitchOutcome.AuthenticationRequired,
                                Elapsed = Elapsed(),
                                Observations = observations,
                            };
                        }

                        // An offline-mode account will NEVER populate
                        // ActiveUser, so reaching here is the expected ending
                        // for one, not a failure. Before settling for "we
                        // could not tell", ask whether Steam left independent
                        // evidence of which account it signed in.
                        if (OfflineSignInLooksVerified(expected, state.ProcessId, signInBefore, out var at))
                        {
                            return new VerificationResult
                            {
                                Outcome = SwitchOutcome.OfflineSessionVerified,
                                Observed = expected,
                                OfflineSignInAt = at,
                                Elapsed = Elapsed(),
                                Observations = observations,
                            };
                        }

                        // Not there YET. Checking once, the instant the dwell
                        // expired, would turn a write that lands a second late
                        // into a permanent "could not tell". Keep watching.
                        if (Elapsed() - notSignedInSince.Value
                            >= dwell + options.OfflineEvidenceGrace)
                        {
                            return new VerificationResult
                            {
                                Outcome = SwitchOutcome.OfflineNoSession,
                                Elapsed = Elapsed(),
                                Observations = observations,
                            };
                        }
                    }
                }
            }

            await Task.Delay(options.PollInterval, cancellationToken).ConfigureAwait(false);
        }

        return new VerificationResult
        {
            // Never seeing a fresh client at all is the TcNo #539 shape.
            Outcome = sawTrustedReading ? SwitchOutcome.Unverified : SwitchOutcome.SteamDidNotStart,
            Elapsed = Elapsed(),
            Observations = observations,
        };
    }
}
