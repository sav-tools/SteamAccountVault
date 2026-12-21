using System.Globalization;

namespace SAV.Recovery;

/// <summary>
/// Copies of an account database that SAV keeps and never writes to again.
///
/// <para>This lives here, rather than in the WPF project beside the dialog that
/// uses it, for a specific reason. The data-loss defect this exists to prevent
/// was at the junction between recovery and the startup backup -- two pieces
/// each covered by its own tests, in a project the unit tests cannot reference
/// because it is WPF. The junction was the one part nothing could test. Pure
/// file handling does not belong on the far side of that line.</para>
/// </summary>
public static class KeptCopies
{
    /// <summary>
    /// The rotated previous generation, written by the account store.
    /// </summary>
    public const string RotatedSuffix = ".1";

    /// <summary>
    /// True for a file that can genuinely be half-written: the staging file
    /// SQLite's backup API writes into directly, which is torn if the process
    /// dies mid-copy.
    ///
    /// <para>It used to cover <c>.new</c> as well, and an audit showed that was
    /// wrong in a way that lost data. <c>BackupTo</c> writes into <c>.tmp</c>
    /// and only then renames it, so <c>accounts.db.bak.new</c> is never
    /// half-written -- it is either absent or a complete database holding the
    /// NEWEST copy of the user's accounts, left behind when the process died
    /// between writing it and installing it. Filtering it out of
    /// <see cref="Beside"/> meant the startup path neither named it nor set it
    /// aside, and the next rotation wrote straight over it.</para>
    ///
    /// <para>The justification for filtering it was wrong too: it was added
    /// because a leftover <c>.bak.new</c> made a "genuinely fresh installation"
    /// report that older copies were present. A genuinely fresh installation
    /// cannot have one, since only <c>BackupToIfSafe</c> ever creates it.</para>
    /// </summary>
    public static bool IsStaging(string fileName) =>
        fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An existing kept copy of this exact file, or null. Compares content, and
    /// treats any failure to read as "no match" -- making a redundant copy is a
    /// trivial cost, and skipping a needed one is not.
    /// </summary>
    private static string? AlreadyKept(string path)
    {
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (directory is null) return null;

            var wanted = Fingerprint(path);
            if (wanted is null) return null;

            foreach (var candidate in Directory.GetFiles(
                         directory, Path.GetFileName(path) + ".kept-*"))
            {
                if (IsSidecar(Path.GetFileName(candidate))) continue;
                if (Fingerprint(candidate) is { } found && found.SequenceEqual(wanted))
                    return candidate;
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                      or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static byte[]? Fingerprint(string path)
    {
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return System.Security.Cryptography.SHA256.HashData(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// A name nothing in SAV ever writes to, derived from the file's own, with
    /// a timestamp. The collision loop is not theoretical: the quarantine path
    /// had exactly this bug, found by a real-file test. A per-second stamp,
    /// File.Copy throwing on the second call within that second, and the caller
    /// reading the null it returned as "there was nothing to keep".
    ///
    /// <para>Re-attached here by a fourth audit, which found ab08327 had
    /// inserted AlreadyKept between this comment and its method -- the same
    /// defect 87675ec created in Vdf.cs and 3dc3ba7 fixed there, live one file
    /// along. No build warning either time: GenerateDocumentationFile is
    /// unset.</para>
    /// </summary>
    private static string KeptName(string path) =>
        KeptName(path, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));

    /// <summary>
    /// The same, with the timestamp supplied, so that the collision handling
    /// can actually be tested.
    ///
    /// <para>Public for that reason alone. The first test of the give-up case
    /// built a thousand colliding names from its own <c>DateTime.Now</c> and
    /// passed with the defect restored: writing the files takes longer than a
    /// second, so the stamp this method computed never matched the one the test
    /// had collided with, and the very first candidate was free. A test that
    /// cannot fail is worse than no test, so the clock became a parameter.</para>
    /// </summary>
    public static string KeptName(string path, string stamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(stamp);

        var target = $"{path}.kept-{stamp}";
        for (var n = 2; (File.Exists(target) || Directory.Exists(target)) && n < 1000; n++)
            target = $"{path}.kept-{stamp}-{n}";

        // The loop used to give up here and hand back a name that already
        // existed. The caller then found File.Copy refusing to overwrite and
        // File.Move refusing too, read the resulting null as "the copy could
        // not be made", and SAV refused to start -- over a name clash, with
        // the user's data perfectly intact. An audit found it. A random suffix
        // cannot clash, so there is no reason for the give-up case to exist.
        if (File.Exists(target) || Directory.Exists(target))
            target = $"{path}.kept-{stamp}-{Guid.NewGuid():N}";

        return target;
    }

    /// <summary>
    /// Copies a backup to a name nothing in SAV ever writes to, leaving the
    /// original where it is, and returning the new path -- or null if no copy
    /// could be made.
    ///
    /// <para>Used when the user declines an offered restore, where the backup
    /// itself has to stay at the path the next start will look for it. Declining
    /// must not cost them their accounts, and a per-startup guard cannot deliver
    /// that: the sequence that loses the data spans four startups. Decline;
    /// start again, where the empty database now looks healthy so no restore is
    /// offered; add one account, which is the obvious thing to do when looking
    /// at an empty list, and which takes the database out of the "zero records"
    /// case the guard depends on; then the next two starts rotate the real
    /// backup to the previous generation and then over it. A copy under a name
    /// outside the rotation is the only thing that survives.</para>
    /// </summary>
    public static string? SetAside(string backupPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);
        if (!File.Exists(backupPath)) return null;

        // Already kept, byte for byte? Then it is already durable, and a second
        // copy of it is only clutter.
        //
        // An audit counted the cost of not checking: twenty declined restores
        // made twenty full copies of the same database, each named to the user
        // in its own dialog, and a later start listed all twenty paths in one
        // message box. Deleting old ones automatically is not an option -- they
        // are copies of the user's data, which is the whole point of them -- so
        // the duplicate must simply never be made.
        //
        // Compared by content, not by name or timestamp, so a backup that HAS
        // changed still gets a copy of its own.
        var existing = AlreadyKept(backupPath);
        if (existing is not null) return existing;

        var target = KeptName(backupPath);
        try
        {
            File.Copy(backupPath, target, overwrite: false);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy needs room for a second instance of the file and a handle
            // the antivirus is not holding. A rename needs neither, and gets
            // the data to a durable name just as effectively -- which is the
            // point. Worth trying before giving up, because the caller's
            // fallback for null is to refuse to start.
            //
            // It does cost the live backup its place, and the comment here
            // used to claim the next start would read Fresh and say so. It
            // does not: by then the store has created an empty database at the
            // primary path, so the next start reads Healthy (or, after a
            // corrupt-primary decline, PrimaryCorruptNoBackup), and neither
            // path mentions kept copies. What survives is the data, under a
            // name nothing in SAV writes to. What is lost is the automatic
            // offer to restore it -- which is why the decline message names the
            // kept path on screen, and why that message is the one place this
            // has to be right.
            try
            {
                File.Move(backupPath, target);
                return target;
            }
            catch (Exception moveFailure) when (moveFailure is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Moves a file out of the rotation namespace, returning the new path, or
    /// null if the data could not be got to safety at all.
    ///
    /// <para>A move, not a copy, and that distinction is the whole fix. The
    /// first attempt at this delegated to <see cref="SetAside"/>, which copies
    /// and leaves the original -- so the <c>.bak.1</c> holding the user's
    /// records stayed exactly where the rotation would overwrite it two
    /// startups later, while the dialog told them it would not be touched. A
    /// test caught it. Copying is right for the live backup, which has to stay
    /// at the path the next start looks for; it is precisely wrong here, where
    /// leaving the namespace is the only thing being asked for.</para>
    ///
    /// <para>The copy fallback still counts as success. If the move fails but a
    /// copy lands, the records are durable under a name nothing writes to, and
    /// the original being overwritten later costs nothing.</para>
    /// </summary>
    public static string? MoveAside(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path)) return null;

        var target = KeptName(path);
        try
        {
            File.Move(path, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Copy(path, target, overwrite: false);
                return target;
            }
            catch (Exception copyFailure) when (copyFailure is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Gets every copy out of the rotation namespace, returning the new paths.
    /// Any whose data could not be got to safety at all are reported through
    /// <paramref name="failed"/>, because a caller that is about to promise
    /// these files will survive needs to know which ones will not.
    ///
    /// <para>This exists because of a defect found re-auditing the first fix.
    /// When SAV finds no database and no live backup but a rotated generation
    /// sitting beside them, it tells the user "this is not a fresh
    /// installation... SAV will not overwrite those copies" and names the file.
    /// It then did overwrite it, two startups later: the empty database it
    /// created wrote a new <c>.bak</c>, and the start after that rotated that
    /// empty <c>.bak</c> straight onto the <c>.bak.1</c> holding the user's
    /// only remaining records.</para>
    ///
    /// <para>The lesson is the one the decline path already learned and this
    /// branch had not: the promise and the durable action have to happen in the
    /// same breath. A dialog is not a guard.</para>
    /// </summary>
    public static IReadOnlyList<string> SetAsideAll(
        IEnumerable<string> copies, out IReadOnlyList<string> failed)
    {
        ArgumentNullException.ThrowIfNull(copies);

        var kept = new List<string>();
        var couldNot = new List<string>();

        foreach (var copy in copies)
        {
            // Already outside the rotation namespace; leave it where it is.
            if (Path.GetFileName(copy).Contains(".kept-", StringComparison.OrdinalIgnoreCase))
            {
                kept.Add(copy);
                continue;
            }

            var target = MoveAside(copy);
            if (target is null) couldNot.Add(copy);
            else kept.Add(target);
        }

        failed = couldNot;
        return kept;
    }

    /// <summary>
    /// Copies of the database sitting beside it that are not the live backup:
    /// the rotated generation and anything set aside.
    ///
    /// <para>Their presence means a folder with no <c>accounts.db</c> is NOT a
    /// fresh installation, however much it looks like one. Starting empty over
    /// the top of them without a word is how this class of defect began.</para>
    /// </summary>
    public static IReadOnlyList<string> Beside(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var full = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return [];

        var live = Path.GetFileName(full) + ".bak";
        try
        {
            return Directory.EnumerateFiles(directory, live + "*")
                .Where(p => !string.Equals(Path.GetFileName(p), live, StringComparison.OrdinalIgnoreCase))
                // Staging files are half-written backups in progress, not
                // copies of anything. Counting them meant a leftover
                // accounts.db.bak.new from an interrupted write made a
                // genuinely fresh installation report "older copies are
                // present" and skip its first backup.
                .Where(p => !IsStaging(Path.GetFileName(p)))
                // SQLite sidecars are not copies of anything either, and moving
                // one aside under a .kept- name would separate it from the
                // database it belongs to for good.
                .Where(p => !IsSidecar(Path.GetFileName(p)))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>A SQLite write-ahead log or shared-memory file.</summary>
    private static bool IsSidecar(string fileName) =>
        fileName.EndsWith("-wal", StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith("-shm", StringComparison.OrdinalIgnoreCase);
}
