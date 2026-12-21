using SAV.Core;
using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

public class CoordinatorTests
{
    private static readonly VerificationOptions Fast = new()
    {
        Timeout = TimeSpan.FromSeconds(5),
        PollInterval = TimeSpan.FromMilliseconds(1),
        StableReads = 2,
        NotSignedInDwell = TimeSpan.FromMilliseconds(40),
        OfflineDwell = TimeSpan.FromMilliseconds(20),
        // Without this the offline grace runs the full Timeout above.
        OfflineEvidenceGrace = TimeSpan.FromMilliseconds(40),
    };

    private static MockSteamAdapter Machine()
    {
        var mock = new MockSteamAdapter { SteamRunning = true };
        mock.LivePids.Add(200);
        mock.PreviousPids.Add(100);
        mock.AddAccount(MockSteamAdapter.Account(1111, "alice", autoLogin: true));
        mock.AddAccount(MockSteamAdapter.Account(2222, "bob"));
        mock.AddAccount(MockSteamAdapter.Account(3333, "carol", offline: true));
        return mock;
    }

    private static SwitchRequest Request(string target, bool execute = true) =>
        new() { TargetAccountName = target, Execute = execute, Verification = Fast };

    // ---------------------------------------------------------- preflight

    [Fact]
    public void Preflight_blocks_an_unknown_account()
    {
        var result = new SwitchCoordinator(Machine()).Preflight("nobody");

        Assert.False(result.CanSwitch);
        Assert.Contains(result.Blockers, b => b.Contains("remembered list", StringComparison.Ordinal));
    }

    [Fact]
    public void Preflight_distinguishes_an_unreadable_list_from_a_missing_account()
    {
        // An empty list because the file could not be read is a different
        // situation from an account genuinely not being remembered. Preflight
        // reported both as the latter, telling the user to "sign in through
        // Steam once first" -- which they very likely already had, since the
        // account was in the list SAV simply failed to read.
        var mock = new MockSteamAdapter
        {
            SteamRunning = true,
            AccountListError = "Steam's loginusers.vdf could not be parsed (VDF: malformed line 12).",
        };

        var result = new SwitchCoordinator(mock).Preflight("bob");

        Assert.False(result.CanSwitch);
        Assert.Contains(result.Blockers, b => b.Contains("could not read", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Blockers, b => b.Contains("sign in to it through Steam", StringComparison.Ordinal));
    }

    [Fact]
    public void Preflight_still_names_a_genuinely_unremembered_account()
    {
        // The other half: with the list read successfully, the original advice
        // is the correct advice and must not have been lost.
        var result = new SwitchCoordinator(Machine()).Preflight("nobody");

        Assert.Contains(result.Blockers, b => b.Contains("sign in to it through Steam", StringComparison.Ordinal));
    }

    [Fact]
    public void Preflight_blocks_while_a_game_is_running()
    {
        var mock = Machine();
        mock.RunningAppId = 730;

        var result = new SwitchCoordinator(mock).Preflight("bob");

        Assert.False(result.CanSwitch);
        Assert.Contains(result.Blockers, b => b.Contains("never interrupts a running game", StringComparison.Ordinal));
    }

    [Fact]
    public void Preflight_blocks_when_steam_is_not_installed()
    {
        var mock = Machine();
        mock.Installed = false;

        var result = new SwitchCoordinator(mock).Preflight("bob");

        Assert.False(result.CanSwitch);
    }

    [Fact]
    public void Preflight_warns_when_the_target_is_already_active()
    {
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));

        var result = new SwitchCoordinator(mock).Preflight("alice");

        Assert.True(result.TargetAlreadyActive);
        Assert.Contains(result.Warnings, w => w.Contains("already active", StringComparison.Ordinal));
    }

    [Fact]
    public void Preflight_explains_how_an_offline_target_will_be_verified()
    {
        // This used to assert the warning said the switch "cannot be
        // verified", which stopped being true when the login-record evidence
        // arrived: the test was pinning the OLD limitation in place.
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));

        var result = new SwitchCoordinator(mock).Preflight("carol");

        Assert.True(result.TargetWantsOfflineMode);
        Assert.Contains(result.Warnings,
            w => w.Contains("will not sign in", StringComparison.Ordinal)
                 && w.Contains("login record", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Warnings,
            w => w.Contains("cannot be verified", StringComparison.Ordinal));
    }

    [Fact]
    public void Preflight_treats_an_account_active_offline_as_already_active()
    {
        // M5. alreadyActive was keyed on ActiveUser, which is 0 for the whole
        // of an offline session, so the engine would shut Steam down and
        // relaunch it to reach the session the user is already in. Nothing
        // but a disabled button stopped it, and the PowerShell module comes
        // through this engine without consulting any button.
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.NotSignedIn(200));
        mock.SteamStartedAt = DateTimeOffset.UtcNow.AddMinutes(-2);

        var target = mock.GetRememberedAccounts().Single(a => a.AccountName == "carol");
        mock.ReplaceAccounts(MockSteamAdapter.Account(
            target.Identity.AccountId, "carol", offline: true,
            lastSeen: DateTimeOffset.UtcNow.AddMinutes(-1)));

        var result = new SwitchCoordinator(mock).Preflight("carol");

        Assert.Contains(result.Warnings, w => w.Contains("already active", StringComparison.Ordinal));
    }

    [Fact]
    public void Preflight_matches_the_account_name_case_insensitively()
    {
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));

        Assert.True(new SwitchCoordinator(mock).Preflight("BOB").CanSwitch);
    }

    // ----------------------------------------------------------- dry run

    [Fact]
    public async Task Dry_run_changes_nothing()
    {
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob", execute: false));

        Assert.Equal(SwitchOutcome.DryRunOk, report.Outcome);
        Assert.True(report.DryRun);
        Assert.False(report.VerifiedActive);
        Assert.Equal(0, mock.StartCount);
        Assert.Null(mock.SelectedAccountName);
    }

    [Fact]
    public async Task Already_active_target_is_a_no_op()
    {
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("alice"));

        Assert.Equal(SwitchOutcome.NoChangeNeeded, report.Outcome);
        Assert.Equal(0, mock.StartCount);
    }

    // ------------------------------------------------------- real switches

    [Fact]
    public async Task Verified_switch_reports_Completed_and_VerifiedActive()
    {
        var mock = Machine();
        mock.StateScript.AddRange([
            MockSteamAdapter.SignedIn(1111, 200),   // preflight read
            MockSteamAdapter.NotSignedIn(300),
            MockSteamAdapter.SignedIn(2222, 300),
            MockSteamAdapter.SignedIn(2222, 300),
            MockSteamAdapter.SignedIn(2222, 300),
        ]);
        mock.LivePids.Add(300);

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"));

        Assert.Equal(SwitchOutcome.Completed, report.Outcome);
        Assert.True(report.VerifiedActive);
        Assert.Equal("bob", mock.SelectedAccountName);
        Assert.Equal(1, mock.StartCount);
    }

    [Fact]
    public async Task Offline_target_reports_SwitchedNotSignedIn_and_is_NOT_verified()
    {
        // The secondary signal confirms Steam selected the account, but there is
        // no session, so this must never be reported as a verified success.
        var mock = Machine();
        mock.StateScript.AddRange([
            MockSteamAdapter.SignedIn(1111, 200),
            MockSteamAdapter.NotSignedIn(300),
        ]);
        mock.LivePids.Add(300);

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("carol"));

        Assert.Equal(SwitchOutcome.SwitchedNotSignedIn, report.Outcome);
        Assert.False(report.VerifiedActive);
        Assert.True(report.TargetWantsOfflineMode);
        Assert.Contains("UNVERIFIED", report.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Offline_target_stays_OfflineNoSession_when_the_selection_cannot_be_confirmed()
    {
        var mock = Machine();
        mock.StateScript.AddRange([
            MockSteamAdapter.SignedIn(1111, 200),
            MockSteamAdapter.NotSignedIn(300),
        ]);
        mock.LivePids.Add(300);
        mock.SteamRunning = false; // secondary signal cannot confirm

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("carol"));

        Assert.Equal(SwitchOutcome.OfflineNoSession, report.Outcome);
        Assert.False(report.VerifiedActive);
    }

    [Fact]
    public async Task Secondary_signal_can_never_upgrade_a_genuine_authentication_prompt()
    {
        // An ONLINE target that never signs in is AuthenticationRequired, and the
        // selection marker must not turn that into "switched".
        var mock = Machine();
        mock.StateScript.AddRange([
            MockSteamAdapter.SignedIn(1111, 200),
            MockSteamAdapter.NotSignedIn(300),
        ]);
        mock.LivePids.Add(300);

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"));

        Assert.Equal(SwitchOutcome.AuthenticationRequired, report.Outcome);
        Assert.False(report.VerifiedActive);
    }

    [Fact]
    public async Task Failed_shutdown_changes_nothing()
    {
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));
        mock.ShutdownSucceeds = false;

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"));

        Assert.Equal(SwitchOutcome.Failed, report.Outcome);
        Assert.Equal(SwitchStage.WaitingForSteamExit, report.Stage);
        Assert.Null(mock.SelectedAccountName);
        Assert.Equal(0, mock.StartCount);
    }

    [Fact]
    public async Task A_failure_BEFORE_the_write_does_not_touch_the_selection()
    {
        // Regression. The coordinator used to call RestoreSelection
        // unconditionally, so a failure before anything was written wrote an
        // empty AutoLoginUser and destroyed a selection SAV never touched.
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));
        mock.ThrowOnSelect = new InvalidOperationException("registry write refused");

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"));

        Assert.Equal(SwitchOutcome.AdapterError, report.Outcome);
        Assert.Equal(0, mock.RestoreCalls);
        Assert.Contains("selection had not been changed", report.Reason, StringComparison.Ordinal);
        Assert.Equal(0, mock.StartCount);
    }

    [Fact]
    public async Task A_failure_AFTER_the_write_restores_the_previous_selection()
    {
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));
        mock.SelectedAccountName = "alice";
        mock.RememberPasswordValue = 0;
        mock.ThrowOnStart = new InvalidOperationException("steam.exe vanished");

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"));

        Assert.Equal(SwitchOutcome.AdapterError, report.Outcome);
        Assert.Equal(1, mock.RestoreCalls);
        Assert.Equal("alice", mock.SelectedAccountName);
        // RememberPassword must come back too, not be left flipped to 1.
        Assert.Equal(0, mock.RememberPasswordValue);
        Assert.Contains("restored", report.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Adapter_failure_reason_does_not_leak_the_exception_message()
    {
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));
        mock.ThrowOnSelect = new InvalidOperationException("SECRET-DETAIL-SHOULD-NOT-APPEAR");

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"));

        Assert.DoesNotContain("SECRET-DETAIL", report.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_concurrent_switch_is_refused()
    {
        var mock = Machine();
        mock.StateScript.AddRange([
            MockSteamAdapter.SignedIn(1111, 200),
            MockSteamAdapter.NotSignedIn(300),
        ]);
        mock.LivePids.Add(300);

        var coordinator = new SwitchCoordinator(mock);
        // First switch runs long because the online target never signs in.
        var slow = coordinator.SwitchAsync(Request("bob") with
        {
            Verification = Fast with { NotSignedInDwell = TimeSpan.FromSeconds(2), Timeout = TimeSpan.FromSeconds(3) },
        });

        SwitchReport second;
        do { second = await coordinator.SwitchAsync(Request("carol")); }
        while (second.Outcome != SwitchOutcome.Failed && !slow.IsCompleted);

        await slow;
        Assert.Equal(SwitchOutcome.Failed, second.Outcome);
        Assert.Contains("already in progress", second.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Report_always_carries_a_stage_trail()
    {
        var mock = Machine();
        mock.StateScript.AddRange([
            MockSteamAdapter.SignedIn(1111, 200),
            MockSteamAdapter.NotSignedIn(300),
            MockSteamAdapter.SignedIn(2222, 300),
            MockSteamAdapter.SignedIn(2222, 300),
        ]);
        mock.LivePids.Add(300);

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"));

        Assert.Contains(SwitchStage.Preflight, report.Stages);
        Assert.Contains(SwitchStage.ClosingSteam, report.Stages);
        Assert.Contains(SwitchStage.VerifyingActiveAccount, report.Stages);
        Assert.NotEmpty(report.Log);
    }

    // ------------------------------------- the backstop, exercised for real
    //
    // Everything above drives Preflight on its own. These two drive the whole
    // of SwitchAsync with Execute: true, which is the only thing that proves
    // the gate is what stops a real switch.
    //
    // Why that distinction is load-bearing: an independent review traced every
    // caller of SwitchTo and found the view-model guard can be STALE. Steam is
    // init-only on the list item, so CanSwitch is a snapshot from the Refresh
    // that built it; the five-second poll only updates IsActive, and the retry
    // button in SwitchView holds a target orphaned by a later Refresh. So the
    // courtesy guard can be wrong, and Preflight is the thing that cannot be.
    // Nothing pinned it with Execute: true until these.

    [Fact]
    public async Task An_account_Steam_does_not_remember_never_reaches_a_shutdown()
    {
        var mock = Machine();

        var result = await new SwitchCoordinator(mock)
            .SwitchAsync(Request("acct-9999"), CancellationToken.None);

        Assert.Equal(SwitchOutcome.Failed, result.Outcome);
        Assert.Equal(SwitchStage.Preflight, result.Stage);

        // The user's Steam was never closed. This is the assertion the mock
        // could not make before -- StartCount and SelectedAccountName only
        // show the relaunch and the registry write did not happen, which
        // leaves "SAV shut down the client and then gave up" indistinguishable
        // from a clean refusal.
        Assert.Equal(0, mock.ShutdownCount);
        Assert.Equal(0, mock.StartCount);
        Assert.Null(mock.SelectedAccountName);
        Assert.Equal(0, mock.RestoreCalls);
    }

    [Fact]
    public async Task A_blank_target_never_reaches_a_shutdown()
    {
        // A row that exists only as a stored record -- Steam has forgotten the
        // account -- carries an empty AccountName. That is what a tray click
        // on such a row would hand the coordinator.
        var mock = Machine();

        var result = await new SwitchCoordinator(mock)
            .SwitchAsync(Request(""), CancellationToken.None);

        Assert.Equal(SwitchOutcome.Failed, result.Outcome);
        Assert.Equal(SwitchStage.Preflight, result.Stage);
        Assert.Equal(0, mock.ShutdownCount);
        Assert.Equal(0, mock.StartCount);
        Assert.Null(mock.SelectedAccountName);
    }

    [Fact]
    public async Task A_remembered_account_does_reach_a_shutdown()
    {
        // The counter-test. Without it the two above would still pass if
        // ShutdownCount were never incremented at all, which would make them
        // hollow -- the exact failure mode this project's own rules call out.
        var mock = Machine();
        mock.SimulateRealisticSwitch = true;

        await new SwitchCoordinator(mock).SwitchAsync(Request("bob"), CancellationToken.None);

        Assert.Equal(1, mock.ShutdownCount);
    }

    // ----------------------------------- an old login record is not a new one

    /// <summary>An offline switch to carol, whose record is stamped as given before and after the start.</summary>
    private static async Task<SwitchReport> OfflineSwitch(DateTimeOffset startedAt, DateTimeOffset before, DateTimeOffset after)
    {
        var mock = Machine();
        mock.StateScript.AddRange([MockSteamAdapter.SignedIn(1111, 200), MockSteamAdapter.NotSignedIn(300)]);
        mock.LivePids.Add(300);
        mock.SteamStartedAt = startedAt;
        mock.ReplaceAccounts(MockSteamAdapter.Account(3333, "carol", offline: true, lastSeen: before));
        mock.AfterStart = () => mock.ReplaceAccounts(MockSteamAdapter.Account(3333, "carol", offline: true, lastSeen: after));
        return await new SwitchCoordinator(mock).SwitchAsync(Request("carol"));
    }

    [Fact]
    public async Task An_offline_switch_is_verified_by_a_login_record_written_after_the_start()
    {
        var started = DateTimeOffset.UtcNow.AddSeconds(-20);
        var report = await OfflineSwitch(started, before: started.AddHours(-2), after: started.AddSeconds(3));

        Assert.Equal(SwitchOutcome.OfflineSessionVerified, report.Outcome);
        Assert.Equal(started.AddSeconds(3), report.OfflineSignInAt);
    }

    [Fact]
    public async Task A_login_record_from_just_before_the_start_does_not_verify_an_offline_switch()
    {
        // The user was in this account seconds ago and Steam has written nothing since.
        var started = DateTimeOffset.UtcNow.AddSeconds(-20);
        var report = await OfflineSwitch(started, before: started.AddSeconds(-3), after: started.AddSeconds(-3));

        Assert.Equal(SwitchOutcome.SwitchedNotSignedIn, report.Outcome);
        Assert.False(report.ReachedTarget);
    }

    [Fact]
    public async Task A_login_record_that_was_there_before_the_start_never_verifies_whatever_the_clock_says()
    {
        // The clock was set back between the old login and this start, so the
        // OLD record is dated after the client started. Only comparing it with
        // what was there before the start can tell.
        var started = DateTimeOffset.UtcNow.AddSeconds(-20);
        var report = await OfflineSwitch(started, before: started.AddSeconds(8), after: started.AddSeconds(8));

        Assert.Equal(SwitchOutcome.SwitchedNotSignedIn, report.Outcome);
        Assert.False(report.ReachedTarget);
    }

    // --------------------------------------------------------- cancellation

    [Fact]
    public async Task Cancelling_after_the_selection_is_written_puts_the_previous_one_back()
    {
        // F6 of the independent pre-release review: the user cancels in the
        // moment between the registry write and the start. Steam is closed and
        // was left pointing at an account it never opened.
        using var cts = new CancellationTokenSource();
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));
        mock.SelectedAccountName = "alice";
        mock.RememberPasswordValue = 0;
        mock.AfterSelect = cts.Cancel;

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"), cts.Token);

        Assert.Equal(SwitchOutcome.Cancelled, report.Outcome);
        Assert.Equal(0, mock.StartCount);
        Assert.Equal(1, mock.RestoreCalls);
        Assert.Equal("alice", mock.SelectedAccountName);
        Assert.Equal(0, mock.RememberPasswordValue);
        Assert.Contains("previous selection was restored", report.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_restore_that_fails_after_a_cancel_is_reported_as_failed()
    {
        using var cts = new CancellationTokenSource();
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));
        mock.AfterSelect = cts.Cancel;
        mock.ThrowOnRestore = new UnauthorizedAccessException("DETAIL-NOT-FOR-DISPLAY");

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"), cts.Token);

        Assert.Equal(SwitchOutcome.Cancelled, report.Outcome);
        Assert.Contains("could NOT be restored", report.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("DETAIL-NOT", report.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_while_Steam_is_being_checked_leaves_the_running_selection_alone()
    {
        // Steam is already running with the new account. Writing the old name
        // back underneath it would only make the next start surprising.
        using var cts = new CancellationTokenSource();
        var mock = Machine();
        mock.StateScript.AddRange([MockSteamAdapter.SignedIn(1111, 200), MockSteamAdapter.NotSignedIn(300)]);
        mock.LivePids.Add(300);
        mock.SelectedAccountName = "alice";
        mock.AfterStart = cts.Cancel;

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"), cts.Token);

        Assert.Equal(SwitchOutcome.Cancelled, report.Outcome);
        Assert.False(report.ReachedTarget);
        Assert.Equal(1, mock.StartCount);
        Assert.Equal(0, mock.RestoreCalls);
        Assert.Equal("bob", mock.SelectedAccountName);
        Assert.Contains("already been started", report.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_after_Steam_was_started_does_not_rewrite_the_selection_under_it()
    {
        var mock = Machine();
        mock.StateScript.AddRange([MockSteamAdapter.SignedIn(1111, 200), MockSteamAdapter.NotSignedIn(300)]);
        mock.LivePids.Add(300);
        mock.SelectedAccountName = "alice";
        mock.AfterStart = () => mock.StateScript.Clear();
        mock.ThrowOnStateAfterStart = new IOException("registry gone");

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"));

        Assert.Equal(SwitchOutcome.AdapterError, report.Outcome);
        Assert.Equal(0, mock.RestoreCalls);
        Assert.Contains("already been started", report.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_before_the_selection_is_written_writes_nothing()
    {
        using var cts = new CancellationTokenSource();
        var mock = Machine();
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));
        mock.SelectedAccountName = "alice";
        mock.OnShutdown = cts.Cancel;

        var report = await new SwitchCoordinator(mock).SwitchAsync(Request("bob"), cts.Token);

        Assert.Equal(SwitchOutcome.Cancelled, report.Outcome);
        Assert.Equal(0, mock.RestoreCalls);   // nothing written, so nothing to put back
        Assert.Equal(0, mock.StartCount);
        Assert.Equal("alice", mock.SelectedAccountName);
    }
}

public class SteamIdentityTests
{
    [Fact]
    public void Converts_between_the_two_id_spaces_exactly()
    {
        for (uint account = 1; account < 5000; account += 97)
        {
            var id = SteamIdentity.FromAccountId(account);
            Assert.Equal(SteamIdentity.SteamId64Base + account, id.SteamId64);
            Assert.Equal(account, SteamIdentity.FromSteamId64(id.SteamId64).AccountId);
        }
    }

    [Fact]
    public void Rejects_an_AccountID_passed_where_a_SteamID64_belongs()
    {
        // Comparing across the two spaces produced a false "orphan account"
        // during the investigation. Converting the wrong way must throw.
        // 1234567890 is a synthetic AccountID-sized value, not a real account.
        Assert.Throws<ArgumentOutOfRangeException>(() => SteamIdentity.FromSteamId64(1234567890UL));
    }

    [Fact]
    public void TryParse_rejects_values_below_the_base_and_nonsense()
    {
        Assert.False(SteamIdentity.TryParseSteamId64("1234567890", out _));
        Assert.False(SteamIdentity.TryParseSteamId64("not-a-number", out _));
        Assert.False(SteamIdentity.TryParseSteamId64(null, out _));
    }

    [Fact]
    public void Handle_exposes_only_the_last_four_digits()
    {
        // Synthetic: AccountID 4242 above the SteamID64 base ends in 9970.
        var id = SteamIdentity.FromAccountId(4242);

        Assert.Equal("...9970", id.Handle);
        Assert.DoesNotContain(id.SteamId64.ToString(), id.Handle, StringComparison.Ordinal);
        Assert.Equal(7, id.Handle.Length);
    }

    [Fact]
    public void Zero_account_id_is_not_valid()
    {
        Assert.False(SteamIdentity.FromAccountId(0).IsValid);
        Assert.True(SteamIdentity.FromAccountId(1).IsValid);
    }
}

public class ActiveStateStalenessTests
{
    /// <summary>
    /// Regression: ActiveProcess retains its last values after Steam exits, so a
    /// stale non-zero ActiveUser reported an account as signed in while no Steam
    /// was running. The live-pid check had only been applied to the zero case.
    /// Spotted in a routine status read, not by a test.
    /// </summary>
    [Fact]
    public async Task A_stale_signed_in_reading_with_no_live_steam_is_not_trusted()
    {
        var mock = new MockSteamAdapter { SteamRunning = false };
        mock.StateScript.Add(MockSteamAdapter.SignedIn(4242, 777));   // pid 777 is dead
        // LivePids deliberately empty.

        var verifier = new ActiveAccountVerifier(mock);
        var result = await verifier.VerifyAsync(
            SteamIdentity.FromAccountId(4242), [100], false, OfflineSignInBaseline.Unknown,
            new VerificationOptions
            {
                Timeout = TimeSpan.FromMilliseconds(80),
                PollInterval = TimeSpan.FromMilliseconds(1),
                StableReads = 2,
            });

        Assert.NotEqual(SwitchOutcome.Completed, result.Outcome);
        Assert.Equal(SwitchOutcome.SteamDidNotStart, result.Outcome);
    }
}
