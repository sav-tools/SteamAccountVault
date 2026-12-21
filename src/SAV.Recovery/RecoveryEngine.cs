using System.Globalization;

namespace SAV.Recovery;

public enum RecoveryState
{
    /// <summary>Primary exists and is readable. Nothing to do.</summary>
    Healthy,
    /// <summary>Neither file exists. A genuinely fresh install.</summary>
    Fresh,
    /// <summary>
    /// The primary is gone but a backup exists. This is NOT a fresh install and
    /// must never be treated as one, or the user silently loses everything.
    /// </summary>
    PrimaryMissingBackupPresent,
    /// <summary>The primary is unreadable or malformed, and a backup exists.</summary>
    PrimaryCorruptBackupPresent,
    /// <summary>The primary is damaged and there is no backup. SAV cannot fix this.</summary>
    PrimaryCorruptNoBackup,
    /// <summary>A path in the chain is a reparse point, or otherwise refused.</summary>
    Unsafe,
    /// <summary>Something holds the file open.</summary>
    Locked,
}

public sealed record RecoveryAssessment
{
    public required RecoveryState State { get; init; }
    public required string Explanation { get; init; }
    /// <summary>What the user can do, in plain words. Empty when SAV can act alone.</summary>
    public string? UserAction { get; init; }
    public bool CanRestore { get; init; }
    public long PrimaryBytes { get; init; }
    public long BackupBytes { get; init; }
    public DateTimeOffset? BackupTaken { get; init; }
}

public sealed record RestoreResult
{
    public required bool Restored { get; init; }
    public required string Explanation { get; init; }
    /// <summary>
    /// Where the damaged original was preserved, if it is still there. Never
    /// deleted.
    ///
    /// <para>Set on a SUCCESSFUL restore, where it is the damaged file SAV
    /// replaced, and on a FAILED one only while the original really is still in
    /// quarantine. An audit found it naming a quarantine path that no longer
    /// existed, because the primary had been moved back out of it and the
    /// single "did everything work" answer could not tell that from a primary
    /// still stuck there -- and the dialog prints this path to the user.
    /// Whatever this names is on disk.</para>
    /// </summary>
    public string? QuarantinedOriginal { get; init; }

    /// <summary>
    /// Every file a failed restore could not put back, in the order a user
    /// should care about them: the quarantined original first, then any SQLite
    /// companion left displaced, then a copy of the backup SAV could not
    /// remove.
    ///
    /// <para>Empty means what <see cref="Explanation"/> is then allowed to say:
    /// every file is where the user left it. One boolean could not express
    /// this. Three states that a single answer merged -- a primary stuck in
    /// quarantine, a write-ahead log stranded beside it under a name
    /// <see cref="KeptCopies.Beside"/> does not glob, and a copy of the backup
    /// left behind where the user never had a database at all -- each produced
    /// a result that said "SAV left your files as they were" or named the wrong
    /// file.</para>
    /// </summary>
    public IReadOnlyList<string> FilesLeftBehind { get; init; } = [];
}

/// <summary>
/// Recovery for SAV's <b>own</b> files.
///
/// <para>Three rules, from the brief and from what the data is worth:</para>
/// <list type="number">
///   <item><b>Never touch authentication material.</b> This type only ever
///   operates on paths the caller owns inside SAV's own directory. It has no
///   knowledge of Steam's files and no code to read them.</item>
///   <item><b>Never delete the damaged original.</b> A corrupt file is still
///   the user's data and may be salvageable by hand, so it is moved aside, not
///   removed.</item>
///   <item><b>Where safe recovery is impossible, stop and say what the user
///   must do.</b> Guessing is worse than admitting.</item>
/// </list>
/// </summary>
public sealed class RecoveryEngine(string primaryPath, string backupPath, Func<string, bool>? validator = null)
{
    private readonly string _primary = Path.GetFullPath(primaryPath);
    private readonly string _backup = Path.GetFullPath(backupPath);

    /// <summary>Decides whether a file's contents are usable. Default: non-empty and readable.</summary>
    private readonly Func<string, bool> _isValid = validator ?? DefaultValidator;

    private static bool DefaultValidator(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length > 0;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Refuses a path whose file or parent directory is a reparse point
    /// (symbolic link, junction or mount point). Without this, a link placed in
    /// SAV's directory could redirect a restore to somewhere else entirely.
    /// </summary>
    public static bool IsUnsafePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (IsReparsePoint(full)) return true;

        var dir = Path.GetDirectoryName(full);
        while (!string.IsNullOrEmpty(dir))
        {
            if (IsReparsePoint(dir)) return true;
            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;
            dir = parent;
        }
        return false;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            var attributes = File.GetAttributes(path);
            return attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public RecoveryAssessment Assess()
    {
        if (IsUnsafePath(_primary) || IsUnsafePath(_backup))
        {
            return new RecoveryAssessment
            {
                State = RecoveryState.Unsafe,
                Explanation = "A file or folder in SAV's data path is a symbolic link or junction.",
                // The second sentence used to read "SAV will not write through a
                // link because it cannot tell where it really goes." It is the
                // user's choice whether to carry on, and if they do, SAV writes
                // through the link -- so the promise was false exactly when it
                // mattered. What is actually true is the narrower thing now
                // said: no backups are taken while the link is there.
                UserAction = "Remove the link, or move SAV's data folder somewhere ordinary, then restart SAV. "
                           + "If you carry on anyway, SAV will not back your list up while the link is "
                           + "there, because it cannot tell where the copies would really go.",
                CanRestore = false,
            };
        }

        var primaryExists = File.Exists(_primary);
        var backupExists = File.Exists(_backup);

        if (!primaryExists && !backupExists)
        {
            return new RecoveryAssessment
            {
                State = RecoveryState.Fresh,
                Explanation = "No data file and no backup. This is a new installation.",
                CanRestore = false,
            };
        }

        if (IsLocked(_primary))
        {
            return new RecoveryAssessment
            {
                State = RecoveryState.Locked,
                Explanation = "SAV's data file is open in another program.",
                UserAction = "Close any other copy of SAV and try again.",
                CanRestore = false,
                PrimaryBytes = Size(_primary),
                BackupBytes = Size(_backup),
            };
        }

        if (!primaryExists)
        {
            // The dangerous case. Starting fresh here would silently discard
            // everything the user had.
            return new RecoveryAssessment
            {
                State = RecoveryState.PrimaryMissingBackupPresent,
                Explanation = "SAV's data file is missing, but a backup of it exists. "
                            + "This is not a new installation, so SAV will not start empty.",
                UserAction = "Restore the backup to get your accounts back.",
                CanRestore = _isValid(_backup),
                BackupBytes = Size(_backup),
                BackupTaken = Taken(_backup),
            };
        }

        if (_isValid(_primary))
        {
            return new RecoveryAssessment
            {
                State = RecoveryState.Healthy,
                Explanation = "SAV's data file is readable.",
                CanRestore = backupExists && _isValid(_backup),
                PrimaryBytes = Size(_primary),
                BackupBytes = Size(_backup),
                BackupTaken = Taken(_backup),
            };
        }

        if (backupExists && _isValid(_backup))
        {
            return new RecoveryAssessment
            {
                State = RecoveryState.PrimaryCorruptBackupPresent,
                Explanation = "SAV's data file is damaged, and a usable backup exists.",
                UserAction = "Restore the backup. The damaged file is kept, not deleted.",
                CanRestore = true,
                PrimaryBytes = Size(_primary),
                BackupBytes = Size(_backup),
                BackupTaken = Taken(_backup),
            };
        }

        return new RecoveryAssessment
        {
            State = RecoveryState.PrimaryCorruptNoBackup,

            // Carefully worded, because the plainer version was false. This
            // looks at two paths only: the database and the live backup. An
            // older generation can be sitting beside them holding every record
            // the user has -- the rotated .bak.1, or a copy SAV set aside on an
            // earlier start -- and saying "there is no usable backup" and "only
            // SAV's own labels and groups are lost" would then be two untrue
            // statements in the one dialog that is telling the user to start
            // moving their files around by hand.
            // "the backup beside it cannot be read either" says there IS one.
            // This state is reached whether the backup is unreadable or simply
            // absent, so on the commoner of the two that sentence invented a
            // file -- and the UserAction below then sends the user looking
            // through the folder for copies, which is a confusing errand if
            // they have just been told a backup is sitting there damaged. The
            // wording that is true of both says what SAV did, not what is on
            // disk. Caught by a re-verification of the fix that introduced it;
            // the previous wording said "there is no usable backup", which was
            // false in the other direction.
            Explanation = "SAV's data file is damaged, and SAV could not read a usable backup beside it.",
            UserAction = "SAV cannot repair this safely. Your Steam accounts are unaffected — only "
                       + "SAV's own labels and groups are at risk. Before starting fresh, look in "
                       + "SAV's data folder: an older copy of your list may be there, under a name "
                       + "ending .bak.1 or .kept- followed by a date. Move the damaged file aside "
                       + "and SAV will start empty, or put one of those copies in its place.",
            CanRestore = false,
            PrimaryBytes = Size(_primary),
            BackupBytes = Size(_backup),
        };
    }

    /// <summary>
    /// Restores the backup over the primary, preserving the damaged original
    /// under a timestamped name. Never deletes anything.
    /// </summary>
    public RestoreResult Restore()
    {
        var assessment = Assess();
        if (!assessment.CanRestore)
        {
            // An OUTCOME, not an instruction. This returned
            // `assessment.UserAction ?? assessment.Explanation`, and a fourth
            // audit found what the user actually read: having just clicked Yes
            // on "SAV's data file is missing, but a backup of it exists --
            // restore it?", they got a message box whose entire text was
            // "Restore the backup to get your accounts back." Nothing said it
            // had failed, nothing said why, and the sentence reads as though
            // the restore had not been attempted yet. 16 of 40 restore
            // outcomes in one grid pass alone take this branch.
            return new RestoreResult
            {
                Restored = false,
                // The trailing clause was `assessment.UserAction ?? Explanation`,
                // and a fifth audit read the result aloud: "SAV could not use
                // that backup, so there was nothing to restore from. Nothing
                // was changed. Restore the backup to get your accounts back."
                // The outcome came first, which was the fix -- and then it
                // instructed the user to do the exact thing the first sentence
                // says is impossible. UserAction is written for a user who is
                // being OFFERED the restore; past the failure it is never the
                // right sentence. Self-contained now, and the one action it
                // names is one that can actually be carried out.
                //
                // Branching on the backup EXISTING, because this branch is
                // reached in both shapes and one sentence cannot serve both:
                // with no backup on disk at all, "SAV could not use that
                // backup" names a file that is not there. The fourth audit's
                // version said it unconditionally, and the test covering the
                // no-backup case passed anyway because it asserts a substring
                // of the tail rather than the sentence the user reads.
                Explanation = File.Exists(_backup)
                    ? "SAV could not use that backup, so there was nothing to restore from. "
                        + "Nothing was changed — SAV has not touched your data file or the "
                        + "backup. If you have another copy of SAV's accounts.db, close SAV "
                        + "and put it in SAV's data folder."
                    : "There was no backup to restore from. Nothing was changed. "
                        + (assessment.UserAction ?? assessment.Explanation),
            };
        }

        string? quarantined = null;
        var displaced = new List<(string Source, string Destination)>();

        // Whether the backup has been copied into the primary's place. The
        // failure paths need this: a copy that exists is one that has to be
        // removed before the original can go back, and PutBack's own guard
        // ("only if the primary is absent") silently did nothing without it.
        var copied = false;

        // And whether the user had a primary at all. Captured BEFORE anything
        // moves, because it is the only way to tell SAV's own copy from the
        // user's file afterwards -- on PrimaryMissingBackupPresent nothing is
        // quarantined, so `quarantined is null` cannot stand in for it, and
        // that is precisely where the false "nothing changed" lived.
        var primaryExisted = File.Exists(_primary);

        try
        {
            if (primaryExisted)
            {
                quarantined = UniqueQuarantinePath();
                File.Move(_primary, quarantined);
            }

            // SQLite's -wal and -shm belong to the database file they sit
            // beside, and nothing binds them to it except the name. Moving the
            // damaged primary aside and copying the backup into its place left
            // the OLD database's write-ahead log sitting next to the NEW file,
            // where SQLite will try to replay it on the next open: frames chain
            // by checksum and page number, with no identifier tying them to a
            // particular database. The restored file can come back reverted or
            // corrupt, and the user is told the restore succeeded.
            //
            // So the three files move as one unit. A -wal that cannot be moved
            // stops the restore outright -- leaving it in place is the exact
            // hazard this guards against, and "left your files as they were" is
            // a far better outcome than a restore that quietly undoes itself.
            var companionBase = quarantined ?? UniqueQuarantinePath();
            foreach (var suffix in Companions)
            {
                var source = _primary + suffix;
                if (!File.Exists(source)) continue;
                try
                {
                    File.Move(source, companionBase + suffix, overwrite: true);
                    displaced.Add((source, companionBase + suffix));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (suffix != "-wal") continue; // -shm is scratch; SQLite rebuilds it.

                    var stranded = PutBack(quarantined, displaced, copied, primaryExisted);
                    return new RestoreResult
                    {
                        Restored = false,
                        Explanation =
                            "SAV could not move the database's write-ahead log out of the " +
                            "way, and restoring without moving it could damage the restored " +
                            "file. "
                            + (stranded.Count == 0
                                ? "Nothing was changed."
                                : "SAV also could not put everything back. These files were "
                                  + "kept, not deleted."),
                        QuarantinedOriginal = StillQuarantined(quarantined),
                        FilesLeftBehind = stranded,
                    };
                }
            }

            File.Copy(_backup, _primary, overwrite: false);
            copied = true;

            if (!_isValid(_primary))
            {
                // The restored copy is no better. Undo, so the user is left
                // exactly as they were rather than worse.
                //
                // The delete is PutBack's job now, not this line's. It used to
                // be here, unguarded, and an audit found the consequence: when
                // the validator answered no BECAUSE something holds the file,
                // this delete throws for the same reason and lands in the outer
                // catch, where `copied` had not yet been cleared and the guard
                // there asked for a quarantine that does not exist on the
                // missing-primary path. Doing it inside PutBack puts the
                // attempt and the report in one place, which is what stops them
                // disagreeing.
                var stranded = PutBack(quarantined, displaced, copied, primaryExisted);
                return new RestoreResult
                {
                    Restored = false,
                    Explanation = stranded.Count == 0
                        ? "The backup turned out to be unusable too. Nothing was changed."
                        : "The backup turned out to be unusable too, and SAV could not put "
                          + "everything back. These files were kept, not deleted.",
                    QuarantinedOriginal = StillQuarantined(quarantined),
                    FilesLeftBehind = stranded,
                };
            }

            return new RestoreResult
            {
                Restored = true,
                Explanation = quarantined is null
                    ? "Your accounts were restored from the backup."
                    : "Your accounts were restored from the backup. The damaged file was kept, not deleted.",
                QuarantinedOriginal = quarantined,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Put the original back if we moved it and then failed.
            //
            // The delete that used to sit here is gone, and the long comment
            // explaining it with it: a fourth audit pointed out that both
            // described a superseded design. They said "PutBack's first step is
            // conditional on !File.Exists(_primary), so it quietly did
            // nothing" -- true of the old PutBack. Its first step IS the delete
            // now, guarded by `copied || !primaryExisted`, which covers
            // strictly more than the `copied && quarantined is not null` here
            // did. Keeping both meant two places deciding the same thing, and
            // the whole point of moving it was that the attempt and the report
            // have to be one decision.
            var stranded = PutBack(quarantined, displaced, copied, primaryExisted);

            return new RestoreResult
            {
                Restored = false,
                Explanation = stranded.Count == 0
                    ? $"Restore failed ({ex.GetType().Name}). SAV left your files as they were."
                    : $"Restore failed ({ex.GetType().Name}), and SAV could not put everything "
                      + "back. These files were kept, not deleted.",
                QuarantinedOriginal = StillQuarantined(quarantined),
                FilesLeftBehind = stranded,
            };
        }
    }

    /// <summary>
    /// The quarantine path, but only while something is actually at it.
    ///
    /// <para>The dialog prints whatever <see cref="RestoreResult.QuarantinedOriginal"/>
    /// holds. An audit found it naming a quarantine path the primary had
    /// already been moved back out of, so the user was pointed at a file that
    /// was not there -- on the one screen whose whole job is telling them where
    /// their data went.</para>
    /// </summary>
    private static string? StillQuarantined(string? quarantined)
    {
        if (quarantined is null) return null;

        try { return File.Exists(quarantined) ? quarantined : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return quarantined; }
    }

    /// <summary>The files SQLite keeps beside a database and that travel with it.</summary>
    private static readonly string[] Companions = ["-wal", "-shm"];

    /// <summary>
    /// Undoes a part-finished restore: the primary first, then every companion
    /// that was moved aside. Each step is independently guarded, because a
    /// failure here means a user whose files are half-moved, and the remaining
    /// steps are still worth attempting.
    ///
    /// <para>Returns the files still out of place, which is empty when the undo
    /// was complete. It returned nothing at all to begin with, so every caller
    /// reported "nothing was changed" whether or not that was true; then it
    /// returned one boolean, which a third audit showed cannot express the
    /// three states it was being asked about. The answers are taken from the
    /// FILE SYSTEM rather than from whether the moves threw: a move can be
    /// skipped by its own guard without throwing, which is how both silent
    /// cases arose.</para>
    /// </summary>
    /// <param name="copied">
    /// Whether the backup was copied into the primary's place before the
    /// failure. Together with <paramref name="primaryExisted"/> this is the
    /// only way to know that an <c>accounts.db</c> sitting there now is SAV's
    /// own artefact rather than the user's file.
    /// </param>
    /// <param name="primaryExisted">
    /// Whether the user had a primary at all when the restore began. On
    /// <c>PrimaryMissingBackupPresent</c> -- the commonest restore trigger --
    /// they did not, so nothing was quarantined, and the undo logic had nothing
    /// to undo and happily said so while SAV's copy sat in place.
    /// </param>
    private IReadOnlyList<string> PutBack(
        string? quarantined,
        List<(string Source, string Destination)> displaced,
        bool copied,
        bool primaryExisted)
    {
        var leftBehind = new List<string>();

        // SAV's own copy of the backup goes FIRST, before the original is moved
        // home, because it is standing in the place the original has to go
        // back to. Always safe to remove: the backup still holds every byte of
        // it. The attempt lives here rather than at the call site because the
        // reason the restore failed is often that something holds this very
        // file, so the attempt and the report have to be one decision -- they
        // were two, and they disagreed.
        if (File.Exists(_primary) && (copied || !primaryExisted))
        {
            try { File.Delete(_primary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        try
        {
            if (quarantined is not null && File.Exists(quarantined) && !File.Exists(_primary))
                File.Move(quarantined, _primary);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        if (quarantined is not null && File.Exists(quarantined)) leftBehind.Add(quarantined);

        // A copy still sitting there where the user had no database at all.
        // Nothing else names it: it is called accounts.db, so it looks like
        // theirs, and no list SAV shows includes it. Where they DID have a
        // primary, a surviving copy is reported through the quarantined
        // original above, which is the file they actually care about.
        //
        // `copied` is deliberately NOT a term here. It is set only after
        // File.Copy RETURNS, so a copy that throws partway -- out of disk, the
        // file locked mid-write -- leaves a partial accounts.db with copied
        // still false, and the first version of this guard would have said
        // nothing about it while the message read "SAV left your files as they
        // were". The question is not whether SAV finished putting a file there;
        // it is whether a file is there now that was not there before. The
        // delete above uses the same reasoning, which is why it reads
        // `copied || !primaryExisted` rather than `copied` alone.
        if (!primaryExisted && File.Exists(_primary)) leftBehind.Add(_primary);

        foreach (var (source, destination) in displaced)
        {
            try
            {
                if (File.Exists(destination) && !File.Exists(source))
                    File.Move(destination, source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            // A -shm left behind does not count against this: SQLite rebuilds
            // it, the restore path says so where it skips one, and reporting a
            // half-undone restore over a scratch file would be its own kind of
            // inaccuracy.
            if (destination.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(destination)) leftBehind.Add(destination);
        }

        return leftBehind;
    }

    /// <summary>
    /// A quarantine name that cannot collide. A plain per-second timestamp
    /// collides when two restores happen inside the same second: File.Move then
    /// throws and the restore fails silently. Found by a real-file test.
    /// </summary>
    private string UniqueQuarantinePath()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var candidate = $"{_primary}.damaged-{stamp}";
        if (Free(candidate)) return candidate;

        for (var n = 2; n < 1000; n++)
        {
            candidate = $"{_primary}.damaged-{stamp}-{n}";
            if (Free(candidate)) return candidate;
        }
        return $"{_primary}.damaged-{stamp}-{Guid.NewGuid():N}";

        // A base is free only if its SIDECAR names are free too, which a
        // fourth audit was right to flag. On the missing-primary path nothing
        // is ever created at the base itself -- only at `base + "-wal"`, by
        // the companion move -- so testing the base alone let two restores in
        // the same second pick the same one, and the companion move uses
        // `overwrite: true`. The second attempt would have overwritten a
        // write-ahead log stranded by the first, which is the user's data and
        // the one thing the uniqueness loop exists to protect. Its own comment
        // already records that the per-second collision is not theoretical.
        static bool Free(string path) =>
            !File.Exists(path) && !Directory.Exists(path)
            && !File.Exists(path + "-wal") && !File.Exists(path + "-shm");
    }

    private static bool IsLocked(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static long Size(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (IOException) { return 0; }
    }

    private static DateTimeOffset? Taken(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).LastWriteTime : null; }
        catch (IOException) { return null; }
    }
}
