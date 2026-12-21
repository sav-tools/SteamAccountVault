using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

public class UpdatePolicyTests
{
    private const string Dir = @"C:\Users\someone\AppData\Local\Programs\SteamAccountVault";

    [Fact]
    public void Installed_needs_both_the_marker_and_a_matching_registered_folder()
    {
        Assert.Equal(InstallKind.Installed, InstallKindRule.Detect(Dir, Dir + "\\", _ => true));
        Assert.Equal(InstallKind.Portable, InstallKindRule.Detect(Dir, Dir, _ => false));                 // no marker
        Assert.Equal(InstallKind.Portable, InstallKindRule.Detect(Dir, @"D:\Other\SAV", _ => true));      // another install
        Assert.Equal(InstallKind.Portable, InstallKindRule.Detect(Dir, null, _ => true));                 // nothing registered
        Assert.Equal(InstallKind.Portable, InstallKindRule.Detect(Dir, "\0bad", _ => true));
    }

    [Theory]
    [InlineData(true, false, InstallKind.Installed, HandoffBlock.SwitchInProgress)]
    [InlineData(false, true, InstallKind.Installed, HandoffBlock.StorageBusy)]
    [InlineData(false, false, InstallKind.Portable, HandoffBlock.Portable)]
    [InlineData(false, false, InstallKind.Installed, HandoffBlock.None)]
    public void The_handoff_waits_for_switches_and_storage_and_never_runs_for_a_portable_copy(
        bool switching, bool storage, InstallKind kind, HandoffBlock expected) =>
        Assert.Equal(expected, HandoffGate.Check(kind, switching, storage));

    [Fact]
    public void Daily_checks_are_off_unless_enabled_and_then_run_once_a_day()
    {
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        Assert.False(UpdateSchedule.IsDue(false, null, now));
        Assert.True(UpdateSchedule.IsDue(true, null, now));
        Assert.False(UpdateSchedule.IsDue(true, now.AddHours(-23), now));
        Assert.True(UpdateSchedule.IsDue(true, now.AddHours(-24), now));
        Assert.True(UpdateSchedule.IsDue(true, now.AddDays(3), now));   // clock moved back
    }

    [Theory]
    // The installer finished: only the target running is success.
    [InlineData("1.0.3", "installed:1.0.3", UpdateOutcome.Succeeded)]
    [InlineData("1.0.2", "installed:1.0.3", UpdateOutcome.Unknown)]
    [InlineData("1.0.3", "installed:1.0.4", UpdateOutcome.Unknown)]
    // Copying started and never finished (power cut, killed): never success,
    // even though the new main assembly may be what runs.
    [InlineData("1.0.3", "started:1.0.3", UpdateOutcome.Unknown)]
    [InlineData("1.0.2", "started:1.0.3", UpdateOutcome.Unknown)]
    // Rolled back.
    [InlineData("1.0.2", "restored", UpdateOutcome.NotApplied)]
    [InlineData("1.0.3", "restored", UpdateOutcome.Unknown)]
    [InlineData("1.0.2", "restore-failed", UpdateOutcome.Unknown)]
    // No record: the installer wrote nothing.
    [InlineData("1.0.2", null, UpdateOutcome.NotApplied)]
    [InlineData("1.0.3", null, UpdateOutcome.Unknown)]
    [InlineData("1.0.1", null, UpdateOutcome.Unknown)]
    [InlineData("1.0.3", "garbage", UpdateOutcome.Unknown)]
    public void An_update_is_judged_by_the_running_version_and_the_installers_own_record(
        string running, string? record, UpdateOutcome expected)
    {
        var note = new PendingUpdate("1.0.2", "1.0.3", "v1.0.3", "SAV_v1.0.3_Setup.exe", new string('a', 64), DateTimeOffset.UtcNow);
        Assert.Equal(expected, UpdateOutcomeRule.Evaluate(note, ReleaseVersion.Parse(running), record));
        Assert.Equal(UpdateOutcome.None, UpdateOutcomeRule.Evaluate(null, ReleaseVersion.Parse(running), record));
    }

    [Fact]
    public void The_pending_note_round_trips_and_a_damaged_one_reads_as_none()
    {
        using var root = new TempRoot();
        var note = new PendingUpdate("1.0.2", "1.0.3", "v1.0.3", "SAV_v1.0.3_Setup.exe", new string('b', 64), DateTimeOffset.UtcNow);
        Assert.True(note.Save(root.Path));
        Assert.Equal(note, PendingUpdate.Load(root.Path));
        File.WriteAllText(Path.Combine(root.Path, PendingUpdate.FileName), "{not json");
        Assert.Null(PendingUpdate.Load(root.Path));
        PendingUpdate.Clear(root.Path);
        Assert.False(File.Exists(Path.Combine(root.Path, PendingUpdate.FileName)));
    }

    [Theory]
    [InlineData("owner", "repo", true)]
    [InlineData("owner", null, false)]
    [InlineData("own/er", "repo", false)]
    [InlineData("owner", "../repo", false)]
    [InlineData(".owner", "repo", false)]
    public void Only_plain_owner_and_repository_names_configure_a_source(string? owner, string? repo, bool ok) =>
        Assert.Equal(ok, new UpdateTrust { Owner = owner, Repository = repo }.HasRepository);
}
