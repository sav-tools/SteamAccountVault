using SAV.Core;
using SAV.Steam;
using Xunit;

namespace SAV.IntegrationTests;

/// <summary>
/// READ-ONLY tests against the real Steam installation on this machine.
///
/// These are <b>skipped unless</b> <c>SAV_RUN_REAL_STEAM_TESTS=1</c> is set, so
/// CI and ordinary `dotnet test` runs never touch Steam. Nothing here writes a
/// registry value, writes a file, starts or stops Steam, or reads any
/// authentication material.
///
/// Their purpose is to confirm the C# adapter agrees with the PowerShell
/// prototype whose behaviour was verified live on 2026-12-06.
/// </summary>
public sealed class RealSteamFact : FactAttribute
{
    public RealSteamFact()
    {
        if (Environment.GetEnvironmentVariable("SAV_RUN_REAL_STEAM_TESTS") != "1")
            Skip = "Set SAV_RUN_REAL_STEAM_TESTS=1 to run read-only tests against the real Steam client.";
    }
}

public class RealSteamReadOnlyTests
{
    private static readonly WindowsSteamAdapter Adapter = new();

    [RealSteamFact]
    public void Finds_the_steam_installation_and_the_real_client_build()
    {
        var install = Adapter.GetInstall();

        Assert.True(install.Found, "Steam installation not found.");
        Assert.True(install.ExecutableExists, "steam.exe not found.");

        // The client build must come from bootstrap_log.txt, not steam.exe's
        // file version. It is a bare integer like 1794536281.
        Assert.False(string.IsNullOrWhiteSpace(install.ClientBuild));
        Assert.True(install.ClientBuild!.All(char.IsDigit),
            $"client build '{install.ClientBuild}' should be the numeric build from bootstrap_log.txt");
        Assert.NotEqual(install.BootstrapperVersion, install.ClientBuild);
    }

    [RealSteamFact]
    public void Discovers_remembered_accounts_with_usable_metadata()
    {
        var accounts = Adapter.GetRememberedAccounts();

        Assert.NotEmpty(accounts);
        foreach (var a in accounts)
        {
            Assert.True(a.Identity.IsValid);
            Assert.False(string.IsNullOrWhiteSpace(a.AccountName));
            // Identity must round-trip through both numeric spaces.
            //
            // Asserted as a bool with fixed text, not Assert.Equal. Every
            // assertion in this file runs against the real client, and xUnit
            // prints the values it compared when one fails -- so an Equal here
            // puts a real AccountID in the failure output, which goes into a
            // log, a CI record, or an AI transcript. The brief forbids exactly
            // that, and a test that only leaks when it fails is still a test
            // that leaks. Fixed text says enough to debug: the identity is in
            // Steam's own files, two commands away.
            Assert.True(
                a.Identity.AccountId == SteamIdentity.FromSteamId64(a.Identity.SteamId64).AccountId,
                "an account's identity did not round-trip between AccountID and SteamID64");
        }

        // Steam marks at most one account as its current selection.
        Assert.True(accounts.Count(a => a.AutoLogin) <= 1);
    }

    [RealSteamFact]
    public void Active_state_is_self_consistent()
    {
        var state = Adapter.GetActiveState();
        var livePids = Adapter.GetSteamProcessIds();

        switch (state.Kind)
        {
            case ActiveStateKind.SignedIn:
                Assert.NotNull(state.Identity);
                Assert.True(state.Identity!.Value.IsValid);
                // The signed-in account must be one Steam remembers.
                // Assert.Contains over a collection prints the whole
                // collection on failure, which here is every remembered
                // account with its name and ID.
                Assert.True(
                    Adapter.GetRememberedAccounts()
                        .Any(a => a.Identity.AccountId == state.Identity!.Value.AccountId),
                    "the signed-in account is not in Steam's remembered list");
                break;

            case ActiveStateKind.NotSignedIn:
                // This state requires a LIVE client; a dead pid must not produce it.
                Assert.Contains(state.ProcessId, livePids);
                break;

            case ActiveStateKind.SignedOut:
            case ActiveStateKind.Unknown:
                break;
        }
    }

    [RealSteamFact]
    public void Selected_account_matches_the_marker_steam_maintains()
    {
        var selected = Adapter.GetSelectedAccount();
        var marked = Adapter.GetRememberedAccounts().FirstOrDefault(a => a.AutoLogin);

        if (marked is null)
            Assert.True(selected is null, "Steam marks no account, but SAV reported one selected");
        else
            Assert.True(
                marked.Identity.AccountId == selected?.AccountId,
                "SAV's selected account does not match the account Steam has marked");
    }

    [RealSteamFact]
    public void The_real_loginusers_file_passes_the_round_trip_safety_gate()
    {
        // If this ever fails, the file uses a construct the parser does not
        // model and SAV must refuse to write it.
        var install = Adapter.GetInstall();
        var path = Path.Combine(install.InstallPath!, "config", "loginusers.vdf");
        Assert.True(File.Exists(path));

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();

        Assert.True(Vdf.RoundTrips(text, out var reason), $"round-trip gate failed: {reason}");
    }

    [RealSteamFact]
    public async Task Preflight_is_consistent_with_the_live_machine_state()
    {
        var coordinator = new SwitchCoordinator(Adapter);
        var accounts = Adapter.GetRememberedAccounts();
        var active = Adapter.GetActiveState();

        // An account Steam does not remember is always refused.
        Assert.False(coordinator.Preflight("definitely_not_a_real_account_xyz").CanSwitch);

        foreach (var account in accounts)
        {
            var pre = coordinator.Preflight(account.AccountName);
            Assert.True(
                account.Identity.AccountId == pre.Resolved?.AccountId,
                "preflight resolved the target account name to a different identity");
            Assert.Equal(account.WantsOfflineMode, pre.TargetWantsOfflineMode);

            if (active.Kind == ActiveStateKind.SignedIn
                && active.Identity?.AccountId == account.Identity.AccountId)
            {
                Assert.True(pre.TargetAlreadyActive);
            }
        }

        // A dry run must remain completely inert.
        var target = accounts.First(a =>
            active.Identity is null || a.Identity.AccountId != active.Identity.Value.AccountId);
        var before = File.GetLastWriteTimeUtc(
            Path.Combine(Adapter.GetInstall().InstallPath!, "config", "loginusers.vdf"));

        var report = await coordinator.SwitchAsync(new SwitchRequest
        {
            TargetAccountName = target.AccountName,
            Execute = false,
        });

        Assert.Equal(SwitchOutcome.DryRunOk, report.Outcome);
        Assert.True(report.DryRun);
        Assert.False(report.VerifiedActive);
        Assert.Equal(before, File.GetLastWriteTimeUtc(
            Path.Combine(Adapter.GetInstall().InstallPath!, "config", "loginusers.vdf")));
    }

    [RealSteamFact]
    public void Preflight_refuses_to_switch_while_a_game_is_running()
    {
        var appId = Adapter.GetRunningAppId();
        var accounts = Adapter.GetRememberedAccounts();
        var pre = new SwitchCoordinator(Adapter).Preflight(accounts.First().AccountName);

        if (appId != 0)
            Assert.Contains(pre.Blockers, b => b.Contains("game is running", StringComparison.Ordinal));
        else
            Assert.DoesNotContain(pre.Blockers, b => b.Contains("game is running", StringComparison.Ordinal));
    }

    [RealSteamFact]
    public void The_real_config_vdf_still_yields_its_accounts_block_and_nothing_past_it()
    {
        // The one check that would notice ReadBlock becoming too strict.
        //
        // ReadBlock now keeps a line only where Vdf.Parse would accept it, and
        // returns nothing at all when it meets a line the parser refuses. That
        // is the right direction for a leak, but it has a failure mode of its
        // own: a shape the real config.vdf uses and this project has not
        // thought of would turn the name map silently empty. Nothing else here
        // would catch that, because the map is only a fallback for accounts
        // whose loginusers.vdf entry has no AccountName, and on this machine
        // every entry has one -- so every other test would still pass.
        //
        // Read-only, and allowed: CLAUDE.md permits reading config.vdf for the
        // Accounts name map and forbids reading values.
        //
        // This comment said "a failure here cannot print a real identifier"
        // while three of the assertions below were Assert.Single,
        // Assert.Equal and Assert.DoesNotContain -- every one of which prints
        // what it found. Against the real config.vdf that is account names,
        // and in the DoesNotContain case the depot decryption key the
        // assertion exists to keep out. A test that leaks only when it fails
        // is still a test that leaks, and the failure output is precisely
        // what gets pasted into a bug report. They are booleans with fixed
        // text now, and the claim is true.
        var install = Adapter.GetInstall();
        Assert.True(install.Found);

        var configVdf = Path.Combine(install.InstallPath!, "config", "config.vdf");
        Assert.True(File.Exists(configVdf), "config.vdf not found; this test needs the real client.");

        using var stream = new FileStream(
            configVdf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 4096);
        using var reader = new StreamReader(stream);
        var block = VdfBlocks.ReadBlock(reader, "Accounts", maxDepth: 2);

        Assert.False(block.Length == 0, "ReadBlock returned nothing for the real config.vdf");

        // Exactly one top-level block, and it is the one that was asked for.
        //
        // Neither of these is Assert.Single or Assert.Equal, for the reason
        // given above: both print what they found, and what they would have
        // found here is the contents of the real config.vdf -- account names
        // if ReadBlock returned the block, and whatever followed it if it did
        // not. The counts and the fixed text are enough to act on.
        var parsed = Vdf.Parse(block);
        Assert.True(parsed.Keys.Count == 1,
            $"the returned text parsed to {parsed.Keys.Count} top-level blocks rather than one");
        Assert.True(parsed.Keys[0] == "Accounts",
            "the returned text's single top-level block is not the Accounts block");

        var accounts = parsed.Find("Accounts")!;
        Assert.NotEmpty(accounts.Keys);

        // Every entry carries a SteamID in the 7656119... space. Counted, not
        // named: the assertion message must never contain one.
        var withSteamId = accounts.Keys.Count(k =>
            accounts[k]?.FindValue("SteamID") is { } v
            && v.StartsWith("7656119", StringComparison.Ordinal));
        Assert.True(withSteamId > 0, $"none of the {accounts.Keys.Count} entries carries a SteamID");

        // And the point of the whole method: nothing from past the block.
        //
        // Assert.DoesNotContain prints the haystack around the match. Here the
        // haystack is the real config.vdf and the needle is a depot decryption
        // key, so the one assertion whose whole purpose is to stop that
        // material being read would have printed it on failure -- into a log,
        // a CI record, or an AI transcript. The comment above this block used
        // to claim a failure could not print a real identifier; it could, and
        // this is what makes it true.
        Assert.False(block.Contains("DecryptionKey", StringComparison.Ordinal),
            "the returned text contains depot key material from past the Accounts block");
        Assert.False(block.Contains("depots", StringComparison.Ordinal),
            "the returned text reaches into the depots block");
        Assert.True(block.Length < stream.Length,
            $"returned {block.Length} characters of a {stream.Length}-byte file");
    }
}
