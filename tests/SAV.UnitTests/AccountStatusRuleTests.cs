using SAV.Core;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// What SAV tells the user about an account it cannot switch to.
///
/// <para>These exist because the account list used to be built purely from the
/// sessions Steam currently remembers. When Steam dropped one, the record and
/// everything the user had put on it -- their own name for the account, its
/// group, their notes -- disappeared from the interface. Nothing was deleted,
/// but nothing could reach it either.</para>
///
/// <para>The rule is tested here rather than through the view model because
/// this repository's own rules record that logic in the WPF project has no
/// automated coverage, and a user-visible defect has already shipped that
/// way.</para>
/// </summary>
public class AccountStatusRuleTests
{
    private static AccountDisplayStatus Decide(
        bool switching = false,
        bool active = false,
        bool archived = false,
        bool hasSession = true,
        bool hasRecord = true,
        bool offline = false,
        bool remember = true,
        bool linked = true)
        => AccountStatusRule.Decide(switching, active, archived, hasSession, hasRecord, offline, remember, linked);

    [Fact]
    public void A_record_Steam_has_forgotten_is_not_reported_as_needing_a_password()
    {
        // The distinction is the point. AuthenticationRequired means Steam
        // still lists the account and wants a password; a user seeing it will
        // reasonably press Switch. PreviouslyRemembered means Steam has no
        // session at all, so there is nothing to switch to and pressing
        // Switch could not work.
        Assert.Equal(
            AccountDisplayStatus.PreviouslyRemembered,
            Decide(hasSession: false, hasRecord: true));
    }

    [Fact]
    public void An_account_Steam_has_forgotten_cannot_be_switched_to()
    {
        Assert.False(AccountStatusRule.CanSwitch(hasSteamSession: false, isActive: false));
    }

    [Fact]
    public void The_account_already_signed_in_is_not_offered_as_a_switch_target()
    {
        Assert.False(AccountStatusRule.CanSwitch(hasSteamSession: true, isActive: true));
    }

    [Fact]
    public void An_account_Steam_remembers_can_be_switched_to()
    {
        Assert.True(AccountStatusRule.CanSwitch(hasSteamSession: true, isActive: false));
    }

    [Fact]
    public void A_switch_in_progress_outranks_every_other_status()
    {
        // Including the states that would otherwise win, so this is not just
        // asserting the first line of the method against a default case.
        Assert.Equal(AccountDisplayStatus.Switching, Decide(switching: true, active: true));
        Assert.Equal(AccountDisplayStatus.Switching, Decide(switching: true, archived: true));
        Assert.Equal(
            AccountDisplayStatus.Switching,
            Decide(switching: true, hasSession: false));
    }

    [Fact]
    public void The_active_account_is_reported_as_active_even_if_it_is_archived()
    {
        Assert.Equal(AccountDisplayStatus.Active, Decide(active: true, archived: true));
    }

    [Fact]
    public void An_archived_account_says_so_rather_than_repeating_what_Steam_thinks()
    {
        // The user filed it away. That decision is theirs and it is what the
        // list should show, whatever Steam currently reports about it.
        Assert.Equal(AccountDisplayStatus.Archived, Decide(archived: true, remember: true));
        Assert.Equal(AccountDisplayStatus.Archived, Decide(archived: true, offline: true));
        Assert.Equal(
            AccountDisplayStatus.Archived,
            Decide(archived: true, hasSession: false));
    }

    [Fact]
    public void An_account_that_starts_offline_is_still_reported_as_starting_offline()
    {
        // Regression guard. These accounts can never populate ActiveUser, so
        // conflating them with the forgotten ones would make a verified
        // switch look like a failure.
        Assert.Equal(AccountDisplayStatus.StartsOffline, Decide(offline: true));
    }

    [Fact]
    public void Steam_remembering_an_account_is_never_reported_as_ready()
    {
        // Whether a remembered session still works is only knowable by trying
        // it: Steam's own logs show a token being rejected and cleared with
        // no warning. The brief allows "Ready" only when reliably verifiable,
        // so this status does not exist and must not be added here.
        var status = Decide(remember: true);

        Assert.Equal(AccountDisplayStatus.Remembered, status);
        Assert.DoesNotContain("Ready", Enum.GetNames<AccountDisplayStatus>());
    }

    [Fact]
    public void An_account_Steam_lists_without_a_remembered_password_asks_for_one()
    {
        Assert.Equal(AccountDisplayStatus.AuthenticationRequired, Decide(remember: false));
    }

    [Fact]
    public void Nothing_known_about_an_account_is_reported_as_unknown_not_invented()
    {
        Assert.Equal(
            AccountDisplayStatus.Unknown,
            Decide(hasSession: false, hasRecord: false));
    }

    [Fact]
    public void Every_status_the_user_was_promised_exists()
    {
        // The requirement named these five by name. A rename would otherwise
        // only show up by someone looking at the window.
        var names = Enum.GetNames<AccountDisplayStatus>();

        Assert.Contains("Active", names);
        Assert.Contains("PreviouslyRemembered", names);
        Assert.Contains("AuthenticationRequired", names);
        Assert.Contains("Unknown", names);
        Assert.Contains("Archived", names);
    }

    // ---- what the list shows ----

    private static bool Matches(
        string name = "alpha",
        string account = "acct-0001",
        string? group = null,
        string? notes = null,
        AccountDisplayStatus status = AccountDisplayStatus.Remembered,
        AccountDisplayStatus? statusFilter = null,
        bool archived = false,
        bool showArchived = false,
        string? search = null)
        => AccountStatusRule.Matches(
            name, account, group, notes, status, statusFilter, archived, showArchived, search);

    [Fact]
    public void An_archived_account_is_out_of_the_way_until_it_is_asked_for()
    {
        Assert.False(Matches(archived: true));
        Assert.True(Matches(archived: true, showArchived: true));
    }

    [Fact]
    public void A_search_still_finds_an_archived_account()
    {
        // Hiding it here would read as SAV having lost the account, which is
        // the exact impression this whole feature exists to prevent.
        Assert.True(Matches(name: "alpha", archived: true, showArchived: false, search: "alph"));
    }

    [Fact]
    public void A_search_that_matches_nothing_hides_the_account()
    {
        // Without this the archived-and-searching case above would pass even
        // if Matches returned true for everything during a search.
        Assert.False(Matches(name: "alpha", archived: true, search: "zzz"));
        Assert.False(Matches(name: "alpha", search: "zzz"));
    }

    [Fact]
    public void Notes_and_group_are_searchable_as_well_as_names()
    {
        Assert.True(Matches(notes: "the spare one for testing", search: "spare"));
        Assert.True(Matches(group: "Family", search: "fami"));
        Assert.True(Matches(account: "acct-0042", search: "0042"));
    }

    [Fact]
    public void An_account_with_no_group_or_notes_does_not_break_a_search()
    {
        Assert.False(Matches(group: null, notes: null, search: "anything"));
    }

    [Fact]
    public void Blank_search_text_is_not_treated_as_a_search()
    {
        // Whitespace reaching the filter as a real query would empty the list
        // and look like data loss.
        Assert.True(Matches(search: "   "));
        Assert.True(Matches(search: ""));
        Assert.True(Matches(search: null));
        Assert.False(Matches(archived: true, search: "   "));
    }

    [Fact]
    public void Searching_ignores_case_in_both_directions()
    {
        Assert.True(Matches(name: "Alpha", search: "ALPHA"));
        Assert.True(Matches(name: "ALPHA", search: "alpha"));
    }

    // ---- the status filter ----

    [Fact]
    public void Filtering_to_archived_shows_the_archived_accounts()
    {
        // The defect this closes: the status filter and the show-archived
        // toggle were applied as two separate tests, so choosing "Archived"
        // while the toggle was off -- the obvious thing to do -- passed every
        // archived account on the first test and then hid every one of them
        // on the second. The list came back empty, which reads as SAV having
        // lost them.
        Assert.True(Matches(
            status: AccountDisplayStatus.Archived,
            statusFilter: AccountDisplayStatus.Archived,
            archived: true,
            showArchived: false));
    }

    [Fact]
    public void Filtering_to_archived_does_not_drag_in_everything_else()
    {
        // Guards the fix from being "return true when Archived is chosen".
        Assert.False(Matches(
            status: AccountDisplayStatus.Remembered,
            statusFilter: AccountDisplayStatus.Archived,
            archived: false));
    }

    [Fact]
    public void A_status_filter_hides_the_other_statuses()
    {
        Assert.True(Matches(
            status: AccountDisplayStatus.PreviouslyRemembered,
            statusFilter: AccountDisplayStatus.PreviouslyRemembered));

        Assert.False(Matches(
            status: AccountDisplayStatus.Remembered,
            statusFilter: AccountDisplayStatus.PreviouslyRemembered));
    }

    [Fact]
    public void No_status_filter_lets_every_status_through()
    {
        foreach (var status in Enum.GetValues<AccountDisplayStatus>())
        {
            if (status == AccountDisplayStatus.Archived) continue;   // hidden by the toggle, covered above
            Assert.True(Matches(status: status, statusFilter: null),
                $"{status} should be visible when no status filter is set");
        }
    }

    [Fact]
    public void A_status_filter_and_a_search_both_have_to_agree()
    {
        Assert.True(Matches(
            name: "alpha", status: AccountDisplayStatus.Remembered,
            statusFilter: AccountDisplayStatus.Remembered, search: "alph"));

        // Right status, wrong text.
        Assert.False(Matches(
            name: "alpha", status: AccountDisplayStatus.Remembered,
            statusFilter: AccountDisplayStatus.Remembered, search: "zzz"));

        // Right text, wrong status. A search must not override the filter.
        Assert.False(Matches(
            name: "alpha", status: AccountDisplayStatus.Active,
            statusFilter: AccountDisplayStatus.Remembered, search: "alph"));
    }

    // ------------------------------------------- the five reported states
    //
    // The brief asks for Active-Online, Active-Offline, Authentication
    // Required, Previously Remembered and Unverified to be clearly distinct.
    // Each test below pins one of them against the state that it is easiest
    // to collapse into.

    [Fact]
    public void An_offline_session_is_active_but_not_the_same_state_as_online()
    {
        var offline = AccountStatusRule.Decide(
            isSwitching: false, isActive: false, isArchived: false,
            hasSteamSession: true, hasRecord: true,
            wantsOfflineMode: true, rememberPassword: true, recordIsLinked: true,
            isActiveOffline: true);

        Assert.Equal(AccountDisplayStatus.ActiveOffline, offline);
        Assert.NotEqual(AccountDisplayStatus.Active, offline);
        // And not the PREFERENCE, which is a different statement entirely.
        Assert.NotEqual(AccountDisplayStatus.StartsOffline, offline);
    }

    [Fact]
    public void A_real_online_session_outranks_the_offline_evidence()
    {
        // If ActiveUser names the account, that is the better fact. The
        // offline signal is inference from a timestamp; this is not.
        var status = AccountStatusRule.Decide(
            isSwitching: false, isActive: true, isArchived: false,
            hasSteamSession: true, hasRecord: true,
            wantsOfflineMode: true, rememberPassword: true, recordIsLinked: true,
            isActiveOffline: true);

        Assert.Equal(AccountDisplayStatus.Active, status);
    }

    [Fact]
    public void An_unconfirmed_selection_is_unverified_and_not_an_auth_prompt()
    {
        // The distinction the brief asks for: "we cannot tell" is not "you
        // must go and authenticate". Conflating them sends the user hunting
        // for a problem that may not exist.
        var status = AccountStatusRule.Decide(
            isSwitching: false, isActive: false, isArchived: false,
            hasSteamSession: true, hasRecord: true,
            wantsOfflineMode: false, rememberPassword: true, recordIsLinked: true,
            isSelectedButUnconfirmed: true);

        Assert.Equal(AccountDisplayStatus.Unverified, status);
        Assert.NotEqual(AccountDisplayStatus.AuthenticationRequired, status);
    }

    [Fact]
    public void An_account_steam_has_forgotten_stays_previously_remembered()
    {
        // The new flags must not reach past the no-session branch: a record
        // with no Steam session cannot be active or selected, and saying
        // otherwise would offer a switch that cannot work.
        var status = AccountStatusRule.Decide(
            isSwitching: false, isActive: false, isArchived: false,
            hasSteamSession: false, hasRecord: true,
            wantsOfflineMode: false, rememberPassword: false, recordIsLinked: true,
            isSelectedButUnconfirmed: true);

        Assert.Equal(AccountDisplayStatus.PreviouslyRemembered, status);
    }

    [Fact]
    public void A_genuine_auth_prompt_is_still_reported_as_one()
    {
        // The other direction: adding Unverified must not swallow the state
        // where the user really does have to act.
        var status = AccountStatusRule.Decide(
            isSwitching: false, isActive: false, isArchived: false,
            hasSteamSession: true, hasRecord: true,
            wantsOfflineMode: false, rememberPassword: false, recordIsLinked: true);

        Assert.Equal(AccountDisplayStatus.AuthenticationRequired, status);
    }

    [Fact]
    public void Switching_to_the_account_already_active_offline_is_refused()
    {
        // It is already there. Offering the switch would shut Steam down and
        // relaunch it to reach the session the user is in.
        Assert.False(AccountStatusRule.CanSwitch(
            hasSteamSession: true, isActive: false, isActiveOffline: true));
        Assert.True(AccountStatusRule.CanSwitch(
            hasSteamSession: true, isActive: false, isActiveOffline: false));
    }

    [Fact]
    public void An_account_steam_has_forgotten_is_never_called_active_by_either_route()
    {
        // L12. The sibling test's comment claimed "the new flags must not
        // reach past the no-session branch: a record with no Steam session
        // cannot be ACTIVE or selected" -- but it only ever passed
        // isSelectedButUnconfirmed, so the active half went uncovered, and
        // Decide did return ActiveOffline for a forgotten account. It was
        // unreachable only because the WPF layer happened to check first.
        foreach (var (active, offline) in new[] { (true, false), (false, true), (true, true) })
        {
            var status = AccountStatusRule.Decide(
                isSwitching: false, isActive: active, isArchived: false,
                hasSteamSession: false, hasRecord: true,
                wantsOfflineMode: true, rememberPassword: true, recordIsLinked: true,
                isActiveOffline: offline);

            Assert.Equal(AccountDisplayStatus.PreviouslyRemembered, status);
        }
    }
}
