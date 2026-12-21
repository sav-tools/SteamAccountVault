using SAV.Core;
using SAV.Steam;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// An account added in Steam's own sign-in window reaching the list without
/// the user pressing anything.
///
/// <para>Round 13 on the real machine, 2026-12-18: the eighth account was
/// signed in through the official client while SAV ran, and three minutes of
/// five-second polls later SAV still listed ten accounts and showed nobody as
/// active. The poll only re-coloured rows it already had; a new account
/// became a row only on a full refresh, which nothing automatic ran.</para>
/// </summary>
[Collection("language")]
public class ShellDiscoveryTests
{
    [Fact]
    public void An_account_signed_in_through_Steam_appears_on_the_next_poll_as_active()
    {
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.StateScript.Add(MockSteamAdapter.SignedIn(1111, 4242));
            },
            c =>
            {
                Assert.Equal(1, c.Shell.TotalAccounts);
                Assert.Equal("acct-1111", c.Shell.ActiveAccount?.AccountName);

                // The user adds an account in Steam and Steam signs it in.
                c.Steam.AddAccount(MockSteamAdapter.Account(2222, "acct-2222"));
                c.Steam.StateScript.Clear();
                c.Steam.StateScript.Add(MockSteamAdapter.SignedIn(2222, 4242));
                c.Shell.RefreshActiveOnly();

                Assert.Equal(2, c.Shell.TotalAccounts);
                Assert.Equal(2, c.Shell.RememberedCount);
                Assert.Contains(c.Shell.Accounts, a => a.AccountName == "acct-2222");
                // What the user actually lacked in round 13: an active account.
                Assert.Equal("acct-2222", c.Shell.ActiveAccount?.AccountName);
            });
    }

    [Fact]
    public void A_poll_with_nothing_new_does_not_rebuild_the_list()
    {
        // A rebuild replaces every row object, which throws away the scroll
        // position and any row a dialog is holding. It must happen only when
        // there is something to add.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.AddAccount(MockSteamAdapter.Account(2222, "acct-2222"));
                steam.StateScript.Add(MockSteamAdapter.SignedIn(1111, 4242));
            },
            c =>
            {
                var before = c.Shell.Accounts.ToList();

                c.Shell.RefreshActiveOnly();
                c.Shell.RefreshActiveOnly();

                Assert.Equal(before.Count, c.Shell.Accounts.Count);
                for (var i = 0; i < before.Count; i++) Assert.Same(before[i], c.Shell.Accounts[i]);
            });
    }

    [Fact]
    public void An_unreadable_list_does_not_rebuild_it()
    {
        // An unreadable list is not an empty one, and not a changed one.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                steam.StateScript.Add(MockSteamAdapter.SignedIn(1111, 4242));
            },
            c =>
            {
                var before = c.Shell.Accounts.Single();

                c.Steam.AddAccount(MockSteamAdapter.Account(2222, "acct-2222"));
                c.Steam.AccountListError = "could not read";
                c.Shell.RefreshActiveOnly();

                Assert.Same(before, c.Shell.Accounts.Single());
            });
    }

    [Fact]
    public void A_list_whose_first_read_failed_recovers_without_a_click()
    {
        ShellHarness.Run(
            (steam, _) =>
            {
                // The startup read fails and returns nothing.
                steam.StateScript.Add(MockSteamAdapter.SignedIn(1111, 4242));
                steam.AccountListError = "could not read";
            },
            c =>
            {
                Assert.Empty(c.Shell.Accounts);

                // The next read succeeds.
                c.Steam.AddAccount(MockSteamAdapter.Account(1111, "acct-1111"));
                c.Steam.AccountListError = null;
                c.Shell.RefreshActiveOnly();

                Assert.Contains(c.Shell.Accounts, a => a.AccountName == "acct-1111");
            });
    }
}
