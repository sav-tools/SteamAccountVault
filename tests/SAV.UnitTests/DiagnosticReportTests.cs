using SAV.Core;
using SAV.Diagnostics;
using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The diagnostic export is the most likely place for an identifier or a secret
/// to escape, because it is designed to be copied out and shared. These tests
/// assert it cannot happen.
/// </summary>
public class DiagnosticReportTests
{
    // Synthetic accounts well away from any real account id.
    private const uint AccountA = 4242;
    private const uint AccountB = 8888;

    private static DiagnosticReport.Input Sample(SwitchReport? lastSwitch = null) => new()
    {
        Install = new SteamInstallInfo
        {
            Found = true, ExecutableExists = true,
            InstallPath = @"C:\MockSteam", ExecutablePath = @"C:\MockSteam\steam.exe",
            BootstrapperVersion = "11.0.0.0", ClientBuild = "1794536281",
        },
        ActiveState = new SteamActiveState
        {
            Kind = ActiveStateKind.SignedIn,
            Identity = SteamIdentity.FromAccountId(AccountA),
            ProcessId = 4321,
        },
        SteamProcessCount = 1,
        HelperProcessCount = 7,
        RunningAppId = 0,
        Accounts =
        [
            MockSteamAdapter.Account(AccountA, "alice", autoLogin: true),
            MockSteamAdapter.Account(AccountB, "bob", offline: true),
        ],
        LastSwitch = lastSwitch,
        DatabaseHealth = "ok",
        RecentErrors = ["nothing recent"],
    };

    [Fact]
    public void Contains_no_full_steam_id_for_any_account()
    {
        var report = DiagnosticReport.Build(Sample());

        foreach (var account in new[] { AccountA, AccountB })
        {
            var full = SteamIdentity.FromAccountId(account).SteamId64.ToString();
            Assert.DoesNotContain(full, report, StringComparison.Ordinal);
            Assert.DoesNotContain(account.ToString(), report, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Uses_last_four_handles_instead()
    {
        var report = DiagnosticReport.Build(Sample());

        Assert.Contains(SteamIdentity.FromAccountId(AccountA).Handle, report, StringComparison.Ordinal);
        Assert.Contains(SteamIdentity.FromAccountId(AccountB).Handle, report, StringComparison.Ordinal);
    }

    [Fact]
    public void Verification_trail_is_masked_even_though_it_holds_raw_account_ids()
    {
        // VerificationObservation legitimately stores the raw AccountID because
        // the verifier compares it. The export must not carry it through.
        var switchReport = new SwitchReport
        {
            Outcome = SwitchOutcome.Completed,
            Stage = SwitchStage.VerifyingActiveAccount,
            Reason = "verified",
            Target = SteamIdentity.FromAccountId(AccountA),
            Stages = [SwitchStage.Preflight, SwitchStage.Completed],
            Observations =
            [
                new VerificationObservation(TimeSpan.FromSeconds(1), 0, 300, true, true),
                new VerificationObservation(TimeSpan.FromSeconds(2), AccountA, 300, true, true),
            ],
        };

        var report = DiagnosticReport.Build(Sample(switchReport));

        Assert.DoesNotContain(AccountA.ToString(), report, StringComparison.Ordinal);
        Assert.Contains("trusted=True", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Includes_the_fields_the_diagnostics_dashboard_needs()
    {
        var report = DiagnosticReport.Build(Sample());

        Assert.Contains("client build     : 1794536281", report, StringComparison.Ordinal);
        Assert.Contains("[accounts] count=2", report, StringComparison.Ordinal);
        Assert.Contains("offlineMode=1", report, StringComparison.Ordinal);
        Assert.Contains("[database] ok", report, StringComparison.Ordinal);
        Assert.Contains("no password, token, cookie", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Never_contains_account_names_or_persona_names()
    {
        // Login names are not secrets but are still personal data.
        var report = DiagnosticReport.Build(Sample());

        Assert.DoesNotContain("alice", report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bob", report, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Redact_strips_full_steam_ids_without_being_told_about_them()
    {
        // A full SteamID64 is unambiguous, so no caller hint is needed.
        var synthetic = SteamIdentity.FromAccountId(4242).SteamId64.ToString();

        var redacted = DiagnosticReport.Redact($"account {synthetic} signed in");

        Assert.DoesNotContain(synthetic, redacted, StringComparison.Ordinal);
        Assert.Contains("...9970", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_strips_account_ids_the_caller_names()
    {
        // A bare AccountID is not distinguishable from a build number or a
        // timestamp by shape, so the caller supplies the ones it knows.
        var redacted = DiagnosticReport.Redact($"ActiveUser = {AccountA}", [AccountA]);

        Assert.DoesNotContain(AccountA.ToString(), redacted, StringComparison.Ordinal);
        Assert.Contains(SteamIdentity.FromAccountId(AccountA).Handle, redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_does_not_eat_the_steam_client_build_number()
    {
        // Regression: a blanket 9-10 digit rule removed the client build, which
        // is one of the fields a diagnostic report exists to show.
        const string build = "1794536281";

        var redacted = DiagnosticReport.Redact($"client build : {build}", [AccountA]);

        Assert.Contains(build, redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_does_not_eat_unix_timestamps()
    {
        var redacted = DiagnosticReport.Redact("lastSeen epoch 1790000000", [AccountA]);

        Assert.Contains("1790000000", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_keeps_the_steam_id_base_constant_readable()
    {
        // The epoch is arithmetic, not an identifier.
        var text = $"base is {SteamIdentity.SteamId64Base}";

        Assert.Contains(SteamIdentity.SteamId64Base.ToString(), DiagnosticReport.Redact(text), StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_cannot_remove_an_alias_and_this_is_the_documented_limit()
    {
        // Pinning a LIMITATION on purpose, not a capability. An audit read
        // "with a redaction backstop" as a stronger claim than the code
        // supports, so the boundary is asserted here: Redact handles
        // recognisable shapes -- full SteamID64s and AccountIDs it is told
        // about -- and an alias is arbitrary text with no shape at all.
        //
        // Widening it is not the fix. A previous version blanked any 9-10 digit
        // run as a possible AccountID and destroyed the Steam client build
        // number, which the test above still guards. Labels are instead kept
        // out of shared artefacts at the source: the report never writes one,
        // and errors.log withholds the message of the one exception type that
        // quotes them.
        //
        // If this test ever starts failing because Redact grew label handling,
        // check what else that change eats before deleting the test -- and
        // update PRIVACY_POLICY.md and FINAL_SECURITY_AUDIT.md, which both now
        // describe this boundary to the user.
        const string alias = "my smurf account";

        var redacted = DiagnosticReport.Redact($"The alias '{alias}' is already in use.", [AccountA]);

        Assert.Contains(alias, redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void A_report_with_a_last_switch_says_what_it_was()
    {
        // [last switch] read "none in this session" however many switches had
        // run, because nothing held the last report -- the first section anyone
        // would look at after a switch went wrong.
        var report = DiagnosticReport.Build(Sample(new SwitchReport
        {
            Outcome = SwitchOutcome.Completed,
            Stage = SwitchStage.Completed,
            Reason = "verified",
            Target = SteamIdentity.FromAccountId(AccountA),
            DryRun = false,
        }));

        Assert.DoesNotContain("none in this session", report, StringComparison.Ordinal);
        Assert.Contains("Completed", report, StringComparison.Ordinal);
        Assert.Contains("dry run        : False", report, StringComparison.Ordinal);
        Assert.DoesNotContain(AccountA.ToString(), report, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dry_run_is_labelled_as_one()
    {
        // Reporting an inert rehearsal without saying so reads as a real
        // attempt against the user's Steam install.
        var report = DiagnosticReport.Build(Sample(new SwitchReport
        {
            Outcome = SwitchOutcome.DryRunOk,
            Stage = SwitchStage.Completed,
            Reason = "dry run",
            DryRun = true,
        }));

        Assert.Contains("dry run        : True", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Redact_leaves_short_numbers_such_as_app_ids_and_pids_alone()
    {
        var redacted = DiagnosticReport.Redact("RunningAppID = 730, pid = 19216, helpers = 7", [AccountA]);

        Assert.Contains("730", redacted, StringComparison.Ordinal);
        Assert.Contains("19216", redacted, StringComparison.Ordinal);
        Assert.Contains("helpers = 7", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Report_for_an_unverified_switch_says_so_plainly()
    {
        var switchReport = new SwitchReport
        {
            Outcome = SwitchOutcome.SwitchedNotSignedIn,
            Stage = SwitchStage.VerifyingActiveAccount,
            Reason = "offline account, unverified",
            Target = SteamIdentity.FromAccountId(AccountB),
            TargetWantsOfflineMode = true,
        };

        var report = DiagnosticReport.Build(Sample(switchReport));

        Assert.Contains("outcome        : SwitchedNotSignedIn", report, StringComparison.Ordinal);
        // Both senses are printed now: "verified : False" beside
        // "outcome : OfflineSessionVerified" read as a contradiction.
        Assert.Contains("verified online: False", report, StringComparison.Ordinal);
        Assert.Contains("verified offline: False", report, StringComparison.Ordinal);
        Assert.Contains("target offline : True", report, StringComparison.Ordinal);
    }
}
