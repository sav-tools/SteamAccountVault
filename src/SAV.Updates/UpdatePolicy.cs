using System.Text.Json;
using System.Text.Json.Serialization;

namespace SAV.Updates;

public enum InstallKind
{
    /// <summary>Installed by SAV's per-user installer: the installer path applies.</summary>
    Installed,
    /// <summary>Anything else -- an extracted portable copy, a build folder.
    /// Never upgraded by running the installer: that would silently turn a
    /// portable copy into a per-user installation somewhere else.</summary>
    Portable,
}

public static class InstallKindRule
{
    public const string OwnerMarker = ".sav-install";

    /// <summary>
    /// Installed only when BOTH hold: the running folder carries the
    /// installer's ownership marker, and the installer's registered
    /// <c>InstallLocation</c> is that same folder. A copied install folder,
    /// or a portable copy beside a real install, is portable.
    /// </summary>
    public static InstallKind Detect(string appDirectory, string? registeredInstallLocation, Func<string, bool> fileExists)
    {
        if (string.IsNullOrWhiteSpace(registeredInstallLocation)) return InstallKind.Portable;
        string app, registered;
        try
        {
            app = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appDirectory));
            registered = Path.TrimEndingDirectorySeparator(Path.GetFullPath(registeredInstallLocation));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return InstallKind.Portable;
        }

        if (!string.Equals(app, registered, StringComparison.OrdinalIgnoreCase)) return InstallKind.Portable;
        return fileExists(Path.Combine(app, OwnerMarker)) ? InstallKind.Installed : InstallKind.Portable;
    }
}

public enum HandoffBlock
{
    None,
    SwitchInProgress,
    StorageBusy,
    Portable,
}

public static class HandoffGate
{
    /// <summary>
    /// May SAV hand off to the installer right now? Checked inside the install
    /// command itself, not only by a button's IsEnabled, so every path that
    /// can start an install meets it.
    /// </summary>
    public static HandoffBlock Check(InstallKind kind, bool switchRunning, bool storageBusy)
    {
        if (switchRunning) return HandoffBlock.SwitchInProgress;
        if (storageBusy) return HandoffBlock.StorageBusy;
        if (kind != InstallKind.Installed) return HandoffBlock.Portable;
        return HandoffBlock.None;
    }
}

/// <summary>How reading the updater's memory went. The default claims nothing.</summary>
public enum UpdateStateRead
{
    /// <summary>It is there and cannot be read now (in use, no access, or the
    /// folder is not SAV's own). What it holds may matter, so it is neither
    /// guessed at nor overwritten.</summary>
    Unavailable = 0,
    /// <summary>Read.</summary>
    Read,
    /// <summary>No file: the updater has never recorded anything here.</summary>
    FirstRun,
    /// <summary>The file is there and makes no sense. Waiting will not mend it.</summary>
    Damaged,
}

/// <summary>
/// What the updater remembers between runs: when it last checked, and the
/// highest release version it has ever accepted a signed manifest for.
/// Kept in the staging folder, apart from the user's preferences.
///
/// <para><see cref="HistoryLost"/>: that record was damaged and had to be
/// started again, so an older signed release could be offered as the newest
/// until the next one is accepted. Kept and shown rather than hidden.</para>
///
/// <para>All three are required when read. SAV always writes them, null
/// included, so a record without one is not "no release seen yet" but a record
/// something happened to.</para>
/// </summary>
public sealed record UpdateState(
    [property: JsonRequired] DateTimeOffset? LastCheckUtc,
    [property: JsonRequired] string? HighestSeenVersion,
    [property: JsonRequired] bool HistoryLost = false)
{
    public const string FileName = "update-state.json";
    private const int MaxBytes = 4096;

    public ReleaseVersion? HighestSeen =>
        ReleaseVersion.TryParse(HighestSeenVersion, out var v) ? v : null;

    /// <summary>For showing; a decision uses the overload that says how the read went.</summary>
    public static UpdateState Load(string stagingDirectory) => Load(stagingDirectory, out _);

    /// <summary>
    /// "Could not read it" and "there is nothing to read" used to be the same
    /// answer, an empty state. A file that was merely in use then looked like a
    /// first run, and the highest version ever accepted was forgotten and
    /// written over.
    /// </summary>
    public static UpdateState Load(string stagingDirectory, out UpdateStateRead read)
    {
        var nothing = new UpdateState(null, null);
        read = UpdateStateRead.Unavailable;
        if (StagingFolder.IsRedirected(stagingDirectory)) return nothing;
        try
        {
            var path = Path.Combine(stagingDirectory, FileName);
            if (StagingFolder.AttributesOf(path) is not { } attributes)
            {
                read = UpdateStateRead.FirstRun;
                return nothing;
            }

            if (!attributes.HasFlag(FileAttributes.ReparsePoint) && new FileInfo(path).Length <= MaxBytes
                && JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(path)) is { } state
                && (state.HighestSeenVersion is null || state.HighestSeen is not null))
            {
                read = UpdateStateRead.Read;
                return state;
            }

            read = UpdateStateRead.Damaged;
            return nothing;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            read = UpdateStateRead.Damaged;
            return nothing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return nothing;
        }
    }

    /// <summary>Returns false if not stored. The folder must exist (<see cref="UpdateStaging.Prepare"/>).</summary>
    public bool Save(string stagingDirectory) => StagingFolder.WriteJson(stagingDirectory, FileName, this);
}

public static class UpdateSchedule
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>
    /// Is a background check due? Only when the user turned daily checks on,
    /// and a day has passed. A last-check time in the future (a clock moved
    /// back) counts as due rather than postponing checks indefinitely.
    /// </summary>
    public static bool IsDue(bool enabled, DateTimeOffset? lastCheckUtc, DateTimeOffset now)
    {
        if (!enabled) return false;
        if (lastCheckUtc is not { } last) return true;
        if (last > now) return true;
        return now - last >= Interval;
    }
}
