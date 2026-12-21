using SAV.Infrastructure;
using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

public class UpdateStartupTests
{
    private static readonly ReleaseVersion Running = ReleaseVersion.Parse("1.0.3");

    private static UpdateStaging Staged(TempRoot root, string target)
    {
        var staging = new UpdateStaging(root.Path);
        staging.Prepare();
        File.WriteAllBytes(Path.Combine(staging.Directory, $"SAV_v{target}_Setup.exe"), [1]);
        Assert.True(new PendingUpdate("1.0.2", target, "v" + target, $"SAV_v{target}_Setup.exe", new string('c', 64),
            DateTimeOffset.UtcNow).Save(staging.Directory));
        return staging;
    }

    [Fact]
    public void A_start_with_nothing_pending_reports_nothing_and_touches_nothing()
    {
        using var root = new TempRoot();
        Assert.Equal(UpdateOutcome.None, UpdateStartup.Resolve(root.Path, Running, null).Outcome);
        Assert.False(Directory.Exists(Path.Combine(root.Path, "updates")));
    }

    [Fact]
    public void Running_the_target_version_is_success_and_the_note_and_package_are_removed()
    {
        using var root = new TempRoot();
        var staging = Staged(root, "1.0.3");
        var r = UpdateStartup.Resolve(root.Path, Running, "installed:1.0.3");
        Assert.Equal(new StartupOutcome(UpdateOutcome.Succeeded, "1.0.2", "1.0.3"), r);
        Assert.Empty(Directory.GetFiles(staging.Directory, "SAV_v*"));
        Assert.Null(PendingUpdate.Load(staging.Directory));
        Assert.Equal(UpdateOutcome.None, UpdateStartup.Resolve(root.Path, Running, null).Outcome);   // said once
    }

    [Fact]
    public void Still_running_the_old_version_means_the_update_was_not_applied()
    {
        using var root = new TempRoot();
        Staged(root, "1.0.4");   // note says from 1.0.2 to 1.0.4
        Assert.Equal(UpdateOutcome.NotApplied, UpdateStartup.Resolve(root.Path, ReleaseVersion.Parse("1.0.2"), "restored").Outcome);
    }

    [Fact]
    public void Running_neither_version_is_unknown_never_success()
    {
        using var root = new TempRoot();
        Staged(root, "1.0.4");
        Assert.Equal(UpdateOutcome.Unknown, UpdateStartup.Resolve(root.Path, Running, "installed:1.0.4").Outcome);
    }

    [Fact]
    public void A_damaged_note_is_still_evidence_of_an_attempt()
    {
        using var root = new TempRoot();
        var staging = new UpdateStaging(root.Path);
        staging.Prepare();
        File.WriteAllText(Path.Combine(staging.Directory, PendingUpdate.FileName), "{garbage");
        Assert.Equal(UpdateOutcome.Unknown, UpdateStartup.Resolve(root.Path, Running, null).Outcome);
        Assert.False(File.Exists(Path.Combine(staging.Directory, PendingUpdate.FileName)));
    }

    [Fact]
    public void A_power_cut_mid_copy_is_unknown_even_when_the_new_version_runs()
    {
        // The new main assembly landed, the rest may not have: the installer
        // recorded that copying started and never that it finished.
        using var root = new TempRoot();
        Staged(root, "1.0.3");
        Assert.Equal(UpdateOutcome.Unknown, UpdateStartup.Resolve(root.Path, Running, "started:1.0.3").Outcome);
    }

    [Fact]
    public void A_package_left_from_an_earlier_session_is_removed_at_the_next_start()
    {
        using var root = new TempRoot();
        var staging = new UpdateStaging(root.Path);
        staging.Prepare();
        File.WriteAllBytes(Path.Combine(staging.Directory, "SAV_v1.0.4_Setup.exe"), [1]);
        File.WriteAllBytes(Path.Combine(staging.Directory, "SAV_v1.0.4_Setup.exe.partial"), [1]);
        var oldZip = Path.Combine(staging.Directory, "SAV_v1.0.4_Portable_win-x64.zip");
        var newZip = Path.Combine(staging.Directory, "SAV_v1.0.5_Portable_win-x64.zip");
        File.WriteAllBytes(oldZip, [1]);
        File.SetLastWriteTimeUtc(oldZip, DateTime.UtcNow.AddDays(-15));
        File.WriteAllBytes(newZip, [1]);
        File.WriteAllBytes(Path.Combine(staging.Directory, "update-state.json"), [1]);
        Assert.Equal(UpdateOutcome.None, UpdateStartup.Resolve(root.Path, Running, null).Outcome);
        // The installer, the partial and the old zip go; a zip the user may
        // still be extracting by hand stays, and so does the freshness floor.
        Assert.Equal([newZip], Directory.GetFiles(staging.Directory, "SAV_v*"));
        Assert.True(File.Exists(Path.Combine(staging.Directory, "update-state.json")));
    }

    [Fact]
    public void A_settings_file_written_by_102_loads_with_daily_checks_off()
    {
        using var root = new TempRoot();
        var db = Path.Combine(root.Path, "accounts.db");
        File.WriteAllText(UserPreferences.PathFor(db), """{"Language":"ar","Theme":"light","UseWindowsHello":false,"ViewMode":1}""");
        var p = UserPreferences.Load(db);
        Assert.False(p.CheckForUpdatesDaily);
        Assert.Equal("ar", p.Language);
        Assert.Equal(1, p.ViewMode);

        p.CheckForUpdatesDaily = true;
        Assert.True(p.Save(db));
        Assert.True(UserPreferences.Load(db).CheckForUpdatesDaily);
    }
}
