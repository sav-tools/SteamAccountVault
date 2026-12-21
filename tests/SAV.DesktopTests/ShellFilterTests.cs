using System.ComponentModel;
using SAV.Core;
using SAV.Steam;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// The filtered list staying truthful as things change underneath it.
///
/// <para>An <c>ICollectionView</c> does not re-filter when an item's
/// properties change -- only when something calls <c>Refresh()</c> on it. Two
/// paths changed items and never did, so the list on screen drifted away from
/// the filter the user had chosen.</para>
/// </summary>
[Collection("language")]
public class ShellFilterTests
{
    private static List<string> Rows(ICollectionView view) =>
        view.Cast<SAV.Desktop.ViewModels.AccountItemViewModel>().Select(a => a.AccountName).ToList();

    [Fact]
    public void The_poll_re_filters_the_list_when_the_active_account_changes()
    {
        // Steam's own switcher was used, so SAV's five-second poll is what
        // notices. With a status filter of Remembered showing, the account
        // that had just become Active stayed listed under Remembered.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.AddAccount(MockSteamAdapter.Account(2222, "acct-2222"));
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            c =>
            {
                c.Shell.StatusFilter = AccountDisplayStatus.Remembered;
                c.Shell.AccountsView.Refresh();
                Assert.Equal(["acct-1111", "acct-2222"], Rows(c.Shell.AccountsView));

                // Someone signs in to the first account in Steam itself.
                c.Steam.StateScript.Clear();
                c.Steam.StateScript.Add(MockSteamAdapter.SignedIn(1111, 4242));
                c.Shell.RefreshActiveOnly();

                Assert.True(c.Shell.Accounts[0].IsActive);
                Assert.Equal(["acct-2222"], Rows(c.Shell.AccountsView));
            });
    }

    [Fact]
    public void An_edit_re_filters_the_list()
    {
        // Editing an account out of the group being filtered on left it in
        // the list until some unrelated refresh came along.
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.AddAccount(MockSteamAdapter.Account(2222, "acct-2222"));
                store.Save(ShellHarness.Record(1111, "acct-1111", "One", group: "A"));
                store.Save(ShellHarness.Record(2222, "acct-2222", "Two", group: "A"));
            },
            c =>
            {
                c.Shell.SelectedGroup = "A";
                c.Shell.AccountsView.Refresh();
                Assert.Equal(2, Rows(c.Shell.AccountsView).Count);

                c.Shell.EditAccount(
                    c.Shell.Accounts[1], alias: null, group: "B", notes: null, color: null);

                Assert.Equal(["acct-1111"], Rows(c.Shell.AccountsView));
            });
    }

    [Fact]
    public void The_poll_never_calls_a_row_active_that_Steam_has_forgotten()
    {
        // The full refresh required a live session before painting a row
        // active; the poll did not. If the remembered-accounts list becomes
        // unreadable -- every row then showing as forgotten -- the next poll
        // painted one of them green and called it Active on a card that also
        // said Steam does not remember the account.
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.StateScript.Add(MockSteamAdapter.SignedIn(1111, 4242));
                store.Save(ShellHarness.Record(1111, "acct-1111", "Orphan"));
            },
            c =>
            {
                var row = c.Shell.Accounts.Single();
                Assert.True(row.IsForgottenBySteam);
                Assert.False(row.IsActive);

                c.Shell.RefreshActiveOnly();

                Assert.False(row.IsActive);
                Assert.False(row.CanSwitch);
            });
    }

    [Fact]
    public void The_poll_still_marks_a_remembered_row_active()
    {
        // The counter-test: the guard above must not have switched the whole
        // path off.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            c =>
            {
                Assert.False(c.Shell.Accounts[0].IsActive);

                c.Steam.StateScript.Clear();
                c.Steam.StateScript.Add(MockSteamAdapter.SignedIn(1111, 4242));
                c.Shell.RefreshActiveOnly();

                Assert.True(c.Shell.Accounts[0].IsActive);
            });
    }

    [Fact]
    public void A_batch_of_group_renames_is_resolved_before_any_of_it_is_applied()
    {
        // The dialog-level half of the chain defect, through the view model
        // and a real database rather than over the planner alone.
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.AddAccount(MockSteamAdapter.Account(2222, "acct-2222"));
                store.Save(ShellHarness.Record(1111, "acct-1111", "One", group: "A"));
                store.Save(ShellHarness.Record(2222, "acct-2222", "Two", group: "B"));
            },
            c =>
            {
                var saved = c.Shell.ApplyGroupChanges(
                    [new GroupRenamePlan.Rename("A", "B"), new GroupRenamePlan.Rename("B", "C")]);

                Assert.Equal(2, saved);

                var byName = c.Store.List().ToDictionary(r => r.AccountName!, r => r.Group);
                Assert.Equal("B", byName["acct-1111"]);
                Assert.Equal("C", byName["acct-2222"]);
            });
    }

    [Fact]
    public void A_rename_that_matches_nothing_reports_zero_rather_than_success()
    {
        ShellHarness.Run(
            (steam, _) => steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111")),
            c => Assert.Equal(
                0, c.Shell.ApplyGroupChanges([new GroupRenamePlan.Rename("Nowhere", "Else")])));
    }

    [Fact]
    public void Deleting_a_group_keeps_its_accounts()
    {
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                store.Save(ShellHarness.Record(1111, "acct-1111", "One", group: "A"));
            },
            c =>
            {
                Assert.Equal(1, c.Shell.DeleteGroup("A"));

                var saved = c.Store.List().Single();
                Assert.Null(saved.Group);
                Assert.Equal("One", saved.Alias);
                Assert.Single(c.Shell.Accounts);
            });
    }
}
