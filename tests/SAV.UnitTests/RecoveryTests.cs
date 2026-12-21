using System.Linq;
using System.Globalization;
using SAV.Recovery;
using Xunit;
using Xunit.Abstractions;

namespace SAV.UnitTests;

/// <summary>
/// Recovery tested by <b>inducing real failures against real files on disk</b>,
/// not by mocking a filesystem. Bug B10 in the tracker was precisely that
/// recovery had never been exercised this way.
///
/// Each test creates a throwaway directory, damages a real file in a specific
/// way, and checks what the engine does about it.
/// </summary>
public sealed class RecoveryTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sav-recovery-" + Guid.NewGuid().ToString("N"));

    private string Primary => Path.Combine(_dir, "accounts.db");
    private string Backup => Path.Combine(_dir, "accounts.db.bak");

    private RecoveryEngine Engine() => new(Primary, Backup);

    private void Seed(string? primary, string? backup)
    {
        Directory.CreateDirectory(_dir);
        if (primary is not null) File.WriteAllText(Primary, primary);
        if (backup is not null) File.WriteAllText(Backup, backup);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    // ------------------------------------------------------------ assessment

    [Fact]
    public void Healthy_when_the_primary_is_readable()
    {
        Seed("real data", "older data");

        var a = Engine().Assess();

        Assert.Equal(RecoveryState.Healthy, a.State);
        Assert.True(a.PrimaryBytes > 0);
    }

    [Fact]
    public void Fresh_only_when_BOTH_files_are_absent()
    {
        Directory.CreateDirectory(_dir);

        Assert.Equal(RecoveryState.Fresh, Engine().Assess().State);
    }

    [Fact]
    public void A_missing_primary_with_a_backup_is_NOT_treated_as_a_fresh_install()
    {
        // The dangerous case: starting empty here would silently discard
        // everything the user had. Carried over from the prior line's
        // CatalogStore, which got this right (DECISIONS.md D10).
        Seed(primary: null, backup: "the user's accounts");

        var a = Engine().Assess();

        Assert.NotEqual(RecoveryState.Fresh, a.State);
        Assert.Equal(RecoveryState.PrimaryMissingBackupPresent, a.State);
        Assert.True(a.CanRestore);
    }

    [Fact]
    public void An_empty_primary_counts_as_damaged_rather_than_valid()
    {
        // A zero-byte file is the classic result of an interrupted write.
        Seed(primary: "", backup: "good data");

        Assert.Equal(RecoveryState.PrimaryCorruptBackupPresent, Engine().Assess().State);
    }

    [Fact]
    public void Damaged_primary_with_no_backup_stops_and_explains()
    {
        Seed(primary: "", backup: null);

        var a = Engine().Assess();

        Assert.Equal(RecoveryState.PrimaryCorruptNoBackup, a.State);
        Assert.False(a.CanRestore);
        Assert.NotNull(a.UserAction);
        // It must reassure the user about what is NOT lost.
        Assert.Contains("Steam accounts are unaffected", a.UserAction!, StringComparison.Ordinal);
    }

    [Fact]
    public void A_locked_primary_is_reported_as_locked_not_corrupt()
    {
        Seed("data", "backup");
        using var hold = new FileStream(Primary, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var a = Engine().Assess();

        Assert.Equal(RecoveryState.Locked, a.State);
        Assert.False(a.CanRestore);
        Assert.Contains("another program", a.Explanation, StringComparison.Ordinal);
        Assert.Contains("Close any other copy", a.UserAction!, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------- restore

    [Fact]
    public void Restore_brings_the_data_back_and_keeps_the_damaged_original()
    {
        Seed(primary: "", backup: "the real accounts");

        var result = Engine().Restore();

        Assert.True(result.Restored);
        Assert.Equal("the real accounts", File.ReadAllText(Primary));

        // The damaged file must still exist somewhere. Never deleted.
        Assert.NotNull(result.QuarantinedOriginal);
        Assert.True(File.Exists(result.QuarantinedOriginal!));
        output.WriteLine("damaged original kept at: " + Path.GetFileName(result.QuarantinedOriginal!));
    }

    [Fact]
    public void Restore_after_a_missing_primary_needs_no_quarantine()
    {
        Seed(primary: null, backup: "the real accounts");

        var result = Engine().Restore();

        Assert.True(result.Restored);
        Assert.Null(result.QuarantinedOriginal);
        Assert.Equal("the real accounts", File.ReadAllText(Primary));
    }

    [Fact]
    public void Restore_leaves_everything_untouched_when_the_backup_is_also_bad()
    {
        // Both damaged. The engine must not make things worse.
        Seed(primary: "", backup: "");

        var result = Engine().Restore();

        Assert.False(result.Restored);
        Assert.True(File.Exists(Primary));
        Assert.True(File.Exists(Backup));
        Assert.True(
            !Directory.GetFiles(_dir, "*.damaged-*").Any(),
            "expected nothing in Directory.GetFiles(_dir, '*.damaged-*')");
    }

    [Fact]
    public void Restore_refuses_when_there_is_nothing_to_restore_from()
    {
        Seed(primary: "", backup: null);

        var result = Engine().Restore();

        Assert.False(result.Restored);
        Assert.Contains("cannot repair this safely", result.Explanation, StringComparison.Ordinal);
        Assert.True(
            result.Explanation.StartsWith("There was no backup", StringComparison.Ordinal),
            "with no backup on disk the message must not open by blaming 'that backup'");
    }

    [Fact]
    public void A_failed_restore_does_not_tell_the_user_to_do_the_thing_that_just_failed()
    {
        // Had NO test, which a fifth audit established by reverting the fix
        // and getting 253 green. What the user read, having just clicked Yes
        // on "your data file is missing but a backup exists -- restore it?":
        //
        //   "SAV could not use that backup, so there was nothing to restore
        //    from. Nothing was changed. Restore the backup to get your
        //    accounts back."
        //
        // The outcome came first -- that part was the fourth audit's fix --
        // and then it instructed them to do the impossible thing. UserAction
        // is written for a user being OFFERED the restore, and is never the
        // right sentence after it has failed.
        // An explicit rejecting validator: Engine()'s default accepts any
        // non-empty file, so "not a database" would restore happily and never
        // reach the branch under test.
        Seed(primary: null, backup: "not a database");

        var result = new RecoveryEngine(Primary, Backup, _ => false).Restore();

        Assert.False(result.Restored, "an unusable backup must not report a restore");
        Assert.True(
            result.Explanation.StartsWith("SAV could not use that backup", StringComparison.Ordinal),
            "a failed restore must open with the outcome");
        Assert.False(
            result.Explanation.Contains("Restore the backup", StringComparison.Ordinal),
            "it must not then instruct the user to restore the backup it just failed to use");
    }

    [Fact]
    public void A_stranded_write_ahead_log_is_never_overwritten_by_a_later_restore()
    {
        // The guard this pins is UniqueQuarantinePath's sibling check, and it
        // had NO test either. The namer tested the base name only; on the
        // missing-primary path nothing is created AT the base -- only at
        // base + "-wal" -- so a second restore in the same second chose the
        // same base, and the companion move uses overwrite: true.
        //
        // That file is the user's write-ahead log: committed records that are
        // not yet in the database file. Overwriting it is data loss, and it is
        // the one guard here that protects data rather than wording.
        //
        // Driven through Restore() with the stranded logs pre-placed, which is
        // what the state looks like after an earlier restore, rather than by
        // reflecting on the private namer.
        Seed(primary: null, backup: "older");

        // The engine stamps to the SECOND and picks the bare base name first.
        // Seeding only the current second would make this test pass vacuously
        // whenever the clock ticked between here and the call, so every second
        // in a short window is seeded: whichever stamp Restore() lands on, a
        // stranded log is already sitting at its base name.
        var stranded = new List<string>();
        foreach (var offset in new[] { 0, 1, 2 })
        {
            var stamp = DateTime.Now.AddSeconds(offset)
                .ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var path = $"{Primary}.damaged-{stamp}-wal";
            File.WriteAllText(path, "THE-USERS-WAL-DATA");
            stranded.Add(path);
        }

        File.WriteAllText(Primary + "-wal", "the new log");
        var result = Engine().Restore();

        Assert.True(result.Restored);
        foreach (var path in stranded)
        {
            Assert.True(
                File.Exists(path) && File.ReadAllText(path) == "THE-USERS-WAL-DATA",
                "a pre-existing stranded write-ahead log must survive a later restore byte for byte");
        }
    }

    [Fact]
    public void Two_restores_in_the_same_second_both_succeed()
    {
        // Regression: the quarantine filename used a per-second timestamp, so a
        // second restore inside the same second collided, File.Move threw, and
        // the restore failed while reporting only a generic message.
        Seed("current", "older");

        var first = Engine().Restore();
        var afterFirst = File.ReadAllText(Primary);
        var second = Engine().Restore();

        Assert.True(first.Restored);
        Assert.True(second.Restored);
        Assert.Equal("older", afterFirst);
        Assert.Equal("older", File.ReadAllText(Primary));

        // Both damaged originals kept, under distinct names.
        var kept = Directory.GetFiles(_dir, "*.damaged-*");
        Assert.Equal(2, kept.Length);
        Assert.Equal(2, kept.Distinct().Count());
        output.WriteLine("quarantined: " + string.Join(", ", kept.Select(Path.GetFileName)));
    }

    [Fact]
    public void A_custom_validator_decides_what_damaged_means()
    {
        // The real store passes a SQLite integrity check here.
        Seed(primary: "NOT-JSON", backup: "{\"ok\":true}");
        var engine = new RecoveryEngine(Primary, Backup,
            validator: path => File.ReadAllText(path).TrimStart().StartsWith('{'));

        Assert.Equal(RecoveryState.PrimaryCorruptBackupPresent, engine.Assess().State);
        Assert.True(engine.Restore().Restored);
        Assert.Equal("{\"ok\":true}", File.ReadAllText(Primary));
    }

    // ---------------------------------------------------------- unsafe paths

    [Fact]
    public void An_ordinary_path_is_not_flagged_unsafe()
    {
        Seed("data", "backup");

        Assert.False(RecoveryEngine.IsUnsafePath(Primary));
    }

    [Fact]
    public void A_symbolic_link_in_the_data_path_is_refused()
    {
        // THREAT_MODEL A5. Creating a symlink needs either Developer Mode or
        // elevation, so skip rather than fail when the environment forbids it.
        Directory.CreateDirectory(_dir);
        var realFile = Path.Combine(_dir, "real.db");
        File.WriteAllText(realFile, "data");
        var link = Path.Combine(_dir, "link.db");

        try { File.CreateSymbolicLink(link, realFile); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            output.WriteLine("symlink creation not permitted here; skipping the live check");
            return;
        }

        Assert.True(RecoveryEngine.IsUnsafePath(link));

        var engine = new RecoveryEngine(link, Backup);
        var a = engine.Assess();
        Assert.Equal(RecoveryState.Unsafe, a.State);
        Assert.False(a.CanRestore);
        Assert.Contains("symbolic link", a.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void A_symbolic_linked_DIRECTORY_in_the_chain_is_refused()
    {
        Directory.CreateDirectory(_dir);
        var realDir = Path.Combine(_dir, "realdir");
        Directory.CreateDirectory(realDir);
        var linkDir = Path.Combine(_dir, "linkdir");

        try { Directory.CreateSymbolicLink(linkDir, realDir); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            output.WriteLine("directory symlink not permitted here; skipping the live check");
            return;
        }

        var through = Path.Combine(linkDir, "accounts.db");
        File.WriteAllText(through, "data");

        Assert.True(RecoveryEngine.IsUnsafePath(through));
    }

    // ------------------------------------------------- never touches Steam

    [Fact]
    public void The_engine_only_ever_touches_the_two_paths_it_was_given()
    {
        // Structural guarantee: it has no knowledge of Steam at all. If someone
        // adds a Steam path here, this fails.
        var names = typeof(RecoveryEngine).GetMethods()
            .Select(m => m.Name.ToLowerInvariant()).ToList();

        foreach (var forbidden in new[] { "steam", "loginusers", "ssfn", "token", "registry" })
            Assert.DoesNotContain(names, n => n.Contains(forbidden, StringComparison.Ordinal));

        var fields = typeof(RecoveryEngine).GetFields(System.Reflection.BindingFlags.NonPublic
                                                      | System.Reflection.BindingFlags.Instance)
            .Select(f => f.Name.ToLowerInvariant()).ToList();
        foreach (var forbidden in new[] { "steam", "ssfn", "token" })
            Assert.DoesNotContain(fields, f => f.Contains(forbidden, StringComparison.Ordinal));
    }

    [Fact]
    public void A_restore_that_fails_after_copying_still_leaves_the_files_as_they_were()
    {
        // The gap a re-verification found, and the narrowest window in this
        // file: the copy succeeds, and the validator called on the very next
        // line throws.
        //
        // PutBack's first step is conditional on the primary being ABSENT --
        // which is true on every other failure path and false on this one,
        // because the copy just created it. So PutBack did nothing, without
        // throwing and without saying so, and the result reported "SAV left
        // your files as they were" over a primary that had been replaced, with
        // the user's original at a .damaged- name that QuarantinedOriginal
        // reported as null and KeptCopies.Beside does not list (it globs
        // .bak*, not .damaged-*). A file nothing names is a file nobody finds.
        Seed(primary: "the damaged original", backup: "the real accounts");

        var validator = (string path) =>
        {
            var usable = File.Exists(path) && File.ReadAllText(path).Length > 0;

            // Throws only once the primary holds the restored copy, which is
            // exactly the moment Restore reaches for it.
            if (usable && File.ReadAllText(path) == "the real accounts"
                       && string.Equals(path, Primary, StringComparison.OrdinalIgnoreCase))
                throw new IOException("the restored file could not be read back");

            return usable;
        };

        var result = new RecoveryEngine(Primary, Backup, validator).Restore();

        Assert.False(result.Restored);

        // The claim the message makes, asserted rather than assumed.
        Assert.Equal("the damaged original", File.ReadAllText(Primary));
        Assert.Equal("the real accounts", File.ReadAllText(Backup));
        Assert.True(
            !Directory.GetFiles(_dir, "*.damaged-*").Any(),
            "expected nothing in Directory.GetFiles(_dir, '*.damaged-*')");

        // Nothing is out of place, so there is nothing to name.
        Assert.Null(result.QuarantinedOriginal);
        Assert.Contains("left your files as they were", result.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void A_restore_into_an_absent_primary_does_not_claim_nothing_changed_when_its_copy_is_left_behind()
    {
        // PrimaryMissingBackupPresent -- the commonest restore trigger, and the
        // one this file's own comments call the dangerous case. There is no
        // primary, so nothing is quarantined, so the undo logic has nothing to
        // undo and said so. But the restore COPIES a primary into place, and if
        // the failure happens after that copy, a file the user never had is now
        // sitting there called accounts.db while the message says every file is
        // where they left it.
        //
        // A third audit found this after the fix for the quarantined case
        // shipped, because the guard it added asked `copied && quarantined is
        // not null` -- and quarantined is null on exactly this path. Widening
        // the guard is not enough either: when the reason the validator
        // answered no is that something holds the file, the delete fails for
        // the same reason. The honest answer has to come from looking at the
        // disk.
        Seed(primary: null, backup: "the real accounts");
        Assert.False(File.Exists(Primary));

        FileStream? grabbed = null;
        try
        {
            var validator = (string path) =>
            {
                // AccountStore.IsIntactDatabase answers "no" for a file it
                // cannot open, swallowing the sharing violation -- so this is
                // what the real validator does when another process has the
                // freshly copied file, not an invented failure mode.
                if (grabbed is null
                    && string.Equals(path, Primary, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(path))
                {
                    grabbed = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return false;
                }

                return File.Exists(path) && File.ReadAllText(path).Length > 0;
            };

            var result = new RecoveryEngine(Primary, Backup, validator).Restore();

            Assert.False(result.Restored);

            // SAV's own copy is still there and the user never had it. Either
            // it is gone, or the result says so and names it -- never silence.
            if (File.Exists(Primary))
            {
                Assert.DoesNotContain(
                    "left your files as they were", result.Explanation, StringComparison.Ordinal);
                Assert.True(
                    result.FilesLeftBehind.Contains(Primary),
                    "a copy left where the user had no database must be named");
            }
            else
            {
                Assert.True(
                    !result.FilesLeftBehind.Any(),
                    "expected nothing in result.FilesLeftBehind");
            }
        }
        finally
        {
            grabbed?.Dispose();
        }
    }

    [Fact]
    public void A_restore_never_names_a_file_that_is_not_there()
    {
        // The other half of the same audit finding. When the primary goes back
        // successfully but a companion cannot, the single "did it all work"
        // answer was false -- and the failure result then named the quarantine
        // path, which by then did not exist, because the primary had been moved
        // back out of it. The dialog prints that path to the user.
        //
        // So whatever a result names must be on disk. Asserted for every file
        // it names, on a path where exactly one thing is genuinely stranded.
        Seed(primary: "the damaged original", backup: "the real accounts");
        File.WriteAllText(Primary + "-wal", "the write-ahead log");

        var holds = new List<FileStream>();
        try
        {
            var validator = (string path) =>
            {
                var usable = File.Exists(path) && File.ReadAllText(path).Length > 0;

                if (usable && File.ReadAllText(path) == "the real accounts"
                           && string.Equals(path, Primary, StringComparison.OrdinalIgnoreCase))
                {
                    // Pin the displaced write-ahead log where it is, so the
                    // primary can go back and the companion cannot.
                    foreach (var moved in Directory.GetFiles(_dir, "*.damaged-*-wal"))
                        holds.Add(new FileStream(
                            moved, FileMode.Open, FileAccess.Read, FileShare.Read));

                    throw new IOException("the restored file could not be read back");
                }

                return usable;
            };

            var result = new RecoveryEngine(Primary, Backup, validator).Restore();

            Assert.False(result.Restored);

            foreach (var named in result.FilesLeftBehind)
                Assert.True(File.Exists(named), "a result named a file that is not on disk");

            if (result.QuarantinedOriginal is { } quarantined)
                Assert.True(File.Exists(quarantined), "QuarantinedOriginal named a file that is not on disk");

            // The stranded log is the thing nothing used to name: Beside()
            // globs .bak*, so it never appeared in any list the user saw.
            Assert.NotEmpty(result.FilesLeftBehind);
            Assert.True(
                result.FilesLeftBehind.Any(p => p.EndsWith("-wal", StringComparison.Ordinal)),
                "the stranded write-ahead log must be named");
        }
        finally
        {
            foreach (var held in holds) held.Dispose();
        }
    }

    [Fact]
    public void A_restore_that_cannot_put_the_original_back_says_so_and_names_it()
    {
        // The other half: SAV genuinely cannot undo. The message must change
        // and the file must be named, because this is the one outcome where the
        // user has a file in a place they have never seen.
        //
        // Reached by holding the quarantined original open so it cannot be
        // moved back. The quarantine name is derived from the primary's, so it
        // cannot be opened before the restore begins -- a validator that throws
        // the first time it sees the restored copy gives a point inside the
        // call where the file exists and the move has not been attempted yet.
        Seed(primary: "the damaged original", backup: "the real accounts");

        var holds = new List<FileStream>();
        try
        {
            var validator = (string path) =>
            {
                var usable = File.Exists(path) && File.ReadAllText(path).Length > 0;

                if (usable && File.ReadAllText(path) == "the real accounts"
                           && string.Equals(path, Primary, StringComparison.OrdinalIgnoreCase))
                {
                    // Pin every quarantined original where it is, then fail.
                    // FileShare.Read, not None. Read still denies the delete
                    // access File.Move needs, so the put-back fails exactly as
                    // intended -- and it leaves the assertions below able to
                    // read the file, which is the whole point of naming it.
                    foreach (var damaged in Directory.GetFiles(_dir, "*.damaged-*"))
                        holds.Add(new FileStream(
                            damaged, FileMode.Open, FileAccess.Read, FileShare.Read));

                    throw new IOException("the restored file could not be read back");
                }

                return usable;
            };

            var result = new RecoveryEngine(Primary, Backup, validator).Restore();

            Assert.False(result.Restored);
            Assert.NotNull(result.QuarantinedOriginal);
            Assert.True(File.Exists(result.QuarantinedOriginal!));
            Assert.Equal("the damaged original", File.ReadAllText(result.QuarantinedOriginal!));

            // And the message must NOT claim the files are as the user left
            // them, because they are not.
            Assert.DoesNotContain("left your files as they were", result.Explanation, StringComparison.Ordinal);
            Assert.Contains("kept, not deleted", result.Explanation, StringComparison.Ordinal);
        }
        finally
        {
            foreach (var held in holds) held.Dispose();
        }
    }
}
