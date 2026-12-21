using SAV.Core;
using SAV.Infrastructure;
using SAV.Steam;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// Editing an account through the view model. Every test here is a defect an
/// independent review found by building this harness, and none of them could
/// be written before it existed.
/// </summary>
/// <remarks>
/// Not run in parallel with anything else that touches <c>Strings</c>: these
/// read localised labels while other collections change the language.
/// </remarks>
[Collection("language")]
public class ShellEditingTests
{
    [Fact]
    public void Changing_only_the_group_succeeds_when_two_accounts_share_a_persona_name()
    {
        // The headline defect. Both accounts report the persona name "Gamer".
        // Starring the first gives it a record whose alias is "Gamer"; the
        // edit dialog then opens on the second with "Gamer" pre-filled in the
        // alias box and sends it back with the group, so the save was refused
        // as a duplicate name the user never typed -- and the account ended up
        // with no record and therefore no group either.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.AddAccount(ShellHarness.Session(1111, "acct-1111", "Gamer"));
                steam.AddAccount(ShellHarness.Session(2222, "acct-2222", "Gamer"));
            },
            c =>
            {
                var first = c.Shell.Accounts[0];
                var second = c.Shell.Accounts[1];

                c.Shell.ToggleFavoriteCommand.Execute(first);
                Assert.Equal("Gamer", first.Record!.Alias);

                // Exactly what the dialog now sends: alias null, because the
                // user did not touch that box.
                var ok = c.Shell.EditAccount(second, alias: null, group: "Main", notes: null, color: null);

                Assert.True(ok, c.Shell.StorageMessage ?? "no message");
                Assert.NotNull(second.Record);
                Assert.Equal("Main", second.Record!.Group);

                // Two records, two distinct aliases, nothing lost.
                var stored = c.Store.List();
                Assert.Equal(2, stored.Count);
                Assert.Equal(2, stored.Select(r => r.AliasKey()).Distinct(StringComparer.Ordinal).Count());
            });
    }

    [Fact]
    public void A_notes_only_edit_keeps_a_colour_the_dialog_cannot_show()
    {
        // #9A7BD0 is not in the dialog's palette. Opening Edit to add a note
        // and pressing Save used to clear the colour, because the dialog fell
        // back to selecting Default and then sent that back as the value.
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                store.Save(ShellHarness.Record(1111, "acct-1111", "Mine", color: "#9A7BD0"));
            },
            c =>
            {
                var row = c.Shell.Accounts[0];
                Assert.Equal("#9A7BD0", row.Record!.Color);

                Assert.True(c.Shell.EditAccount(
                    row, alias: null, group: null, notes: "a note", color: null));

                Assert.Equal("#9A7BD0", c.Store.List().Single().Color);
                Assert.Equal("a note", c.Store.List().Single().Notes);
            });
    }

    [Fact]
    public void An_empty_box_still_clears_the_field_it_belongs_to()
    {
        // The counter-test for "null means unchanged". Without it, the fix
        // above would pass just as well if EditAccount ignored its arguments
        // entirely and clearing a group had stopped working.
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                store.Save(ShellHarness.Record(
                    1111, "acct-1111", "Mine", group: "Old", color: "#2F8FF0", notes: "old note"));
            },
            c =>
            {
                Assert.True(c.Shell.EditAccount(
                    c.Shell.Accounts[0], alias: null, group: "", notes: "", color: ""));

                var saved = c.Store.List().Single();
                Assert.Null(saved.Group);
                Assert.Null(saved.Notes);
                Assert.Null(saved.Color);
                Assert.Equal("Mine", saved.Alias);   // still has a name
            });
    }

    [Fact]
    public void Archiving_from_the_dialog_saves_the_rest_of_the_dialog_with_it()
    {
        // The Archive button used to fire a separate command and close
        // claiming success regardless, throwing away anything else typed.
        ShellHarness.Run(
            (steam, _) => steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111")),
            c =>
            {
                Assert.True(c.Shell.EditAccount(
                    c.Shell.Accounts[0], alias: "Renamed", group: "Filed",
                    notes: null, color: null, archived: true));

                var saved = c.Store.List().Single();
                Assert.True(saved.Archived);
                Assert.Equal("Renamed", saved.Alias);
                Assert.Equal("Filed", saved.Group);
            });
    }

    [Fact]
    public void A_refused_edit_says_so_and_writes_nothing()
    {
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.AddAccount(MockSteamAdapter.Account(2222, "acct-2222"));
                store.Save(ShellHarness.Record(1111, "acct-1111", "Taken"));
                store.Save(ShellHarness.Record(2222, "acct-2222", "Mine"));
            },
            c =>
            {
                var ok = c.Shell.EditAccount(
                    c.Shell.Accounts[1], alias: "Taken", group: null, notes: null, color: null);

                Assert.False(ok);
                Assert.False(string.IsNullOrWhiteSpace(c.Shell.StorageMessage));

                // The view must still agree with the database.
                Assert.Equal("Mine", c.Shell.Accounts[1].Record!.Alias);
                Assert.Equal("Mine", c.Store.List().Single(r => r.AccountName == "acct-2222").Alias);
            });
    }

    [Fact]
    public void A_record_is_never_handed_to_two_rows()
    {
        // FindRecordFor had its own copy of the merge's matcher, without the
        // empty-name guard or the already-claimed exclusion. A record naming
        // one account by AccountID and another by account name could be
        // claimed by both rows, and then an edit from either silently
        // overwrote the other.
        ShellHarness.Run(
            (steam, store) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.AddAccount(MockSteamAdapter.Account(2222, "acct-2222"));

                // Names acct-1111 by id and acct-2222 by name.
                store.Save(ShellHarness.Record(1111, "acct-2222", "Crossed"));
            },
            c =>
            {
                var holders = c.Shell.Accounts.Where(a => a.Record is not null).ToList();
                Assert.Single(holders);

                // Starring the row that does NOT hold it must create a second
                // record, not reuse the first.
                var other = c.Shell.Accounts.Single(a => a.Record is null);
                c.Shell.ToggleFavoriteCommand.Execute(other);

                Assert.Equal(2, c.Store.List().Count);
                Assert.NotEqual(holders[0].Record!.Id, other.Record!.Id);
            });
    }
}
