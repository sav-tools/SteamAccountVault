using SAV.Infrastructure;
using Xunit;

namespace SAV.UnitTests;

public sealed class UserPreferencesTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "sav-prefs-" + Guid.NewGuid().ToString("N"));

    private string Db => Path.Combine(_dir, "accounts.db");

    public UserPreferencesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public void Every_remembered_choice_is_stored_and_read_back()
    {
        // The whole point. Until this existed SAV remembered nothing, so an
        // Arabic-speaking user re-selected Arabic every launch and the
        // Windows Hello lock turned itself off every launch.
        var saved = new UserPreferences
        {
            Language = "ar",
            Theme = "light",
            UseWindowsHello = true,
            ViewMode = 2,
        };

        Assert.True(saved.Save(Db), "the preferences must report that they were stored");

        var loaded = UserPreferences.Load(Db);

        Assert.True(loaded.Language == "ar", "language must survive");
        Assert.True(loaded.Theme == "light", "theme must survive");
        Assert.True(loaded.UseWindowsHello, "the Windows Hello lock must survive");
        Assert.True(loaded.ViewMode == 2, "the chosen view must survive");
    }

    [Fact]
    public void A_missing_file_is_not_an_error()
    {
        var loaded = UserPreferences.Load(Db);

        Assert.True(loaded.Language == "en", "a first run is English");
        Assert.True(loaded.Theme == "dark", "a first run is dark");
        Assert.False(loaded.UseWindowsHello, "a first run is unlocked");
    }

    [Fact]
    public void A_corrupt_file_does_not_stop_SAV_starting()
    {
        // Startup reads this before the window exists. A settings file SAV
        // cannot parse must cost the user their preferences and nothing else
        // -- never the launch.
        File.WriteAllText(UserPreferences.PathFor(Db), "{ this is not json");

        var loaded = UserPreferences.Load(Db);

        Assert.True(loaded.Language == "en", "a corrupt file falls back to the defaults");
    }

    [Fact]
    public void An_enormous_settings_file_is_not_read_into_memory()
    {
        // The cap is checked with a file that is BOTH oversized and otherwise
        // perfectly loadable. A cap test using garbage proves nothing: the
        // parse would fail anyway, so it passes with the cap removed. That
        // exact hollow test shipped here once before, in OwedProtection.
        var padding = new string(' ', 70 * 1024);
        File.WriteAllText(
            UserPreferences.PathFor(Db),
            $$"""{"Language":"ar",{{padding}}"Theme":"light"}""");

        var loaded = UserPreferences.Load(Db);

        Assert.True(loaded.Language == "en", "an oversized file is not read, so Arabic is not applied");
        Assert.True(loaded.Theme == "dark", "an oversized file is not read, so light is not applied");
    }

    [Fact]
    public void A_directory_where_the_file_goes_does_not_stop_SAV_starting()
    {
        // The shape that has bitten this project repeatedly: something that is
        // not a file sitting at a path the code expects to be one.
        Directory.CreateDirectory(UserPreferences.PathFor(Db));

        var loaded = UserPreferences.Load(Db);
        var stored = new UserPreferences { Language = "ar" }.Save(Db);

        Assert.True(loaded.Language == "en", "reading must fall back, not throw");
        Assert.False(stored, "writing must REPORT that it failed rather than claim success");
    }

    [Fact]
    public void A_value_the_interface_cannot_show_is_not_loaded()
    {
        // A hand-edited ViewMode of 7 would hide every view at once, which
        // reads to the user as SAV having lost their accounts.
        File.WriteAllText(
            UserPreferences.PathFor(Db),
            """{"Language":"xx","Theme":"neon","UseWindowsHello":false,"ViewMode":7}""");

        var loaded = UserPreferences.Load(Db);

        Assert.True(loaded.ViewMode == 0, "an impossible view falls back to cards");
        Assert.True(loaded.Language == "en", "an unknown language falls back to English");
        Assert.True(loaded.Theme == "dark", "an unknown theme falls back to dark");
    }

    [Fact]
    public void A_write_that_fails_leaves_the_previous_choices_intact()
    {
        // Written via a temporary file and moved into place. A direct write
        // would truncate the real file first, so a write that then failed
        // would discard choices the user had already made -- including the
        // lock -- and load as defaults next launch.
        //
        // The earlier version of this test only checked that a SUCCESSFUL
        // write left no .tmp behind, which a direct write also satisfies. It
        // passed against the very implementation it was written to forbid.
        Assert.True(new UserPreferences { Language = "ar", UseWindowsHello = true }.Save(Db));

        // Block the staging path, so the write fails after the point where a
        // direct implementation would already have truncated the real file.
        Directory.CreateDirectory(UserPreferences.PathFor(Db) + ".tmp");

        var second = new UserPreferences { Language = "en", Theme = "light" }.Save(Db);
        var loaded = UserPreferences.Load(Db);

        Assert.False(second, "a write that could not complete must report failure");
        Assert.True(loaded.Language == "ar", "the earlier language must survive a failed write");
        Assert.True(loaded.UseWindowsHello, "the earlier lock must survive a failed write");
    }

    [Fact]
    public void A_successful_write_leaves_no_staging_file_behind()
    {
        new UserPreferences { Language = "ar" }.Save(Db);

        Assert.False(
            File.Exists(UserPreferences.PathFor(Db) + ".tmp"),
            "no temporary file may be left beside the settings after a successful write");
    }

    [Fact]
    public void A_temporary_name_somebody_took_in_between_is_never_opened()
    {
        // Between removing a leftover and writing, the name can be taken again.
        // The write must then fail, not land in that file.
        var taken = Path.Combine(_dir, "taken.tmp");
        File.WriteAllText(taken, "somebody else's");

        Assert.Throws<IOException>(() => UserPreferences.CreateNew(taken).Dispose());

        Assert.True(File.ReadAllText(taken) == "somebody else's", "the existing file was changed");
    }

    [Fact]
    public void A_link_left_at_the_temporary_name_is_not_written_through()
    {
        var other = Path.Combine(_dir, "someone-elses.txt");
        File.WriteAllText(other, "not SAV's");
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
               {
                   ArgumentList = { "/c", "mklink", "/H", UserPreferences.PathFor(Db) + ".tmp", other },
                   UseShellExecute = false, RedirectStandardOutput = true,
               })!) p.WaitForExit();
        Assert.True(File.Exists(UserPreferences.PathFor(Db) + ".tmp"), "no hard link was made");

        Assert.True(new UserPreferences { Language = "ar" }.Save(Db));

        Assert.Equal("not SAV's", File.ReadAllText(other));
        Assert.Equal("ar", UserPreferences.Load(Db).Language);
    }

    [Fact]
    public void The_demo_and_the_real_app_do_not_share_one_settings_file()
    {
        // They live in the SAME folder, separated only by filename. While the
        // preferences file was named for the folder, a --mock screenshot run
        // rewrote the real app's language, theme and lock.
        var demo = Path.Combine(_dir, "demo.db");

        new UserPreferences { Language = "ar", UseWindowsHello = true }.Save(Db);
        new UserPreferences { Language = "en", UseWindowsHello = false }.Save(demo);

        var real = UserPreferences.Load(Db);

        Assert.True(real.Language == "ar", "the demo must not overwrite the real language");
        Assert.True(real.UseWindowsHello, "the demo must not switch off the real lock");
    }

    [Fact]
    public void The_settings_file_is_not_mistaken_for_a_backup()
    {
        // RecoveryEngine and KeptCopies enumerate this folder for
        // accounts.db.bak* and accounts.db.kept-*. A preferences file caught
        // by either glob would be counted as a backup generation.
        var name = Path.GetFileName(UserPreferences.PathFor(Db));

        Assert.False(
            name.StartsWith(Path.GetFileName(Db), StringComparison.OrdinalIgnoreCase),
            "the settings file must not sit inside the database's own name space");
    }

    [Fact]
    public void The_file_holds_no_account_data()
    {
        // It sits in the clear beside the database and the backup rotation
        // does not protect it. It must stay four preferences wide.
        new UserPreferences { Language = "ar", ViewMode = 1 }.Save(Db);

        var text = File.ReadAllText(UserPreferences.PathFor(Db));

        Assert.True(
            text.Length < 400,
            "the settings file must stay small enough to be obviously preference-only");
        foreach (var forbidden in new[] { "SteamId", "AccountName", "Persona", "Token" })
        {
            Assert.False(
                text.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                $"the settings file must never carry {forbidden}");
        }
    }
}
