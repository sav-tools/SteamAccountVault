namespace SAV.Core;

/// <summary>An offline sign-in Steam recorded: who, and when.</summary>
public readonly record struct OfflineSignIn(SteamIdentity Identity, DateTimeOffset At);

/// <summary>
/// One account's login record as it was before a Steam client was started, so
/// that a record found afterwards can be told apart from one that was there
/// all along.
///
/// <para>The default is "could not be read", which verifies nothing.</para>
/// </summary>
public readonly record struct OfflineSignInBaseline
{
    private bool Known { get; init; }
    private DateTimeOffset? At { get; init; }

    /// <summary>The record could not be read, so nothing can be compared with it.</summary>
    public static OfflineSignInBaseline Unknown => default;

    /// <summary>The record as read; null when the account has never been stamped.</summary>
    public static OfflineSignInBaseline From(DateTimeOffset? at) => new() { Known = true, At = at };

    /// <summary>
    /// Reads the record now. Call it after the old client has EXITED: Steam
    /// rewrites the file while it shuts down.
    /// </summary>
    public static OfflineSignInBaseline Capture(ISteamAdapter adapter, SteamIdentity account)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        try
        {
            foreach (var a in adapter.GetRememberedAccounts())
                if (a.Identity.AccountId == account.AccountId) return From(a.LastSeen);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Cannot tell. The switch goes on; it will just not be verifiable.
        }
        return Unknown;
    }

    /// <summary>True only when a record stamped <paramref name="at"/> was written since.</summary>
    public bool IsOlderThan(DateTimeOffset at) => Known && (At is not { } was || at > was);
}

/// <summary>
/// Which account Steam signed in during the session now running, worked out
/// from Steam's own login record rather than from anything SAV wrote.
///
/// <para><b>Why this exists at all.</b> An account with
/// <c>WantsOfflineMode=1</c> never signs in to a connection manager, so
/// <c>ActiveUser</c> stays 0 for its whole session. Measured on a real
/// account across 8- and 10-second dwells with a live, healthy client. No
/// amount of waiting fixes it, and the usual verification therefore cannot
/// name the active account.</para>
///
/// <para><b>Why it is one class and not two copies.</b> Both the switch
/// verifier and the list's five-second poll need this answer. Copying the
/// predicate is the mistake this repository has already paid for twice --
/// <c>FindRecordFor</c> drifted from <c>AccountListMerge</c>'s matcher and
/// handed one record to two rows, and the poll's active test drifted from
/// <c>Refresh</c>'s. Those are one function each now, and so is this.</para>
///
/// <para><b>What it is NOT.</b> It does not read <c>ssfn</c> files, token
/// values or process memory, and it writes nothing. It reads the login
/// <c>Timestamp</c> Steam maintains in <c>loginusers.vdf</c> and the start
/// time of the client process. Both are ordinary, non-secret metadata.</para>
/// </summary>
public static class OfflineSessionEvidence
{
    /// <summary>
    /// The earliest stamp a client started at <paramref name="startedAt"/> can
    /// have written: the start itself, cut to a whole second.
    ///
    /// <para>Steam's stamp is a whole number of seconds while the process start
    /// time is not, so a login recorded in the same second as the start is
    /// stamped just below it. That truncation is the ONLY allowance there is a
    /// reason for. It used to be five seconds of slack, longer than SAV's own
    /// pause between Steam closing and starting again, so the record of the
    /// session just ENDED could pass as this session's. An independent review
    /// found that.</para>
    /// </summary>
    private static DateTimeOffset EarliestPossibleStamp(DateTimeOffset startedAt) =>
        DateTimeOffset.FromUnixTimeSeconds(startedAt.ToUnixTimeSeconds());

    /// <summary>How far ahead of the wall clock a stamp may be and still be believed.</summary>
    private static readonly TimeSpan FutureSlack = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The account Steam logged in during the running session, or null when
    /// that cannot be told.
    ///
    /// <para>Three conditions, all required, each ruling out a way of being
    /// wrong:</para>
    /// <list type="number">
    /// <item>A client is running and its start time is readable. Without that
    /// anchor there is nothing to date a timestamp against.</item>
    /// <item>At least one account's timestamp is at or after the second that
    /// client started in. A leftover value from a previous session cannot pass
    /// -- unless the clock was moved, which is why a switch also compares with
    /// what was there before (<see cref="OfflineSignInBaseline"/>).</item>
    /// <item>That timestamp is not in the FUTURE. Without this the floor was
    /// the only bound, so a record dated ahead of the wall clock won "newest
    /// at or after the floor" in every session until the clock caught up --
    /// and permanently, since Steam only rewrites a stamp on that account's
    /// next successful login, which is the very thing this would be papering
    /// over. A future stamp is ordinary: a dual-boot Linux writing localtime
    /// to the RTC, a dead CMOS battery, a resumed VM snapshot, or a user
    /// moving the clock forward and back. Such a record is SKIPPED rather
    /// than treated as fatal, so one bad row cannot disable the feature for
    /// a user whose other accounts are fine.</item>
    /// <item>Exactly one account holds the newest such timestamp. A tie is
    /// ambiguous, and an ambiguous answer is reported as no answer.</item>
    /// </list>
    ///
    /// <para><b>Returning null is always the safe direction</b>: callers then
    /// report "could not tell" rather than naming an account. Every failure
    /// mode here loses information instead of inventing it.</para>
    ///
    /// <para><b>Why Steam's selection marker is not used.</b>
    /// <c>AutoLoginUser</c> is what SAV itself wrote moments earlier, so
    /// reading it back proves only that SAV can read its own write. It records
    /// what was REQUESTED, never what Steam did.</para>
    /// </summary>
    public static OfflineSignIn? Identify(ISteamAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        return Identify(adapter, adapter.GetSteamStartedAt());
    }

    /// <summary>
    /// The same question about one particular client: the login must date from
    /// after THAT process started, not merely after the oldest one running.
    /// </summary>
    public static OfflineSignIn? Identify(ISteamAdapter adapter, int processId)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        return Identify(adapter, adapter.GetSteamStartedAt(processId));
    }

    private static OfflineSignIn? Identify(ISteamAdapter adapter, DateTimeOffset? startedAt)
    {
        if (startedAt is null) return null;

        IReadOnlyList<SteamAccountInfo> accounts;
        try { accounts = adapter.GetRememberedAccounts(); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // The list is read from a file Steam rewrites underneath us. A
            // failure here is "cannot tell", never "nobody is signed in".
            return null;
        }

        var floor = EarliestPossibleStamp(startedAt.Value);

        // Upper bound. See condition 3 above: without it, one record dated
        // into the future names its account as the active one for ever.
        var ceiling = DateTimeOffset.UtcNow + FutureSlack;

        OfflineSignIn? best = null;
        var tied = false;

        foreach (var a in accounts)
        {
            if (a.LastSeen is not { } seen || seen < floor || seen > ceiling) continue;

            if (best is not { } current || seen > current.At)
            {
                best = new OfflineSignIn(a.Identity, seen);
                tied = false;
            }
            else if (seen == current.At && a.Identity.AccountId != current.Identity.AccountId)
            {
                tied = true;
            }
        }

        return tied ? null : best;
    }
}
