using SAV.Core;
using SAV.Infrastructure;
using SAV.Steam;

namespace SAV.Desktop;

/// <summary>
/// Synthetic accounts for running the interface with <c>--mock</c>: for design
/// review, screenshots and UI tests without touching the real Steam client or
/// showing anybody's real account.
///
/// Every name here is invented. No real account, persona or identifier appears.
/// </summary>
internal static class DemoData
{
    /// <param name="longNames">
    /// <c>--mock --long-names</c>: six of the accounts get the long names the
    /// 1.0.2 card layout was designed against, and one gets an Arabic name, so
    /// that wrapping, trimming and mixed-direction text can be reviewed in both
    /// languages. Still invented names. Three records also get long groups.
    /// </param>
    public static MockSteamAdapter BuildMockAdapter(bool longNames = false)
    {
        var mock = new MockSteamAdapter
        {
            Installed = true,
            ExecutablePresent = true,
            ClientBuild = "1794536281",
            SteamRunning = true,
            HelperCount = 7,
            SimulateRealisticSwitch = true,
        };
        mock.LivePids.Add(4242);

        // Fictional accounts; the numbers are small synthetic AccountIDs.
        (uint id, string login, string persona, bool offline, bool remember)[] seed =
        [
            (10_001, "thewitcher_steam", "TheWitcher",   false, true),
            (10_002, "rdr2_account",     "RDR2",         false, true),
            (10_003, "assassin_demo",    "Assassin",     false, true),
            (10_004, "cyberpunk_2077",   "Cyberpunk",    false, true),
            (10_005, "skyrim_account",   "Skyrim",       false, false),
            (10_006, "cod_steam",        "CoD",          false, true),
            (10_007, "eldenring_acc",    "EldenRing",    false, true),
            (10_008, "bg3_steam",        "BG3",          true,  true),
            (10_009, "starfield_acc",    "Starfield",    false, true),
            (10_010, "halflife_acc",     "HalfLife",     true,  true),
            (10_011, "portal_acc",       "Portal",       false, true),
            (10_012, "stardew_acc",      "Stardew",      false, true),
        ];

        if (longNames)
        {
            var rename = new Dictionary<uint, (string Login, string Persona)>
            {
                [10_003] = ("crusader_kings_iii_main", "Crusader Kings III"),
                [10_004] = ("mount_and_blade_bannerlord", "Mount and Blade II: Bannerlord"),
                [10_006] = ("flight_simulator_2024_pilot", "Microsoft Flight Simulator 2024"),
                [10_007] = ("final_fantasy_xvi", "Final Fantasy XVI"),
                [10_009] = ("kingdom_come_deliverance_2", "Kingdom Come: Deliverance II"),
                [10_011] = ("family_shared_acc", "\u062D\u0633\u0627\u0628 \u0627\u0644\u0639\u0627\u0626\u0644\u0629 \u0627\u0644\u0645\u0634\u062A\u0631\u0643"),
            };
            for (var k = 0; k < seed.Length; k++)
                if (rename.TryGetValue(seed[k].id, out var r))
                    seed[k] = (seed[k].id, r.Login, r.Persona, seed[k].offline, seed[k].remember);
        }

        var now = DateTimeOffset.Now;
        var i = 0;
        foreach (var (id, login, persona, offline, remember) in seed)
        {
            mock.AddAccount(new SteamAccountInfo
            {
                Identity = SteamIdentity.FromAccountId(id),
                AccountName = login,
                PersonaName = persona,
                AutoLogin = id == 10_001,
                RememberPassword = remember,
                WantsOfflineMode = offline,
                LastSeen = now.AddHours(-2 * i++),
            });
        }

        mock.Selected = SteamIdentity.FromAccountId(10_001);
        mock.StateScript.Add(MockSteamAdapter.SignedIn(10_001, 4242));
        return mock;
    }

    /// <summary>
    /// Gives the demo database the account details a real user would have
    /// built up: their own names for accounts, groups, notes, a colour, a
    /// favourite, an archived account, and -- the point of the last two --
    /// records whose accounts the mock Steam does <b>not</b> list.
    ///
    /// <para>Those last two are the only way to see a
    /// <c>PreviouslyRemembered</c> card without waiting for real Steam to
    /// drop a session, so without them that state could only be reviewed by
    /// reading the code. Every value here is invented.</para>
    ///
    /// <para>Existing rows are left alone, so a demo run never overwrites
    /// whatever the last one left behind.</para>
    /// </summary>
    public static void SeedStore(AccountStore store, bool longNames = false)
    {
        ArgumentNullException.ThrowIfNull(store);

        if (store.List().Count > 0) return;

        (uint? id, string? login, string alias, string? group, string? notes,
            string? color, bool favorite, bool archived)[] seed =
        [
            (10_001, "thewitcher_steam", "Main account", "Primary",
                "The one with the library on it.", "#2F8FF0", true, false),
            (10_002, "rdr2_account", "Second account", "Primary", null, null, true, false),
            (10_005, "skyrim_account", "Needs a password", "Spares",
                "Steam keeps asking for this one.", "#D8A23C", false, false),
            (10_008, "bg3_steam", "Offline only", "Spares",
                "Starts offline, so a switch to it cannot be verified.", null, false, false),
            (10_012, "stardew_acc", "Put away", "Spares", null, null, false, true),

            // Not in the mock's list, so these render as Previously
            // Remembered: SAV holds the record, Steam has no session.
            (10_090, "lapsed_account", "Steam forgot this one", "Primary",
                "Signed out a while ago. The notes and group are still here.",
                "#9A7BD0", false, false),
            (10_091, "old_family_acc", "Forgotten and archived", "Family",
                "Both forgotten and filed away.", null, false, true),

            // 1.0.1: no account name and no SteamID, the shape of a record
            // carried over from the 0.3-0.5 previews' catalog.json. Renders
            // as Unlinked, with Link... and Delete... instead of a Switch.
            (null, null, "Old preview label", "Legacy",
                "Carried over from an early preview; it never said which account.", null, false, false),
        ];

        foreach (var (id, login, alias, seedGroup, notes, color, favorite, archived) in seed)
        {
            var group = !longNames ? seedGroup : id switch
            {
                10_002 => "Strategy and simulation games",
                10_090 => "Accounts shared with the whole family, long name",
                null => "\u062D\u0633\u0627\u0628\u0627\u062A \u0627\u0644\u0639\u0627\u0626\u0644\u0629 \u0627\u0644\u0645\u0634\u062A\u0631\u0643\u0629 \u0627\u0644\u0642\u062F\u064A\u0645\u0629",
                _ => seedGroup,
            };
            store.Save(new AccountRecord
            {
                Id = Guid.NewGuid(),
                Alias = alias,
                Identity = id is { } accountId ? SteamIdentity.FromAccountId(accountId) : null,
                AccountName = login,
                Group = group,
                Notes = notes,
                Color = color,
                Favorite = favorite,
                Archived = archived,
            });
        }
    }
}
