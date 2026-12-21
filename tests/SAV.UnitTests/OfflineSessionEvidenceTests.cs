using SAV.Core;
using SAV.Steam;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The one predicate that names the account in an offline session, shared by
/// the switch verifier and the account list's poll.
///
/// <para>Every test here is about a way of being WRONG. The dangerous answer
/// is a confident wrong name, so each condition that exists to prevent one is
/// pinned separately.</para>
/// </summary>
public class OfflineSessionEvidenceTests
{
    /// <summary>
    /// A client start time in the recent PAST. It used to be a hardcoded
    /// 2026-12-14 14:36:14 UTC, taken from the real measurement -- which is
    /// ahead of the wall clock for part of that day and for ever before it,
    /// so every fixture built on it looked like a future stamp the moment
    /// C1's upper bound arrived. Relative to now, it also cannot rot.
    /// </summary>
    private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow.AddMinutes(-10);

    private static MockSteamAdapter With(
        DateTimeOffset? startedAt, params SteamAccountInfo[] accounts)
    {
        var mock = new MockSteamAdapter { SteamRunning = true, SteamStartedAt = startedAt };
        foreach (var a in accounts) mock.AddAccount(a);
        return mock;
    }

    [Fact]
    public void Names_the_account_steam_logged_in_during_this_session()
    {
        var mock = With(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddSeconds(3)),
            MockSteamAdapter.Account(5555, "b", lastSeen: Started.AddHours(-2)));

        var signIn = OfflineSessionEvidence.Identify(mock);

        Assert.NotNull(signIn);
        Assert.Equal(4444u, signIn!.Value.Identity.AccountId);
        Assert.Equal(Started.AddSeconds(3), signIn.Value.At);
    }

    [Fact]
    public void Names_nobody_when_no_client_is_running()
    {
        // No anchor, so no timestamp can be dated. Steam not running at all
        // must never produce a name.
        var mock = With(
            null,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddSeconds(3)));

        Assert.Null(OfflineSessionEvidence.Identify(mock));
    }

    [Fact]
    public void Names_nobody_when_every_record_predates_the_client()
    {
        // Without this, any account ever logged in would be named for ever.
        var mock = With(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddMinutes(-30)),
            MockSteamAdapter.Account(5555, "b", lastSeen: Started.AddDays(-3)));

        Assert.Null(OfflineSessionEvidence.Identify(mock));
    }

    [Fact]
    public void Names_the_newest_when_several_logged_in_since_the_client_started()
    {
        var mock = With(
            Started,
            MockSteamAdapter.Account(4444, "a", lastSeen: Started.AddSeconds(3)),
            MockSteamAdapter.Account(5555, "b", offline: true, lastSeen: Started.AddSeconds(9)));

        Assert.Equal(5555u, OfflineSessionEvidence.Identify(mock)!.Value.Identity.AccountId);
    }

    [Fact]
    public void Names_nobody_when_two_accounts_tie_for_newest()
    {
        // A tie cannot be resolved, and guessing between two accounts is the
        // worst available answer: it would name the wrong one half the time.
        var tie = Started.AddSeconds(3);
        var mock = With(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: tie),
            MockSteamAdapter.Account(5555, "b", offline: true, lastSeen: tie));

        Assert.Null(OfflineSessionEvidence.Identify(mock));
    }

    [Fact]
    public void Counts_a_record_written_in_the_same_second_as_the_start()
    {
        // One-second granularity, and two different clocks. An exact
        // comparison would reject genuine sign-ins.
        var mock = With(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: DateTimeOffset.FromUnixTimeSeconds(Started.ToUnixTimeSeconds())));

        Assert.Equal(4444u, OfflineSessionEvidence.Identify(mock)!.Value.Identity.AccountId);
    }

    [Fact]
    public void Names_nobody_when_the_account_list_cannot_be_read()
    {
        // "Could not read the list" must be "cannot tell", never "nobody".
        var mock = With(Started);
        mock.BeforeRememberedAccountsRead = _ => throw new IOException("locked");

        Assert.Null(OfflineSessionEvidence.Identify(mock));
    }

    [Fact]
    public void A_record_stamped_in_the_future_is_ignored_rather_than_believed()
    {
        // C1. The floor was the ONLY bound, so a record dated ahead of the
        // wall clock won "newest at or after the floor" in every session
        // until the clock caught up -- permanently, since Steam only rewrites
        // a stamp on that account's next successful login.
        //
        // A future stamp is ordinary: a dual-boot Linux writing localtime to
        // the RTC, a dead CMOS battery, a resumed VM snapshot, or a user
        // moving the clock forward and back.
        //
        // Ignored rather than fatal: the bogus record drops out and a genuine
        // one still verifies, so one bad row cannot disable the feature.
        var now = DateTimeOffset.UtcNow;
        var mock = With(
            now.AddSeconds(-10),
            MockSteamAdapter.Account(4444, "future", offline: true, lastSeen: now.AddDays(3)),
            MockSteamAdapter.Account(5555, "real", offline: true, lastSeen: now.AddSeconds(-3)));

        var signIn = OfflineSessionEvidence.Identify(mock);

        Assert.NotNull(signIn);
        Assert.Equal(5555u, signIn!.Value.Identity.AccountId);
    }

    [Fact]
    public void A_future_record_alone_names_nobody()
    {
        // The simpler shape of C1: nobody signed in at all, one future stamp,
        // and the verifier reported it as a confirmed offline session.
        var now = DateTimeOffset.UtcNow;
        var mock = With(
            now.AddSeconds(-10),
            MockSteamAdapter.Account(4444, "future", offline: true, lastSeen: now.AddDays(3)));

        Assert.Null(OfflineSessionEvidence.Identify(mock));
    }

    [Fact]
    public void A_record_a_minute_before_the_client_started_is_not_this_session()
    {
        // M8. Every fixture sat at -1s or -30min, so nothing fell between and
        // the slack there was then could be widened from 5 seconds to 29 MINUTES with the
        // whole suite still green. The bound that keeps the previous session's
        // record out was untested in the only direction that matters.
        var mock = With(
            Started,
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: Started.AddSeconds(-60)));

        Assert.Null(OfflineSessionEvidence.Identify(mock));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void A_record_from_the_seconds_before_the_client_started_is_not_this_session(int seconds)
    {
        // F4 of the independent pre-release review. Five seconds of slack let
        // the PREVIOUS session's record through after a quick restart. The only
        // thing the slack was ever for is that Steam's stamp is a whole second.
        var second = DateTimeOffset.FromUnixTimeSeconds(Started.ToUnixTimeSeconds());
        var mock = With(
            second.AddMilliseconds(700),
            MockSteamAdapter.Account(4444, "a", offline: true, lastSeen: second.AddSeconds(-seconds)));

        Assert.Null(OfflineSessionEvidence.Identify(mock));
    }
}
