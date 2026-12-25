using SAV.Core;
using Xunit;

namespace SAV.IntegrationTests;

/// <summary>
/// Trial switches for one account that is in use and one that is not. The real
/// Steam test uses it on whatever state Steam happens to be in; the unit tests
/// run the same code on simulated Steam in every state, because the real one
/// passed for weeks and failed the first time Steam was in an offline session.
/// </summary>
internal static class DryRunCheck
{
    /// <summary>Which of the two there were to try.</summary>
    public static async Task<(bool InUse, bool Other)> EveryDryRunIsInert(ISteamAdapter adapter)
    {
        var coordinator = new SwitchCoordinator(adapter);
        var accounts = adapter.GetRememberedAccounts();

        // The account in use is asked of the preflight, not of ActiveUser: in an
        // offline session ActiveUser is 0, and "the first account that is not
        // signed in" was then the very account in use. For that one the right
        // answer is "no change needed", and when it is the only account Steam
        // remembers there is no other to try.
        var inUse = accounts.Where(a => coordinator.Preflight(a.AccountName).TargetAlreadyActive).ToList();
        Assert.True(inUse.Count <= 1, "more than one account is reported as the one in use");
        var other = accounts.FirstOrDefault(a => !coordinator.Preflight(a.AccountName).TargetAlreadyActive);

        // While a game runs SAV refuses every switch, the trial ones too.
        var game = adapter.GetRunningAppId() != 0;
        if (inUse.Count == 1)
            await Try(coordinator, inUse[0].AccountName, game ? SwitchOutcome.Failed : SwitchOutcome.NoChangeNeeded, game);
        if (other is not null)
            await Try(coordinator, other.AccountName, game ? SwitchOutcome.Failed : SwitchOutcome.DryRunOk, game);
        return (inUse.Count == 1, other is not null);
    }

    private static async Task Try(SwitchCoordinator coordinator, string name, SwitchOutcome expected, bool game)
    {
        var report = await coordinator.SwitchAsync(new SwitchRequest { TargetAccountName = name, Execute = false });

        Assert.Equal(expected, report.Outcome);
        if (game) Assert.True(report.Reason?.Contains("game is running", StringComparison.Ordinal) == true, "refused for another reason");
        Assert.True(report.DryRun);
        Assert.False(report.VerifiedActive);
    }
}
