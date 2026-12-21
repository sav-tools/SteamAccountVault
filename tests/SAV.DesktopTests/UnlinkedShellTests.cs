using SAV.Core;
using SAV.Desktop.ViewModels;
using SAV.Localization;
using SAV.Steam;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// 1.0.1, through the view model the window actually binds: separate counts
/// for Steam accounts, unlinked records and previously remembered accounts,
/// and link, merge and delete for records that name no Steam account.
///
/// <para>The arrangement mirrors the user's real list in miniature: accounts
/// Steam remembers, labels imported with no identity, and -- the case that
/// must keep its old wording -- a record for an account Steam really has
/// stopped listing.</para>
/// </summary>
public class UnlinkedShellTests
{
    private static AccountRecord Label(string alias, string? group = null, string? notes = null,
        bool favorite = false, bool archived = false) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Group = group,
        Notes = notes,
        Favorite = favorite,
        Archived = archived,
    };

    [Fact]
    public void Steam_accounts_unlinked_records_and_previously_remembered_are_counted_apart()
    {
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.AddAccount(MockSteamAdapter.Account(2222, "acct-2222"));
                store.Save(ShellHarness.Record(3333, "acct-3333", "Dropped by Steam"));
                store.Save(Label("Imported A"));
                store.Save(Label("Imported B", archived: true));
            },
            c =>
            {
                var s = c.Shell;
                Assert.Equal(2, s.SteamAccountCount);
                Assert.Equal(2, s.UnlinkedCount);       // archived ones too, like every other tile
                Assert.Equal(1, s.ForgottenCount);      // only the record that names an account
                Assert.Equal(5, s.TotalAccounts);       // rows, for the navigation badge

                // The add-account window prints SteamAccountCount and then
                // these names under it; the two must describe the same set.
                var names = s.SteamAccountNames();
                Assert.Equal(2, names.Count);
                Assert.DoesNotContain("Dropped by Steam", names);
                Assert.DoesNotContain("Imported A", names);
                Assert.DoesNotContain("Imported B", names);

                Assert.Equal(AccountDisplayStatus.PreviouslyRemembered,
                    s.Accounts.Single(a => a.DisplayName == "Dropped by Steam").Status);
                var imported = s.Accounts.Single(a => a.DisplayName == "Imported A");
                Assert.Equal(AccountDisplayStatus.Unlinked, imported.Status);
                Assert.Equal(Strings.Get("Status.Unlinked"), imported.StatusText);
                Assert.True(imported.IsUnlinked);
                Assert.False(imported.IsForgottenBySteam);
                Assert.True(imported.HasNoSession);
                Assert.False(imported.CanSwitch);
            });
    }

    [Fact]
    public void The_status_filter_offers_Unlinked_and_it_selects_only_unlinked_rows()
    {
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                store.Save(ShellHarness.Record(3333, "acct-3333", "Dropped by Steam"));
                store.Save(Label("Imported A"));
            },
            c =>
            {
                var choice = c.Shell.StatusChoices.Single(x => x.Status == AccountDisplayStatus.Unlinked);
                c.Shell.SelectedStatus = choice;

                var shown = c.Shell.AccountsView.Cast<AccountItemViewModel>().ToList();
                Assert.Equal("Imported A", Assert.Single(shown).DisplayName);
            });
    }

    [Fact]
    public void Suggestions_label_rows_but_select_and_write_nothing()
    {
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "unrelated"));
                steam.AddAccount(MockSteamAdapter.Account(2222, "oldlabel-main"));
                store.Save(Label("oldlabel"));
            },
            c =>
            {
                var label = c.Shell.Accounts.Single(a => a.IsUnlinked);
                var targets = c.Shell.LinkTargetsFor(label);

                Assert.Equal(2, targets.Count);
                Assert.Equal("oldlabel-main", targets[0].Account.AccountName);
                Assert.Equal(LegacyRecordLink.MatchReason.AliasOverlapsAccountName, targets[0].Suggested);
                Assert.Null(targets[1].Suggested);

                // Asking for suggestions changed nothing.
                Assert.False(c.Store.List().Single().IsLinked);
                Assert.Equal(1, c.Shell.UnlinkedCount);
            });
    }

    [Fact]
    public void Linking_to_an_account_with_no_record_turns_two_rows_into_one()
    {
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                store.Save(Label("My label", group: "Old group", notes: "kept", favorite: true));
            },
            c =>
            {
                var label = c.Shell.Accounts.Single(a => a.IsUnlinked);
                var target = c.Shell.Accounts.Single(a => a.Steam is not null);
                Assert.Null(c.Shell.PlanFor(label, target));

                Assert.True(c.Shell.LinkOrMerge(label, target, choices: null));

                var row = Assert.Single(c.Shell.Accounts);
                Assert.Equal(("My label", "Old group", "kept", true), (row.DisplayName, row.Group, row.Notes, row.IsFavorite));
                Assert.Equal(AccountDisplayStatus.Remembered, row.Status);
                Assert.Equal(0, c.Shell.UnlinkedCount);
                Assert.Equal(1, c.Shell.SteamAccountCount);
            });
    }

    [Fact]
    public void Merging_without_an_answer_for_every_conflict_changes_nothing_and_says_why()
    {
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                store.Save(ShellHarness.Record(1111, "acct-1111", "Main", group: "G1"));
                store.Save(Label("My label", group: "G2"));
            },
            c =>
            {
                var label = c.Shell.Accounts.Single(a => a.IsUnlinked);
                var target = c.Shell.Accounts.Single(a => a.Steam is not null);
                var plan = c.Shell.PlanFor(label, target);
                Assert.NotNull(plan);
                Assert.Equal([MergeField.Alias, MergeField.Group], plan!.Conflicts.ToArray());

                Assert.False(c.Shell.LinkOrMerge(label, target,
                    new Dictionary<MergeField, MergeChoice> { [MergeField.Alias] = MergeChoice.Unlinked }));
                Assert.Equal(Strings.Get("Link.ChooseAll"), c.Shell.StorageMessage);
                Assert.Equal(2, c.Store.Count());

                Assert.True(c.Shell.LinkOrMerge(label, target, new Dictionary<MergeField, MergeChoice>
                {
                    [MergeField.Alias] = MergeChoice.Unlinked,
                    [MergeField.Group] = MergeChoice.Linked,
                }));

                var row = Assert.Single(c.Shell.Accounts);
                Assert.Equal(("My label", "G1"), (row.DisplayName, row.Group));
                Assert.Equal(1, c.Store.Count());
                Assert.Equal(0, c.Shell.UnlinkedCount);
                Assert.Equal(0, c.Shell.ForgottenCount);
            });
    }

    [Fact]
    public void Linking_never_leaves_a_second_record_for_the_same_account()
    {
        // The duplicate the plain link would have produced: an account's
        // record plus a label linked to the same account. That second record
        // would have been listed as Previously Remembered beside the live row.
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                store.Save(ShellHarness.Record(1111, "acct-1111", "Main"));
                store.Save(Label("Imported"));
            },
            c =>
            {
                var label = c.Shell.Accounts.Single(a => a.IsUnlinked);
                var target = c.Shell.Accounts.Single(a => a.Steam is not null);

                // The account already has a record, so this is a merge, not a
                // link -- and the store would refuse a link here regardless.
                Assert.NotNull(c.Shell.PlanFor(label, target));
                Assert.True(c.Shell.LinkOrMerge(label, target,
                    new Dictionary<MergeField, MergeChoice> { [MergeField.Alias] = MergeChoice.Linked }));

                Assert.Single(c.Store.List());
                Assert.Single(c.Shell.Accounts);
                Assert.Equal(0, c.Shell.ForgottenCount);
            });
    }

    [Fact]
    public void Delete_removes_an_unlinked_record_and_is_refused_for_any_other_row()
    {
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                store.Save(ShellHarness.Record(3333, "acct-3333", "Dropped by Steam"));
                store.Save(Label("Unwanted"));
            },
            c =>
            {
                var forgotten = c.Shell.Accounts.Single(a => a.IsForgottenBySteam);
                Assert.False(c.Shell.DeleteUnlinkedRecord(forgotten));
                Assert.Equal(2, c.Store.Count());

                var label = c.Shell.Accounts.Single(a => a.IsUnlinked);
                Assert.True(c.Shell.DeleteUnlinkedRecord(label));

                Assert.Equal(1, c.Store.Count());
                Assert.DoesNotContain(c.Shell.Accounts, a => a.IsUnlinked);
                Assert.Equal(0, c.Shell.UnlinkedCount);
                Assert.Equal(1, c.Shell.ForgottenCount);
            });
    }

    [Fact]
    public void The_link_and_delete_commands_only_open_their_dialogs_for_unlinked_rows()
    {
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                store.Save(ShellHarness.Record(3333, "acct-3333", "Dropped by Steam"));
                store.Save(Label("Imported"));
            },
            c =>
            {
                var asked = new List<string>();
                c.Shell.LinkAccountRequested += (_, a) => asked.Add("link:" + a.DisplayName);
                c.Shell.DeleteUnlinkedRequested += (_, a) => asked.Add("delete:" + a.DisplayName);

                foreach (var row in c.Shell.Accounts.ToList())
                {
                    c.Shell.LinkUnlinkedCommand.Execute(row);
                    c.Shell.DeleteUnlinkedCommand.Execute(row);
                }

                Assert.Equal(["link:Imported", "delete:Imported"], asked.ToArray());

                // Opening a dialog is all a command does: nothing was written.
                Assert.Equal(2, c.Store.Count());
            });
    }
}
