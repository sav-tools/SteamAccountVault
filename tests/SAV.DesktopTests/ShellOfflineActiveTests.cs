using SAV.Core;
using SAV.Localization;
using SAV.Steam;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// The account list during an OFFLINE session.
///
/// <para>Before this, a verified offline switch left NO card showing as
/// active: every active test read <c>ActiveUser</c>, which stays 0 for the
/// whole of such a session. The switch dialog said "Switched" and the list
/// behind it showed nothing active, which is the kind of disagreement between
/// two surfaces this project keeps paying for.</para>
/// </summary>
public class ShellOfflineActiveTests
{
    /// <summary>In the recent past, so C1's future-stamp bound does not reject it.</summary>
    private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow.AddMinutes(-10);

    private static SteamAccountInfo Offline(uint id, string name, DateTimeOffset? lastSeen) =>
        ShellHarness.Session(id, name, $"P{id}") with
        {
            WantsOfflineMode = true,
            LastSeen = lastSeen,
        };

    [Fact]
    public void An_offline_session_marks_its_card_active_offline()
    {
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                steam.AddAccount(Offline(4444, "a", Started.AddSeconds(3)));
                steam.AddAccount(ShellHarness.Session(5555, "b", "P5555") with
                {
                    LastSeen = Started.AddHours(-2),
                });
                // Nobody signed in: an offline account never populates it.
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            ctx =>
            {
                ctx.Shell.RefreshActiveOnly();

                var row = ctx.Shell.Accounts.Single(a => a.Steam?.Identity.AccountId == 4444);
                Assert.False(row.IsActive);          // ActiveUser cannot say so
                Assert.True(row.IsActiveOffline);    // Steam's login record can
                Assert.Equal(AccountDisplayStatus.ActiveOffline, row.Status);
                Assert.Equal(Strings.Get("Status.ActiveOffline"), row.StatusText);

                // The defect: nothing was active, so the shell had no active
                // account at all after an offline switch.
                Assert.Same(row, ctx.Shell.ActiveAccount);

                // And it must not offer a switch to the session you are in.
                Assert.False(row.CanSwitch);
            });
    }

    [Fact]
    public void A_stale_login_record_does_not_mark_anything_active()
    {
        // The anchor, through the whole stack: a timestamp from before the
        // running client proves nothing about this session.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                steam.AddAccount(Offline(4444, "a", Started.AddDays(-2)));
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            ctx =>
            {
                ctx.Shell.RefreshActiveOnly();

                var row = ctx.Shell.Accounts.Single();
                Assert.False(row.IsActive);
                Assert.False(row.IsActiveOffline);
                Assert.Null(ctx.Shell.ActiveAccount);
                Assert.True(row.CanSwitch);
            });
    }

    [Fact]
    public void A_signed_in_online_account_is_reported_as_online_not_offline()
    {
        // Both signals name the same account here. Online must win: one is a
        // fact from ActiveUser, the other an inference from a timestamp.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                steam.AddAccount(ShellHarness.Session(4444, "a", "P4444") with
                {
                    LastSeen = Started.AddSeconds(3),
                });
                steam.StateScript.Add(MockSteamAdapter.SignedIn(4444, 4242));
            },
            ctx =>
            {
                ctx.Shell.RefreshActiveOnly();

                var row = ctx.Shell.Accounts.Single();
                Assert.True(row.IsActive);
                Assert.False(row.IsActiveOffline);
                Assert.Equal(AccountDisplayStatus.Active, row.Status);
                Assert.Contains("Online", row.StatusText, StringComparison.OrdinalIgnoreCase);
            });
    }

    [Fact]
    public void An_account_steam_was_pointed_at_but_cannot_confirm_reads_unverified()
    {
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                steam.Selected = SteamIdentity.FromAccountId(4444);
                // Nothing confirms it: no ActiveUser, no fresh login record.
                steam.AddAccount(Offline(4444, "a", Started.AddDays(-2)));
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            ctx =>
            {
                ctx.Shell.RefreshActiveOnly();

                var row = ctx.Shell.Accounts.Single();
                Assert.True(row.IsSelectedButUnconfirmed);
                Assert.Equal(AccountDisplayStatus.Unverified, row.Status);
                Assert.Equal(Strings.Get("Status.Unverified"), row.StatusText);
                // Explicitly NOT the authentication state.
                Assert.NotEqual(AccountDisplayStatus.AuthenticationRequired, row.Status);
            });
    }

    [Fact]
    public void An_offline_session_survives_a_restart_of_sav()
    {
        // Persistence: nothing about this is remembered by SAV. It is read
        // back out of Steam every time, so a fresh view model over the same
        // live state must reach the same answer.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                steam.AddAccount(Offline(4444, "a", Started.AddSeconds(3)));
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            ctx =>
            {
                // The constructor's own first Refresh, with no poll at all.
                var row = ctx.Shell.Accounts.Single();
                Assert.True(row.IsActiveOffline);
                Assert.Same(row, ctx.Shell.ActiveAccount);
            });
    }

    [Fact]
    public void Every_status_a_card_can_show_can_also_be_filtered_for()
    {
        // Enumerated rather than listed, because listing is what went wrong:
        // adding a status and forgetting the filter leaves those accounts
        // reachable through NO filter, while a metric tile beside the filter
        // goes on counting them. That exact shape has already shipped once
        // here, for archived active accounts.
        //
        // Unknown is "no Steam session and no record", which no card shows,
        // and Switching lasts a few seconds during a switch. Neither is a
        // filter a user would pick.
        var transient = new[]
        {
            AccountDisplayStatus.Unknown,
            AccountDisplayStatus.Switching,
        };

        ShellHarness.Run(
            (steam, _) => steam.AddAccount(ShellHarness.Session(4444, "a", "P")),
            ctx =>
            {
                var offered = ctx.Shell.StatusChoices
                    .Where(c => c.Status is not null)
                    .Select(c => c.Status!.Value)
                    .ToHashSet();

                var missing = Enum.GetValues<AccountDisplayStatus>()
                    .Except(transient)
                    .Except(offered)
                    .ToArray();

                Assert.True(
                    missing.Length == 0,
                    "these statuses can be shown on a card but cannot be filtered for: "
                    + string.Join(", ", missing));
            });
    }

    [Fact]
    public void The_poll_alone_notices_an_offline_session_that_began_after_startup()
    {
        // Isolates the POLL. The test above is satisfied by the constructor's
        // own Refresh, so it stayed green with the poll's fallback reverted --
        // it was pinning the wrong site. Here nothing is active at startup and
        // the offline session appears afterwards, which is what really happens
        // during a switch: SAV is already open when Steam comes back up.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                steam.AddAccount(Offline(4444, "a", Started.AddDays(-2)));
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            ctx =>
            {
                Assert.Null(ctx.Shell.ActiveAccount);

                // Steam finishes its offline login and writes its record.
                ctx.Steam.ReplaceAccounts(Offline(4444, "a", Started.AddSeconds(3)));
                ctx.Shell.RefreshActiveOnly();

                var row = ctx.Shell.Accounts.Single();
                Assert.True(row.IsActiveOffline);
                Assert.Same(row, ctx.Shell.ActiveAccount);
            });
    }

    [Fact]
    public void The_banner_and_the_card_say_the_same_thing_about_one_session()
    {
        // The banner used a fixed "Active Account" label, so during an offline
        // session it read plain "Active Account" in green while the card below
        // it read "Active - Offline". One session, two descriptions. Both now
        // come from the same property, and this asserts the value that
        // property hands the banner.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                steam.AddAccount(Offline(4444, "a", Started.AddSeconds(3)));
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            ctx =>
            {
                ctx.Shell.RefreshActiveOnly();

                // ActiveAccount is a REFERENCE INTO Accounts, so comparing
                // banner.StatusText with card.StatusText compared a property
                // with itself and could never fail. What can fail is the
                // value the banner is handed, and whether it is still the old
                // hardcoded label.
                var banner = ctx.Shell.ActiveAccount;
                Assert.NotNull(banner);
                Assert.Equal(Strings.Get("Status.ActiveOffline"), banner!.StatusText);

                // The actual defect: the banner read the fixed "Active
                // Account" string, which says nothing about being offline.
                Assert.NotEqual(Strings.Get("Accounts.Active"), banner.StatusText);
                Assert.Contains("Offline", banner.StatusText, StringComparison.OrdinalIgnoreCase);

                // The XAML half -- that the banner reads these properties at
                // all rather than a literal -- cannot be seen from here. It
                // is pinned by the MarkupBindingTests rows for
                // ActiveAccount.StatusText and ActiveAccount.StatusColor,
                // and this comment is here so the next person does not
                // believe this test covers it.
            });
    }

    [Fact]
    public void Becoming_active_offline_notifies_the_properties_that_depend_on_it()
    {
        // M7. No test anywhere subscribed to PropertyChanged, so
        // OnIsActiveOfflineChanged and OnIsSelectedButUnconfirmedChanged
        // could be deleted with all tests green. The poll sets these flags IN
        // PLACE on existing items rather than rebuilding them, so without the
        // notification the card that just became active offline goes on
        // offering a switch to itself -- the same trap this repository has
        // already paid for with a converter binding.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                steam.AddAccount(Offline(4444, "a", Started.AddDays(-2)));
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            ctx =>
            {
                var row = ctx.Shell.Accounts.Single();
                var raised = new List<string>();
                row.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");

                ctx.Steam.ReplaceAccounts(Offline(4444, "a", Started.AddSeconds(3)));
                ctx.Shell.RefreshActiveOnly();

                Assert.True(row.IsActiveOffline);
                Assert.Contains(nameof(row.Status), raised);
                Assert.Contains(nameof(row.StatusText), raised);
                Assert.Contains(nameof(row.StatusColor), raised);
                Assert.Contains(nameof(row.CanSwitch), raised);
                Assert.Contains(nameof(row.IsAnyActive), raised);
            });
    }

    [Fact]
    public void Nobody_is_painted_active_offline_while_an_account_is_signed_in_online()
    {
        // M4. The poll shared the predicate but not the verifier's gates. It
        // checked only !isActive, which excludes THIS row rather than the
        // whole machine, so while one account was signed in online a
        // different row could be painted Active - Offline.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                // 4444 is signed in ONLINE. 5555 has a fresh record too.
                steam.AddAccount(ShellHarness.Session(4444, "a", "P4444") with
                {
                    LastSeen = Started.AddSeconds(3),
                });
                steam.AddAccount(Offline(5555, "b", Started.AddSeconds(9)));
                steam.StateScript.Add(MockSteamAdapter.SignedIn(4444, 4242));
            },
            ctx =>
            {
                ctx.Shell.RefreshActiveOnly();

                var online = ctx.Shell.Accounts.Single(a => a.Steam?.Identity.AccountId == 4444);
                var other = ctx.Shell.Accounts.Single(a => a.Steam?.Identity.AccountId == 5555);

                Assert.True(online.IsActive);
                Assert.False(other.IsActiveOffline);
                Assert.Same(online, ctx.Shell.ActiveAccount);
            });
    }

    [Fact]
    public void An_online_account_signed_out_to_the_picker_is_not_called_active_offline()
    {
        // M4's other half. Sign in online, then sign out to Steam's account
        // picker while the same client keeps running: ActiveUser goes to 0
        // but the stamp still passes the floor. Without the WantsOfflineMode
        // gate the card read Active - Offline, with nobody signed in, and the
        // poll re-asserted it every five seconds for the life of the process.
        ShellHarness.Run(
            (steam, _) =>
            {
                steam.SteamStartedAt = Started;
                steam.AddAccount(ShellHarness.Session(4444, "a", "P4444") with
                {
                    LastSeen = Started.AddSeconds(3),
                });
                steam.StateScript.Add(MockSteamAdapter.NotSignedIn(4242));
            },
            ctx =>
            {
                ctx.Shell.RefreshActiveOnly();

                var row = ctx.Shell.Accounts.Single();
                Assert.False(row.IsActive);
                Assert.False(row.IsActiveOffline);
                Assert.Null(ctx.Shell.ActiveAccount);
            });
    }
}
