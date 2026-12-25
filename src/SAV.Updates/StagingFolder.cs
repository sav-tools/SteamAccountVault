using System.Text.Json;

namespace SAV.Updates;

/// <summary>
/// The one question every path into the staging folder asks first: is this
/// really SAV's folder, or a junction or symbolic link to somebody else's?
///
/// <para>One function, because it used to be asked in two places out of
/// eight. Downloading refused a redirected folder while the sweep at every
/// start read, judged and DELETED files through it. An independent review
/// found that.</para>
///
/// <para>The folder and the data root above it are checked, and nothing higher:
/// SAV creates those two, while a user profile kept behind a junction is an
/// ordinary, legitimate Windows setup. The check is made at the moment of use
/// and is not a lock, so it does not claim to stop a program already running
/// as this user from swapping the folder in between.</para>
/// </summary>
internal static class StagingFolder
{
    public static bool IsRedirected(string stagingDirectory)
    {
        try
        {
            var folder = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingDirectory)));
            return IsLink(folder) || (folder.Parent is { } dataRoot && IsLink(dataRoot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            return true;   // cannot tell: treat it as not ours
        }
    }

    private static bool IsLink(DirectoryInfo d) =>
        AttributesOf(d.FullName) is { } attributes && attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>
    /// Null when there is nothing at <paramref name="path"/>. Throws when that
    /// cannot be found out: <c>Exists</c> answers "false" to both, so a file
    /// SAV may not ask about looked like a file that was never written.
    /// </summary>
    public static FileAttributes? AttributesOf(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    /// <summary>False only when there is certainly nothing at <paramref name="path"/>.</summary>
    public static bool MayExist(string path)
    {
        try { return AttributesOf(path) is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// Writes one small file whole: a new temporary file, then a move. The
    /// temporary file is always created, never opened, so a link left under
    /// its name is removed rather than written through.
    /// </summary>
    public static bool WriteJson<T>(string stagingDirectory, string fileName, T value)
    {
        if (IsRedirected(stagingDirectory)) return false;
        var path = Path.Combine(stagingDirectory, fileName);
        var tmp = path + ".tmp";
        var created = false;
        try
        {
            File.Delete(tmp);
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(file, value);
                // The contents before the name: a power cut must not leave the
                // real name on a file whose bytes never reached the drive.
                file.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only what this call made.
            try { if (created) File.Delete(tmp); } catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}
