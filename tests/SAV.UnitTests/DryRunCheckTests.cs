using SAV.Core;
using SAV.IntegrationTests;
using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The real-Steam test's own logic, on simulated Steam: with Steam closed, online
/// and offline, in a game, and with no second account to try.
/// </summary>
public sealed class DryRunCheckTests
{
    [Theory]
    [InlineData("closed", false, false, true)]
    [InlineData("online", false, true, true)]
    [InlineData("offline", false, true, true)]
    [InlineData("online", true, true, false)]
    [InlineData("offline", true, true, false)]
    [InlineData("online, in a game", false, true, true)]
    [InlineData("offline, in a game", false, true, true)]
    public async Task Trial_switches_are_inert_in_every_state(string state, bool onlyOne, bool expectInUse, bool expectOther)
    {
        var started = DateTimeOffset.UtcNow.AddMinutes(-10);
        var game = state.EndsWith("in a game", StringComparison.Ordinal);
        state = state.Split(',')[0];
        var mock = new MockSteamAdapter { SteamRunning = state != "closed", RunningAppId = game ? 70u : 0u };
        // First in the list on purpose: that is what the old test picked.
        mock.AddAccount(MockSteamAdapter.Account(1111, "used", offline: state == "offline",
            lastSeen: state == "offline" ? started.AddSeconds(3) : null));
        if (!onlyOne) mock.AddAccount(MockSteamAdapter.Account(2222, "other"));
        if (state != "closed") mock.SteamStartedAt = started;
        if (state == "online") mock.StateScript.Add(MockSteamAdapter.SignedIn(1111, 200));

        var tried = await DryRunCheck.EveryDryRunIsInert(mock);

        Assert.Equal((expectInUse, expectOther), tried);
        Assert.Equal(0, mock.StartCount);
        Assert.Null(mock.SelectedAccountName);
    }
}
