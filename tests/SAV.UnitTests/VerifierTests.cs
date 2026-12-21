using SAV.Core;
using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The verification state machine, driven by a scripted mock adapter.
///
/// Each hazard here was observed on real Steam, not imagined. A verifier that
/// trusted its first reading, or treated "nobody signed in" as a prompt, would
/// have mis-reported real successful switches as failures.
/// </summary>
public class VerifierTests
{
    private static readonly VerificationOptions Fast = new()
    {
        Timeout = TimeSpan.FromSeconds(5),
        PollInterval = TimeSpan.FromMilliseconds(1),
        StableReads = 3,
        NotSignedInDwell = TimeSpan.FromMilliseconds(50),
        OfflineDwell = TimeSpan.FromMilliseconds(20),
        OfflineEvidenceGrace = TimeSpan.FromMilliseconds(40),
    };

    private static MockSteamAdapter Scripted(params SteamActiveState[] script)
    {
        var mock = new MockSteamAdapter { SteamRunning = true };
        mock.LivePids.Add(200);
        mock.StateScript.AddRange(script);
        return mock;
    }

    private static Task<VerificationResult> Run(MockSteamAdapter mock, uint expected,
        bool offline = false, int[]? previousPids = null, VerificationOptions? options = null,
        OfflineSignInBaseline? before = null) =>
        new ActiveAccountVerifier(mock).VerifyAsync(
            SteamIdentity.FromAccountId(expected),
            previousPids ?? [100],
            offline,
            // The account had no login record before: any record is a new one,
            // so these tests are about the OTHER rules. The coordinator tests
            // cover the comparison with what was there.
            before ?? OfflineSignInBaseline.From(null),
            options ?? Fast);

    [Fact]
    public async Task Ignores_stale_state_holding_the_old_account_and_pid()
    {
        // ActiveProcess still names the OLD pid and account before the new
        // client registers. Observed live as pid=0 / stale readings at t=0.
        var mock = Scripted(
            MockSteamAdapter.SignedIn(1111, 100),   // stale: pid is a previous pid
            MockSteamAdapter.SignedIn(1111, 100),
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.SignedIn(2222, 200),
            MockSteamAdapter.SignedIn(2222, 200),
            MockSteamAdapter.SignedIn(2222, 200));
        mock.LivePids.Add(100); // the old pid is briefly still live

        var result = await Run(mock, 2222);

        Assert.Equal(SwitchOutcome.Completed, result.Outcome);
        Assert.Equal(2222u, result.Observed!.Value.AccountId);
    }

    [Fact]
    public async Task Does_not_call_a_normal_startup_gap_authentication_required()
    {
        // Measured live: nobody is signed in for 2-4s during EVERY successful start.
        var mock = Scripted(
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.SignedIn(3333, 200),
            MockSteamAdapter.SignedIn(3333, 200),
            MockSteamAdapter.SignedIn(3333, 200));

        var result = await Run(mock, 3333, options: Fast with { NotSignedInDwell = TimeSpan.FromSeconds(4) });

        Assert.Equal(SwitchOutcome.Completed, result.Outcome);
    }

    [Fact]
    public async Task Reports_authentication_required_when_nobody_signs_in_for_long_enough()
    {
        var mock = Scripted(MockSteamAdapter.NotSignedIn(200));

        var result = await Run(mock, 4444);

        Assert.Equal(SwitchOutcome.AuthenticationRequired, result.Outcome);
    }

    [Fact]
    public async Task Offline_target_reports_OfflineNoSession_not_authentication_required()
    {
        // Accounts flagged WantsOfflineMode never populate ActiveUser at all:
        // 0 across 26 consecutive polls on three real accounts. Calling that
        // "authentication required" was a false failure on half the accounts.
        var mock = Scripted(MockSteamAdapter.NotSignedIn(200));

        var result = await Run(mock, 5555, offline: true);

        Assert.Equal(SwitchOutcome.OfflineNoSession, result.Outcome);
    }

    [Fact]
    public async Task Offline_flag_does_not_suppress_a_real_sign_in()
    {
        var mock = Scripted(
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.SignedIn(5150, 200),
            MockSteamAdapter.SignedIn(5150, 200),
            MockSteamAdapter.SignedIn(5150, 200));

        var result = await Run(mock, 5150, offline: true);

        Assert.Equal(SwitchOutcome.Completed, result.Outcome);
    }

    [Fact]
    public async Task Reports_identity_mismatch_when_a_different_account_signs_in()
    {
        var mock = Scripted(
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.SignedIn(9999, 200),
            MockSteamAdapter.SignedIn(9999, 200),
            MockSteamAdapter.SignedIn(9999, 200));

        var result = await Run(mock, 1234);

        Assert.Equal(SwitchOutcome.IdentityMismatch, result.Outcome);
        Assert.Equal(9999u, result.Observed!.Value.AccountId);
    }

    [Fact]
    public async Task Reports_SteamDidNotStart_when_no_fresh_client_ever_appears()
    {
        // The TcNo issue #539 shape: "Steam icon appears briefly then vanishes".
        var mock = new MockSteamAdapter { SteamRunning = false };
        mock.StateScript.Add(MockSteamAdapter.NoClient());

        var result = await Run(mock, 6666);

        Assert.Equal(SwitchOutcome.SteamDidNotStart, result.Outcome);
    }

    [Fact]
    public async Task Requires_consecutive_stable_readings_before_deciding()
    {
        // A single torn reading of the wrong account must not decide.
        var mock = Scripted(
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.SignedIn(8888, 200),  // torn
            MockSteamAdapter.SignedIn(7777, 200),
            MockSteamAdapter.SignedIn(7777, 200),
            MockSteamAdapter.SignedIn(7777, 200));

        var result = await Run(mock, 7777);

        Assert.Equal(SwitchOutcome.Completed, result.Outcome);
    }

    [Fact]
    public async Task Never_trusts_a_reused_previous_pid_as_success()
    {
        var mock = Scripted(MockSteamAdapter.SignedIn(1234, 200));

        // 200 is a PREVIOUS pid, so even the expected account must not verify.
        var result = await Run(mock, 1234, previousPids: [200]);

        Assert.NotEqual(SwitchOutcome.Completed, result.Outcome);
        Assert.Equal(SwitchOutcome.SteamDidNotStart, result.Outcome);
    }

    [Fact]
    public async Task Never_trusts_a_pid_that_is_not_a_live_process()
    {
        // ActiveProcess can retain a dead pid after a crash or hard kill.
        var mock = new MockSteamAdapter { SteamRunning = true };
        mock.LivePids.Add(999);                                  // live client is 999
        mock.StateScript.Add(MockSteamAdapter.SignedIn(1234, 777)); // registry says 777

        var result = await Run(mock, 1234);

        Assert.NotEqual(SwitchOutcome.Completed, result.Outcome);
    }

    [Fact]
    public async Task Records_an_observation_trail_for_diagnostics()
    {
        var mock = Scripted(
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.SignedIn(4242, 200),
            MockSteamAdapter.SignedIn(4242, 200),
            MockSteamAdapter.SignedIn(4242, 200));

        var result = await Run(mock, 4242);

        Assert.True(result.Observations.Count >= 4);
        Assert.Contains(result.Observations, o => o.TrustedReading);
    }

    [Fact]
    public async Task Honours_cancellation()
    {
        var mock = Scripted(MockSteamAdapter.NotSignedIn(200));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ActiveAccountVerifier(mock).VerifyAsync(
                SteamIdentity.FromAccountId(1), [100], false, OfflineSignInBaseline.Unknown,
                Fast with { NotSignedInDwell = TimeSpan.FromSeconds(30) }, cts.Token));
    }

    // ---------------------------------------------- offline-mode accounts
    //
    // An account with WantsOfflineMode=1 NEVER populates ActiveUser, so the
    // usual verification can only ever say "I could not tell". Measured on a
    // real account: Steam rewrote that account's Timestamp in loginusers.vdf
    // three seconds AFTER the client process started, so Steam does record
    // an offline login and the record can be dated against the process.
    //
    // Every test below also exists to pin a way of DECLINING, because the
    // failure mode that matters is claiming a switch that did not happen.

    /// <summary>
    /// A client start time in the recent PAST. It used to be a hardcoded
    /// 2026-12-14 14:36:14 UTC, taken from the real measurement -- which is
    /// ahead of the wall clock for part of that day and for ever before it,
    /// so every fixture built on it looked like a future stamp the moment
    /// C1's upper bound arrived. Relative to now, it also cannot rot.
    /// </summary>
    private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow.AddMinutes(-10);

    private static MockSteamAdapter OfflineMock(
        DateTimeOffset? startedAt, params SteamAccountInfo[] accounts)
    {
        // Never signs in: exactly what an offline-mode account does.
        var mock = Scripted(
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.NotSignedIn(200),
            MockSteamAdapter.NotSignedIn(200));
        mock.SteamStartedAt = startedAt;
        foreach (var a in accounts) mock.AddAccount(a);
        return mock;
    }

    [Fact]
    public async Task An_offline_account_that_steam_logged_in_is_verified_as_offline()
    {
        var mock = OfflineMock(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddSeconds(3)),
            MockSteamAdapter.Account(5555, "b", lastSeen: Started.AddHours(-2)));

        var result = await Run(mock, 4444, offline: true);

        Assert.Equal(SwitchOutcome.OfflineSessionVerified, result.Outcome);
        Assert.Equal(4444u, result.Observed!.Value.AccountId);
        Assert.Equal(Started.AddSeconds(3), result.OfflineSignInAt);
    }

    [Fact]
    public async Task An_offline_verified_switch_is_not_reported_as_an_online_one()
    {
        // VerifiedActive means "signed in and active ONLINE" and is read in
        // that sense throughout. Folding offline into it would make the two
        // indistinguishable for every caller at once.
        var report = new SwitchReport
        {
            Outcome = SwitchOutcome.OfflineSessionVerified,
            Stage = SwitchStage.VerifyingActiveAccount,
            Reason = "x",
            Target = SteamIdentity.FromAccountId(4444),
            TargetWantsOfflineMode = true,
        };

        Assert.False(report.VerifiedActive);
        Assert.True(report.VerifiedOfflineSession);
        Assert.True(report.ReachedTarget);
    }

    [Fact]
    public async Task A_login_record_older_than_the_client_does_not_count()
    {
        // The whole point of the anchor. Without it, any account that had
        // EVER been logged in would verify for ever -- including one Steam
        // never touched this time.
        var mock = OfflineMock(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddMinutes(-30)));

        var result = await Run(mock, 4444, offline: true);

        Assert.Equal(SwitchOutcome.OfflineNoSession, result.Outcome);
        Assert.Null(result.OfflineSignInAt);
    }

    [Fact]
    public async Task A_newer_login_by_another_account_declines_rather_than_guesses()
    {
        // Our account's record is fresh enough, but somebody else's is
        // newer -- so Steam did not settle on ours, and saying it did would
        // be the exact false success this project exists not to produce.
        var mock = OfflineMock(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddSeconds(3)),
            MockSteamAdapter.Account(5555, "b", lastSeen: Started.AddSeconds(9)));

        var result = await Run(mock, 4444, offline: true);

        Assert.Equal(SwitchOutcome.OfflineNoSession, result.Outcome);
    }

    [Fact]
    public async Task With_no_readable_client_start_time_it_declines()
    {
        // No anchor means the timestamp cannot be dated, so there is nothing
        // to verify against. Declining loses information; guessing invents it.
        var mock = OfflineMock(
            null,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddSeconds(3)));

        var result = await Run(mock, 4444, offline: true);

        Assert.Equal(SwitchOutcome.OfflineNoSession, result.Outcome);
    }

    [Fact]
    public async Task An_online_account_that_never_signs_in_is_still_authentication_required()
    {
        // The offline path must not swallow the ONLINE failure case. An
        // account with no offline flag that never signs in means Steam is
        // asking for something, and that is a different message entirely.
        var mock = OfflineMock(
            Started,
            MockSteamAdapter.Account(4444, "a", lastSeen: Started.AddSeconds(3)));

        var result = await Run(mock, 4444, offline: false);

        Assert.Equal(SwitchOutcome.AuthenticationRequired, result.Outcome);
    }

    [Fact]
    public async Task A_login_record_in_the_same_second_as_the_start_still_counts()
    {
        // One-second granularity on the timestamp, and a different clock from
        // the process start time. An exact comparison would reject genuine
        // logins; the slack exists for that and is pinned here so it cannot
        // be tightened back to zero unnoticed.
        var mock = OfflineMock(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: DateTimeOffset.FromUnixTimeSeconds(Started.ToUnixTimeSeconds())));

        var result = await Run(mock, 4444, offline: true);

        Assert.Equal(SwitchOutcome.OfflineSessionVerified, result.Outcome);
    }

    [Fact]
    public async Task A_login_record_that_appears_a_few_polls_late_is_still_verified()
    {
        // The defect this pins: the evidence used to be checked exactly ONCE,
        // the instant the dwell expired. Steam's write was measured at about
        // three seconds after the process started on ONE machine; a slower one
        // writing a moment later would have been unverifiable for ever, and
        // every fixture that sets lastSeen before the run starts passes
        // regardless. The record here does not exist until the fourth read.
        var late = MockSteamAdapter.Account(
            4444, "a", offline: true, lastSeen: Started.AddSeconds(3));
        var notYet = MockSteamAdapter.Account(
            4444, "a", offline: true, lastSeen: Started.AddHours(-3));

        var mock = OfflineMock(Started, notYet);
        mock.BeforeRememberedAccountsRead = read =>
        {
            if (read >= 4) mock.ReplaceAccounts(late);
        };

        var options = Fast with
        {
            OfflineDwell = TimeSpan.FromMilliseconds(10),
            OfflineEvidenceGrace = TimeSpan.FromSeconds(2),
        };

        var result = await Run(mock, 4444, offline: true, options: options);

        Assert.Equal(SwitchOutcome.OfflineSessionVerified, result.Outcome);
        Assert.Equal(Started.AddSeconds(3), result.OfflineSignInAt);
    }

    [Fact]
    public async Task A_record_that_never_appears_gives_up_rather_than_waiting_out_the_timeout()
    {
        // The other half: the grace must END. Without a bound, an offline
        // switch that cannot be verified would hang on the full 150-second
        // timeout instead of reporting "could not tell".
        var mock = OfflineMock(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddHours(-3)));

        var options = Fast with
        {
            Timeout = TimeSpan.FromSeconds(30),
            OfflineDwell = TimeSpan.FromMilliseconds(10),
            OfflineEvidenceGrace = TimeSpan.FromMilliseconds(200),
        };

        var result = await Run(mock, 4444, offline: true, options: options);

        Assert.Equal(SwitchOutcome.OfflineNoSession, result.Outcome);
        Assert.True(result.Elapsed < TimeSpan.FromSeconds(5),
            $"gave up after {result.Elapsed.TotalSeconds:F1}s; the grace is meant to bound this");
    }

    // ------------------------------------- "consecutive" means consecutive
    //
    // Found by an independent pre-release review (F3): an untrusted reading
    // was skipped, not counted as a break, and no pid was part of the run. So
    // three readings with a gap between them, or from three different clients,
    // passed as three in a row. Each script below ends in a state whose
    // verdict differs between the two behaviours.

    [Fact]
    public async Task An_untrusted_reading_breaks_the_run_of_stable_readings()
    {
        var mock = Scripted(
            MockSteamAdapter.SignedIn(7777, 200),
            MockSteamAdapter.SignedIn(7777, 100),   // a previous pid: not trusted
            MockSteamAdapter.SignedIn(7777, 200),
            MockSteamAdapter.SignedIn(7777, 200),
            MockSteamAdapter.NotSignedIn(200));     // and then nobody, for good

        var result = await Run(mock, 7777);

        Assert.Equal(SwitchOutcome.AuthenticationRequired, result.Outcome);
    }

    [Fact]
    public async Task Readings_from_different_clients_are_not_one_run()
    {
        var mock = Scripted(
            MockSteamAdapter.SignedIn(7777, 200),
            MockSteamAdapter.SignedIn(7777, 201),
            MockSteamAdapter.SignedIn(7777, 202),
            MockSteamAdapter.NotSignedIn(202));
        mock.LivePids.AddRange([201, 202]);

        var result = await Run(mock, 7777);

        Assert.Equal(SwitchOutcome.AuthenticationRequired, result.Outcome);
    }

    [Theory]
    [InlineData(false)]   // nobody could be asked for most of the dwell
    [InlineData(true)]    // a different client was asked
    public async Task The_not_signed_in_dwell_is_one_unbroken_stretch_of_one_client(bool newClient)
    {
        // One reading of "nobody", then a long stretch that is not that
        // client saying "nobody", then one more. The dwell has not passed.
        var script = new List<SteamActiveState> { MockSteamAdapter.NotSignedIn(200) };
        for (var i = 0; i < 12; i++) script.Add(MockSteamAdapter.NotSignedIn(100));
        var last = newClient ? 201 : 200;
        script.Add(MockSteamAdapter.NotSignedIn(last));
        for (var i = 0; i < 3; i++) script.Add(MockSteamAdapter.SignedIn(7777, last));
        var mock = Scripted([.. script]);
        mock.LivePids.Add(201);

        var result = await Run(mock, 7777, options: Fast with
        {
            PollInterval = TimeSpan.FromMilliseconds(20),
            NotSignedInDwell = TimeSpan.FromMilliseconds(150),
        });

        Assert.Equal(SwitchOutcome.Completed, result.Outcome);
    }

    [Fact]
    public async Task Three_readings_in_a_row_from_one_client_still_verify()
    {
        // The normal path, unchanged: exactly StableReads readings decide.
        var mock = Scripted(
            MockSteamAdapter.SignedIn(7777, 100),
            MockSteamAdapter.SignedIn(7777, 200),
            MockSteamAdapter.SignedIn(7777, 200),
            MockSteamAdapter.SignedIn(7777, 200),
            MockSteamAdapter.NotSignedIn(200));

        var result = await Run(mock, 7777);

        Assert.Equal(SwitchOutcome.Completed, result.Outcome);
        Assert.Equal(4, result.Observations.Count);
    }

    [Theory]
    [InlineData(false)]   // the record from before could not be read
    [InlineData(true)]    // the verified client started after the record
    public async Task An_offline_record_that_cannot_be_tied_to_this_client_is_not_verified(bool laterClient)
    {
        var mock = Scripted(MockSteamAdapter.NotSignedIn(200));
        mock.SteamStartedAt = Started;
        if (laterClient) mock.StartedAtByProcess[200] = Started.AddSeconds(8);
        mock.ReplaceAccounts(MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddSeconds(3)));

        var result = await Run(mock, 4444, offline: true,
            before: laterClient ? OfflineSignInBaseline.From(null) : OfflineSignInBaseline.Unknown);

        Assert.Equal(SwitchOutcome.OfflineNoSession, result.Outcome);
    }

    [Fact]
    public async Task From_an_online_account_to_an_offline_one_verifies_after_the_stale_readings()
    {
        // The shape measured on a real switch: Steam does not clear
        // ActiveProcess when it starts offline, so the registry goes on naming
        // the previous ONLINE account and its dead pid until the new client
        // registers. The login stamp was one second after that client started.
        var mock = Scripted(
            MockSteamAdapter.SignedIn(1111, 100),
            MockSteamAdapter.SignedIn(1111, 100),
            MockSteamAdapter.NotSignedIn(200));
        mock.SteamStartedAt = Started.AddDays(-1);        // the oldest client seen
        mock.StartedAtByProcess[200] = Started;           // the one being verified
        mock.ReplaceAccounts(MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddSeconds(1)));

        var result = await Run(mock, 4444, offline: true, before: OfflineSignInBaseline.From(Started.AddDays(-9)));

        Assert.Equal(SwitchOutcome.OfflineSessionVerified, result.Outcome);
    }
}
