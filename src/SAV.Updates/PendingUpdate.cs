using System.Text.Json;

namespace SAV.Updates;

/// <summary>
/// Written just before SAV hands off to the installer, and read by the next
/// SAV to start. It is how an update is judged by its RESULT -- the version
/// that actually runs afterwards -- rather than by the fact that an installer
/// was launched.
/// </summary>
public sealed record PendingUpdate(string FromVersion, string TargetVersion, string ReleaseId,
    string InstallerFileName, string InstallerSha256, DateTimeOffset StartedUtc)
{
    public const string FileName = "pending-update.json";
    private const int MaxBytes = 4096;

    public static PendingUpdate? Load(string stagingDirectory)
    {
        if (StagingFolder.IsRedirected(stagingDirectory)) return null;
        try
        {
            var path = Path.Combine(stagingDirectory, FileName);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            return JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Writes atomically (temporary file, then move). Returns false if not stored.</summary>
    public bool Save(string stagingDirectory) => StagingFolder.WriteJson(stagingDirectory, FileName, this);

    public static void Clear(string stagingDirectory)
    {
        if (StagingFolder.IsRedirected(stagingDirectory)) return;
        try { File.Delete(Path.Combine(stagingDirectory, FileName)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public enum UpdateOutcome
{
    /// <summary>No update was handed off.</summary>
    None,
    /// <summary>The version now running is the one the update installed.</summary>
    Succeeded,
    /// <summary>The previous version is still the one running: the installer
    /// did not finish, was refused, or was rolled back.</summary>
    NotApplied,
    /// <summary>Some other version is running; SAV cannot vouch for what happened.</summary>
    Unknown,
}

public static class UpdateOutcomeRule
{
    /// <summary>
    /// Judges an update from two independent pieces of evidence: the version
    /// that is RUNNING, and the installer's own record of how far it got
    /// (<c>HKCU\Software\&lt;app&gt;\UpdateResult</c>, written by
    /// <c>SAV_Setup.nsi</c>; null when absent).
    ///
    /// <para>The version alone is not enough. A power cut or a killed installer
    /// in the middle of copying can leave the NEW main assembly beside old
    /// libraries, and the running version would then read as success over a
    /// half-written folder. So Succeeded needs the installer's "installed"
    /// record for the target as well, and a record that says copying started
    /// and never finished is Unknown whatever runs.</para>
    ///
    /// <para><paramref name="installerRecord"/> has no default on purpose:
    /// every caller must say what the installer recorded.</para>
    /// </summary>
    public static UpdateOutcome Evaluate(PendingUpdate? pending, ReleaseVersion running, string? installerRecord)
    {
        if (pending is null) return UpdateOutcome.None;
        if (!ReleaseVersion.TryParse(pending.TargetVersion, out var target) ||
            !ReleaseVersion.TryParse(pending.FromVersion, out var from))
            return UpdateOutcome.Unknown;

        switch (installerRecord)
        {
            case null or "":
                // The installer wrote no program file: it refused, timed out,
                // or never started. Only "nothing changed" can be true.
                return running == from ? UpdateOutcome.NotApplied : UpdateOutcome.Unknown;
            case "restored":
                return running == from ? UpdateOutcome.NotApplied : UpdateOutcome.Unknown;
            default:
                if (installerRecord == "installed:" + pending.TargetVersion && running == target)
                    return UpdateOutcome.Succeeded;
                // "started:..." (copying never finished), "restore-failed",
                // a record for another version, or anything unrecognised.
                return UpdateOutcome.Unknown;
        }
    }
}
