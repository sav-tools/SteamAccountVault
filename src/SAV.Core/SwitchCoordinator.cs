namespace SAV.Core;

public sealed record SwitchRequest
{
    public required string TargetAccountName { get; init; }
    /// <summary>Nothing is changed unless this is true.</summary>
    public bool Execute { get; init; }
    public VerificationOptions Verification { get; init; } = new();
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// The switching state machine.
///
/// Single-operation locking, cancellation, timeouts and a conservative outcome
/// model are carried over from the previous attempt's <c>SwitchCoordinator</c>,
/// which got that shape right. What it lacked was an adapter that talked to
/// Steam at all; this one drives a real <see cref="ISteamAdapter"/>.
/// </summary>
public sealed class SwitchCoordinator(ISteamAdapter adapter)
{
    private readonly ISteamAdapter _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
    private int _running;

    /// <summary>True while a switch holds the single-operation gate.</summary>
    public bool IsBusy => Volatile.Read(ref _running) != 0;

    // There is deliberately NO ForceReleaseGate. An earlier version had one, so
    // that a swallowed exception could not strand the gate -- but releasing a
    // gate while the guarded work is still running is far worse than stranding
    // it: two switches then race on one Steam install, and the first run's
    // cleanup can tear down the second run's state. The gate is released in the
    // finally below and nowhere else; callers check IsBusy instead.

    public PreflightResult Preflight(string targetAccountName)
    {
        var blockers = new List<string>();
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(targetAccountName))
            blockers.Add("No target account was given.");

        var install = _adapter.GetInstall();
        if (!install.Found) blockers.Add("Steam installation not found.");
        else if (!install.ExecutableExists) blockers.Add("steam.exe is missing from the Steam directory.");

        // SAV never interrupts a running game.
        var appId = _adapter.GetRunningAppId();
        if (appId != 0)
            blockers.Add($"A game is running (AppID {appId}). SAV never interrupts a running game.");

        SteamAccountInfo? match = null;
        if (!string.IsNullOrWhiteSpace(targetAccountName))
        {
            match = _adapter.GetRememberedAccounts()
                .FirstOrDefault(a => string.Equals(a.AccountName, targetAccountName, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                // An empty list because the file could not be read is a
                // completely different situation from an account genuinely not
                // being remembered, and telling the user to "sign in through
                // Steam once first" when SAV simply failed to read the list
                // sends them to do something they have very likely already
                // done. GetRememberedAccounts reports why it came back short;
                // nothing consulted it.
                blockers.Add(_adapter.AccountListError is { } why
                    ? $"SAV could not read Steam's remembered-account list, so it cannot tell whether " +
                      $"the target is in it ({why}). Close Steam and try again, or check SAV's diagnostics."
                    : "The target is not in Steam's remembered list; sign in to it through Steam once first.");
            }
        }

        var alreadyActive = false;
        if (match is not null)
        {
            var active = _adapter.GetActiveState();
            alreadyActive = active.Kind == ActiveStateKind.SignedIn
                            && active.Identity?.AccountId == match.Identity.AccountId;

            // An account active OFFLINE is active too. Keyed on ActiveUser
            // alone this was false for one, so the engine would shut Steam
            // down and relaunch it to reach the session the user is already
            // in. Only CanSwitch and a disabled button stopped that, and the
            // rule here is to guard inside the engine, where every path
            // meets -- the PowerShell module and Invoke-SavSwitch come
            // through here and consult no button at all.
            if (!alreadyActive
                && match.WantsOfflineMode
                && active.Kind != ActiveStateKind.SignedIn
                && OfflineSessionEvidence.Identify(_adapter) is { } offline
                && offline.Identity.AccountId == match.Identity.AccountId)
            {
                alreadyActive = true;
            }

            if (alreadyActive) warnings.Add("The target account is already active; no switch is needed.");

            if (match.WantsOfflineMode)
                warnings.Add("The target is set to start offline, so Steam will not sign in. "
                             + "SAV verifies the switch from Steam's own login record instead of "
                             + "the active-user marker, and reports it as a verified offline session "
                             + "when that record confirms it.");
        }

        return new PreflightResult
        {
            CanSwitch = blockers.Count == 0,
            Blockers = blockers,
            Warnings = warnings,
            Resolved = match?.Identity,
            ResolvedAccountName = match?.AccountName,
            TargetAlreadyActive = alreadyActive,
            TargetWantsOfflineMode = match?.WantsOfflineMode ?? false,
        };
    }

    public async Task<SwitchReport> SwitchAsync(SwitchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var stages = new List<SwitchStage>();
        var log = new List<string>();
        void Step(SwitchStage stage, string message)
        {
            stages.Add(stage);
            log.Add($"{stage}: {message}");
        }

        // Single-operation lock: a second concurrent switch must not start.
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return new SwitchReport
            {
                Outcome = SwitchOutcome.Failed,
                Stage = SwitchStage.Preflight,
                Reason = "Another switch is already in progress.",
                Stages = stages,
                Log = log,
                DryRun = !request.Execute,
            };
        }

        try
        {
            Step(SwitchStage.Preflight, "checking");
            var pre = Preflight(request.TargetAccountName);
            if (!pre.CanSwitch)
            {
                return new SwitchReport
                {
                    Outcome = SwitchOutcome.Failed,
                    Stage = SwitchStage.Preflight,
                    Reason = string.Join("; ", pre.Blockers),
                    Stages = stages, Log = log, DryRun = !request.Execute,
                };
            }
            if (pre.TargetAlreadyActive)
            {
                return new SwitchReport
                {
                    Outcome = SwitchOutcome.NoChangeNeeded,
                    Stage = SwitchStage.Preflight,
                    Reason = "The target account is already active.",
                    Target = pre.Resolved,
                    Stages = stages, Log = log, DryRun = !request.Execute,
                };
            }

            var target = pre.Resolved!.Value;
            Step(SwitchStage.PreparingSwitch, $"target {target.Handle}, offlineMode={pre.TargetWantsOfflineMode}");

            if (!request.Execute)
            {
                return new SwitchReport
                {
                    Outcome = SwitchOutcome.DryRunOk,
                    Stage = SwitchStage.PreparingSwitch,
                    Reason = "No changes made. Set Execute to perform the switch.",
                    Target = target,
                    TargetWantsOfflineMode = pre.TargetWantsOfflineMode,
                    Stages = stages, Log = log, DryRun = true,
                };
            }

            // ---- mutating from here ----
            var previousSelection = SteamSelection.NotCaptured;
            var selectionWritten = false;
            var steamStarted = false;

            // Puts the previous selection back, if there is one to put back and
            // Steam has not been started with the new one. Only what was
            // actually changed: an earlier version called RestoreSelection
            // unconditionally, so a failure BEFORE the write (Steam uninstalled
            // mid-flight, say) wrote an empty AutoLoginUser and destroyed a
            // selection SAV never touched. Once Steam is running with the
            // target, writing the old name underneath it would undo nothing and
            // make the next start surprising.
            SelectionRollback RollBack()
            {
                if (!selectionWritten || steamStarted) return SelectionRollback.NotNeeded;
                Step(SwitchStage.Recovering, "restoring the previous selection");
                try
                {
                    _adapter.RestoreSelection(previousSelection);
                    return SelectionRollback.Restored;
                }
                catch (Exception restoreFailure) when (restoreFailure is not OutOfMemoryException)
                {
                    log.Add($"Recovering: restore also failed: {restoreFailure.GetType().Name}");
                    return SelectionRollback.Failed;
                }
            }

            // Says what actually happened rather than asserting a restore.
            string WhatIsTrueNow(SelectionRollback rollback) =>
                steamStarted
                    ? "Steam had already been started for the target account, and which account is active was not verified"
                    : rollback switch
                    {
                        SelectionRollback.Restored => "the previous selection was restored",
                        SelectionRollback.Failed =>
                            "the previous selection could NOT be restored; open Steam and choose your account",
                        _ => "the account selection had not been changed",
                    };

            try
            {
                Step(SwitchStage.ClosingSteam, "requesting graceful shutdown");
                var shutdown = await _adapter.ShutdownAsync(request.ShutdownTimeout, cancellationToken).ConfigureAwait(false);
                if (!shutdown.Stopped)
                {
                    Step(SwitchStage.Failed, "Steam did not exit");
                    return new SwitchReport
                    {
                        Outcome = SwitchOutcome.Failed,
                        Stage = SwitchStage.WaitingForSteamExit,
                        Reason = $"Steam did not exit within the timeout ({shutdown.Detail}). Nothing was changed.",
                        Target = target, Stages = stages, Log = log, DryRun = false,
                    };
                }
                Step(SwitchStage.WaitingForSteamExit, $"exited after {shutdown.Waited.TotalSeconds:F1}s");

                // Read now, with the old client gone: what a genuine sign-in
                // by the new one will have to be newer than.
                var signInBefore = pre.TargetWantsOfflineMode
                    ? OfflineSignInBaseline.Capture(_adapter, target)
                    : OfflineSignInBaseline.Unknown;

                cancellationToken.ThrowIfCancellationRequested();
                Step(SwitchStage.SelectingAccount, "pointing Steam at the target");
                previousSelection = _adapter.SelectAccount(pre.ResolvedAccountName ?? request.TargetAccountName);
                selectionWritten = true;

                // Last point where stopping undoes everything: the selection is
                // put back below. Once Steam is launched the switch is in
                // Steam's hands. Cancelling then only ends the CHECK, and the
                // report says so.
                cancellationToken.ThrowIfCancellationRequested();

                Step(SwitchStage.StartingSteam, "launching");
                _adapter.StartSteam();
                steamStarted = true;

                Step(SwitchStage.VerifyingActiveAccount, "polling the active account");
                var verifier = new ActiveAccountVerifier(_adapter);
                var result = await verifier.VerifyAsync(
                    target, shutdown.PreviousProcessIds, pre.TargetWantsOfflineMode, signInBefore,
                    request.Verification, cancellationToken).ConfigureAwait(false);

                var outcome = result.Outcome;

                // Secondary signal, for targets that cannot populate the active
                // state. Confirms Steam *selected* the account; deliberately not
                // promoted to a verified switch.
                if (outcome is SwitchOutcome.OfflineNoSession or SwitchOutcome.Unverified)
                {
                    var selected = _adapter.GetSelectedAccount();
                    var up = _adapter.IsSteamRunning();
                    Step(SwitchStage.VerifyingActiveAccount,
                        $"secondary signal: selected={selected?.Handle ?? "unknown"}, steamRunning={up}");
                    if (up && selected?.AccountId == target.AccountId)
                        outcome = SwitchOutcome.SwitchedNotSignedIn;
                }

                // OfflineSessionVerified reached the account the user asked
                // for. Keyed on Completed alone it logged as Failed.
                Step(outcome is SwitchOutcome.Completed or SwitchOutcome.OfflineSessionVerified
                        ? SwitchStage.Completed : SwitchStage.Failed,
                    $"{outcome} after {result.Elapsed.TotalSeconds:F1}s");

                return new SwitchReport
                {
                    Outcome = outcome,
                    Stage = SwitchStage.VerifyingActiveAccount,
                    OfflineSignInAt = result.OfflineSignInAt,
                    Reason = Describe(outcome, result.Observed),
                    Target = target,
                    TargetWantsOfflineMode = pre.TargetWantsOfflineMode,
                    Stages = stages, Log = log,
                    Observations = result.Observations,
                    SteamWasStarted = true,
                    DryRun = false,
                };
            }
            catch (OperationCanceledException)
            {
                var rollback = RollBack();
                Step(SwitchStage.Cancelled, "cancelled");
                return new SwitchReport
                {
                    Outcome = SwitchOutcome.Cancelled,
                    Stage = SwitchStage.Cancelled,
                    Reason = $"The switch was cancelled: {WhatIsTrueNow(rollback)}. "
                             + (steamStarted
                                 ? "Look at Steam to see which account is signed in."
                                 : "Steam may have been closed; open it when you are ready."),
                    SteamWasStarted = steamStarted, Rollback = rollback,
                    Target = pre.Resolved, Stages = stages, Log = log, DryRun = false,
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A write that failed half-way was already undone, or not, by
                // the adapter; only it knows which.
                var unfinished = ex as SelectionWriteException;
                if (unfinished is not null)
                    log.Add($"SelectingAccount: the write failed; previous selection: {unfinished.Rollback}");
                var rollback = unfinished?.Rollback ?? RollBack();
                return new SwitchReport
                {
                    Outcome = SwitchOutcome.AdapterError,
                    Stage = SwitchStage.Failed,
                    Reason = $"The switch failed: {WhatIsTrueNow(rollback)} ({(unfinished?.InnerException ?? ex).GetType().Name}).",
                    SteamWasStarted = steamStarted, Rollback = rollback,
                    Target = pre.Resolved, Stages = stages, Log = log, DryRun = false,
                };
            }
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private static string Describe(SwitchOutcome outcome, SteamIdentity? observed) => outcome switch
    {
        SwitchOutcome.Completed => "Target account verified signed in and active.",
        SwitchOutcome.SwitchedNotSignedIn =>
            "Steam selected the target account but no signed-in session exists, so the switch is UNVERIFIED. "
            + "This is expected for an account set to start in offline mode; open Steam to sign in if you want it online.",
        SwitchOutcome.OfflineSessionVerified =>
            "The target starts offline and Steam signed it in offline. Verified from Steam's own login record, "
            + "which was written after this Steam client started. There is no online session, so anything "
            + "needing the network is unavailable until you choose Go Online in Steam.",
        SwitchOutcome.OfflineNoSession =>
            "The target starts offline and no session appeared, and the selection could not be confirmed either. Unverified.",
        SwitchOutcome.AuthenticationRequired =>
            "Steam is asking for authentication. Complete it in Steam; SAV never handles credentials.",
        SwitchOutcome.IdentityMismatch =>
            $"A different account became active ({observed?.Handle ?? "unknown"}).",
        SwitchOutcome.SteamDidNotStart =>
            "Steam did not come back up. This is the symptom reported in TcNo issue #539; "
            + "open Steam manually and choose the account you want.",
        _ => "Could not verify the active account within the timeout.",
    };
}
