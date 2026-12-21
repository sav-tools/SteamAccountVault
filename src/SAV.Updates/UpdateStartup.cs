namespace SAV.Updates;

/// <summary>What the previous run's update attempt turned out to be.</summary>
public sealed record StartupOutcome(UpdateOutcome Outcome, string? FromVersion, string? TargetVersion);

/// <summary>
/// Run once at startup. Reads the note SAV wrote before handing over to the
/// installer, judges it by the version that is ACTUALLY running now and by the
/// installer's own record, then removes the note and the downloaded packages
/// so the verdict is given once. The caller removes the installer record.
///
/// <para>Here rather than in App.xaml.cs, which has no automated coverage.</para>
/// </summary>
public static class UpdateStartup
{
    public static StartupOutcome Resolve(string dataRoot, ReleaseVersion running, string? installerRecord)
    {
        var staging = new UpdateStaging(dataRoot);

        // Not SAV's folder: read nothing from it, believe nothing in it, and
        // delete nothing. If the installer left a record, an update WAS
        // attempted and this start cannot say how it ended.
        if (StagingFolder.IsRedirected(staging.Directory))
            return new StartupOutcome(
                string.IsNullOrEmpty(installerRecord) ? UpdateOutcome.None : UpdateOutcome.Unknown, null, null);

        if (!Directory.Exists(staging.Directory)) return new StartupOutcome(UpdateOutcome.None, null, null);

        var note = PendingUpdate.Load(staging.Directory);
        var outcome = UpdateOutcomeRule.Evaluate(note, running, installerRecord);
        if (note is null)
        {
            // A note that exists but cannot be read is still evidence that an
            // update was attempted; say Unknown rather than nothing.
            var file = Path.Combine(staging.Directory, PendingUpdate.FileName);
            if (StagingFolder.MayExist(file)) outcome = UpdateOutcome.Unknown;
        }

        PendingUpdate.Clear(staging.Directory);
        // Always, not only after an outcome: an installer downloaded and never
        // run ("Later") has no use in a new session, which downloads afresh,
        // and after a successful update the installer that was still running
        // at the first start is removed at the next.
        staging.CleanAtStartup(DateTime.UtcNow, TimeSpan.FromDays(14));
        return new StartupOutcome(outcome, note?.FromVersion, note?.TargetVersion);
    }
}
