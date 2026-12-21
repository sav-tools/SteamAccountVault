using SAV.Core;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The pairing of Steam's remembered sessions with SAV's stored records.
///
/// <para>This is the behaviour the user asked for in so many words: a stored
/// record must not be hidden merely because Steam has stopped remembering its
/// authentication session. Before the merge existed the list was built from
/// Steam's side alone, so a dropped session took the user's alias, group,
/// notes and favourite out of the interface with it.</para>
/// </summary>
public class AccountListMergeTests
{
    // Synthetic AccountIDs only. Real identifiers never enter a test file in
    // this repository; the pre-commit hook enforces it.
    private static SteamAccountInfo Session(
        uint accountId, string name, string? persona = null, bool remember = true)
        => new()
        {
            Identity = SteamIdentity.FromAccountId(accountId),
            AccountName = name,
            PersonaName = persona,
            RememberPassword = remember,
        };

    private static AccountRecord Record(
        string alias, uint? accountId = null, string? name = null,
        string? group = null, string? notes = null, bool favorite = false)
        => new()
        {
            Id = Guid.NewGuid(),
            Alias = alias,
            Identity = accountId is { } id ? SteamIdentity.FromAccountId(id) : null,
            AccountName = name,
            Group = group,
            Notes = notes,
            Favorite = favorite,
        };

    [Fact]
    public void A_record_Steam_has_forgotten_still_appears_in_the_list()
    {
        // The whole point. Steam reports nothing; the record must survive.
        var merged = AccountListMerge.Build(
            [],
            [Record("the spare one", accountId: 4001, group: "Testing", notes: "second account")]);

        var row = Assert.Single(merged);
        Assert.Null(row.Steam);
        Assert.NotNull(row.Record);
        Assert.Equal("the spare one", row.Record!.Alias);
        Assert.Equal("Testing", row.Record.Group);
        Assert.Equal("second account", row.Record.Notes);
    }

    [Fact]
    public void A_record_and_its_live_session_are_one_row_not_two()
    {
        var merged = AccountListMerge.Build(
            [Session(4001, "acct-0001")],
            [Record("my main", accountId: 4001)]);

        var row = Assert.Single(merged);
        Assert.NotNull(row.Steam);
        Assert.NotNull(row.Record);
        Assert.Equal("my main", row.Record!.Alias);
    }

    [Fact]
    public void A_record_with_no_identity_is_matched_by_account_name()
    {
        // A record can be stored before it has ever been matched to a
        // session, so it has no AccountID. Matching on the name as well is
        // what stops one account showing up as two rows, one of them
        // apparently forgotten.
        var merged = AccountListMerge.Build(
            [Session(4002, "acct-0002")],
            [Record("named only", accountId: null, name: "acct-0002")]);

        var row = Assert.Single(merged);
        Assert.NotNull(row.Steam);
        Assert.Equal("named only", row.Record!.Alias);
    }

    [Fact]
    public void Matching_by_name_ignores_case()
    {
        var merged = AccountListMerge.Build(
            [Session(4002, "Acct-0002")],
            [Record("named only", accountId: null, name: "acct-0002")]);

        Assert.Single(merged);
        Assert.NotNull(Assert.Single(merged).Record);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_record_with_neither_an_identity_nor_a_name_is_not_matched_to_a_stranger(string? stored)
    {
        var merged = AccountListMerge.Build(
            [Session(4003, "acct-0003")],
            [Record("floating", accountId: null, name: stored)]);

        Assert.Equal(2, merged.Count);
        Assert.NotNull(merged[0].Steam);
        Assert.Null(merged[0].Record);
        Assert.Null(merged[1].Steam);
        Assert.Equal("floating", merged[1].Record!.Alias);
    }

    [Fact]
    public void An_empty_stored_name_does_not_make_every_such_record_the_same_account()
    {
        // The empty-string case needs its own test, and this one earns the
        // claim. A previous version of the test above asserted it in a
        // comment while passing only null, so removing the length check from
        // the name comparison left the whole suite green: with
        // "is not null" in its place, null still fails and nothing noticed.
        //
        // Two nameless records and one nameless session: each record must
        // stand alone, or the user's aliases collapse onto one row.
        var merged = AccountListMerge.Build(
            [Session(4003, "")],
            [Record("first", accountId: null, name: ""),
             Record("second", accountId: null, name: "")]);

        Assert.Equal(3, merged.Count);
        Assert.Null(merged[0].Record);
        Assert.Equal(["first", "second"], merged.Skip(1).Select(m => m.Record!.Alias));
    }

    [Fact]
    public void An_account_Steam_remembers_with_nothing_stored_still_appears()
    {
        var merged = AccountListMerge.Build([Session(4004, "acct-0004")], []);

        var row = Assert.Single(merged);
        Assert.NotNull(row.Steam);
        Assert.Null(row.Record);
    }

    [Fact]
    public void Accounts_that_can_be_switched_to_come_before_the_forgotten_ones()
    {
        // The user is looking at the top of the list, and the rows up there
        // should be the ones that can actually do something.
        var merged = AccountListMerge.Build(
            [Session(4005, "acct-0005"), Session(4009, "acct-0009")],
            [Record("forgotten", accountId: 4006), Record("live", accountId: 4005)]);

        Assert.Equal(3, merged.Count);
        Assert.NotNull(merged[0].Steam);
        Assert.NotNull(merged[1].Steam);
        Assert.Null(merged[2].Steam);
        Assert.Equal("forgotten", merged[2].Record!.Alias);

        // And the live record went to its own session, not to the other one.
        Assert.Equal("live", merged[0].Record!.Alias);
        Assert.Null(merged[1].Record);
    }

    [Fact]
    public void Steams_own_order_is_kept()
    {
        var merged = AccountListMerge.Build(
            [Session(4011, "acct-0011"), Session(4012, "acct-0012"), Session(4013, "acct-0013")],
            []);

        Assert.Equal(
            [4011u, 4012u, 4013u],
            merged.Select(m => m.Steam!.Identity.AccountId));
    }

    [Fact]
    public void One_record_is_never_claimed_by_two_sessions()
    {
        // Two sessions, one record that matches the first by id and the
        // second by name. Without the matched set the record would be paired
        // twice and the user would see their alias on two different accounts.
        var merged = AccountListMerge.Build(
            [Session(4007, "acct-0007"), Session(4008, "acct-0007")],
            [Record("mine", accountId: 4007, name: "acct-0007")]);

        Assert.Equal(2, merged.Count);
        Assert.Equal(1, merged.Count(m => m.Record is not null));
    }

    [Fact]
    public void Nothing_known_at_all_is_an_empty_list_not_a_failure()
    {
        Assert.Empty(AccountListMerge.Build([], []));
    }

    [Fact]
    public void Many_forgotten_records_are_all_kept()
    {
        // Unlimited record capacity is a stated requirement, and the merge is
        // the one place that could quietly drop some.
        var records = Enumerable.Range(0, 500)
            .Select(i => Record($"acct {i}", accountId: (uint)(5000 + i)))
            .ToList();

        var merged = AccountListMerge.Build([], records);

        Assert.Equal(500, merged.Count);
        Assert.All(merged, m => Assert.Null(m.Steam));
        Assert.Equal(500, merged.Select(m => m.Record!.Id).Distinct().Count());
    }
}
