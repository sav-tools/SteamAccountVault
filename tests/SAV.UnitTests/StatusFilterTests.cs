using SAV.Core;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// The status filter against the archive flag. These two used to be folded
/// into one value, so each kept answering the other's question.
/// </summary>
public class StatusFilterTests
{
    /// <summary>
    /// The status the filter asks about: what Steam reports, with the user's
    /// filing decision taken out. Mirrors
    /// <c>AccountItemViewModel.StatusIgnoringArchive</c>.
    /// </summary>
    private static AccountDisplayStatus Unfiled(
        bool isActive = false, bool hasSession = true, bool hasRecord = true,
        bool offline = false, bool remember = true) =>
        AccountStatusRule.Decide(
            isSwitching: false, isActive: isActive, isArchived: false,
            hasSteamSession: hasSession, hasRecord: hasRecord,
            wantsOfflineMode: offline, rememberPassword: remember, recordIsLinked: true);

    private static bool Shown(
        AccountDisplayStatus unfiled,
        AccountDisplayStatus? filter,
        bool isArchived,
        bool showArchived = false,
        string? search = null) =>
        AccountStatusRule.Matches(
            "Display", "acct-1111", group: null, notes: null,
            statusIgnoringArchive: unfiled, statusFilter: filter,
            isArchived: isArchived, showArchived: showArchived, search: search);

    [Fact]
    public void The_archived_filter_shows_an_archived_account_the_user_is_signed_in_to()
    {
        // The defect: Decide returns Active before it looks at isArchived, so
        // this row's status was Active and the Archived choice compared
        // Active against Archived and missed it -- while the archive toggle
        // hid it from every other choice. Archive the account you are signed
        // in to and no filter in the interface could show the row, though the
        // header and the Active tile both named it.
        var unfiled = Unfiled(isActive: true);

        Assert.Equal(AccountDisplayStatus.Active, unfiled);
        Assert.True(Shown(unfiled, AccountDisplayStatus.Archived, isArchived: true));
    }

    [Fact]
    public void An_archived_remembered_account_is_still_remembered_to_the_filter()
    {
        // Archiving is a filing decision. It has no business removing an
        // account from a filter that asks what Steam reports.
        Assert.True(Shown(
            Unfiled(), AccountDisplayStatus.Remembered,
            isArchived: true, showArchived: true));
    }

    [Fact]
    public void An_archived_account_Steam_forgot_is_reachable_through_previously_remembered()
    {
        // This is the one that made a metric tile lie. ForgottenCount counts
        // every record with no session, archived or not, and the filter beside
        // it could not reach the archived ones at all: the tile read 2 and the
        // list showed 1.
        Assert.True(Shown(
            Unfiled(hasSession: false), AccountDisplayStatus.PreviouslyRemembered,
            isArchived: true, showArchived: true));
    }

    [Fact]
    public void The_archived_filter_does_not_show_accounts_that_are_not_archived()
    {
        // The counter-test. Without it, "the Archived filter shows archived
        // rows" would still pass if the filter had been made to show
        // everything.
        Assert.False(Shown(Unfiled(), AccountDisplayStatus.Archived, isArchived: false));
        Assert.False(Shown(
            Unfiled(isActive: true), AccountDisplayStatus.Archived, isArchived: false));
        Assert.False(Shown(
            Unfiled(hasSession: false), AccountDisplayStatus.Archived, isArchived: false));
    }

    [Fact]
    public void Over_every_combination_the_archived_filter_shows_exactly_the_archived_rows()
    {
        // Exhaustive over Decide's inputs rather than a handful of cases,
        // because the defect above was a specific pair of flags -- active and
        // archived -- that no hand-picked case happened to cover.
        var checked_ = 0;

        foreach (var isSwitching in Bools)
        foreach (var isActive in Bools)
        foreach (var isArchived in Bools)
        foreach (var hasSession in Bools)
        foreach (var hasRecord in Bools)
        foreach (var offline in Bools)
        foreach (var remember in Bools)
        {
            var unfiled = AccountStatusRule.Decide(
                isSwitching, isActive, isArchived: false,
                hasSession, hasRecord, offline, remember, recordIsLinked: true);

            // The toggle is implied by the choice, so this needs no second flag.
            var shown = Shown(unfiled, AccountDisplayStatus.Archived, isArchived);

            Assert.Equal(isArchived, shown);
            checked_++;
        }

        Assert.Equal(128, checked_);
    }

    [Fact]
    public void A_search_still_finds_an_archived_account_without_the_toggle()
    {
        // Unchanged behaviour, asserted here so the filter rework cannot
        // quietly drop it. Someone typing a name is looking for that account.
        Assert.True(Shown(Unfiled(), filter: null, isArchived: true, search: "Display"));
    }

    [Fact]
    public void The_status_filter_still_beats_a_search()
    {
        Assert.False(Shown(
            Unfiled(), AccountDisplayStatus.StartsOffline,
            isArchived: false, search: "Display"));
    }

    private static readonly bool[] Bools = [false, true];
}
