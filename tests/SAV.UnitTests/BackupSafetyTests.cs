using System.Linq;
using System.Globalization;
using SAV.Core;
using SAV.Infrastructure;
using SAV.Recovery;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// Regressions for two data-loss defects found by audit after the backup and
/// recovery work had already been reported as done. Both were introduced by
/// that work, and neither was caught by its tests, because each test checked
/// one half of a pair that was only destructive together.
///
/// <para>Real files on disk throughout. A mocked filesystem would pass every
/// one of these while the product lost the user's accounts.</para>
/// </summary>
public sealed class BackupSafetyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sav-safety-" + Guid.NewGuid().ToString("N"));
    private readonly List<AccountStore> _open = [];

    private string Db => Path.Combine(_dir, "accounts.db");
    private string Bak => Db + ".bak";

    private AccountStore Open(string? path = null)
    {
        Directory.CreateDirectory(_dir);
        var store = new AccountStore(path ?? Db);
        _open.Add(store);
        return store;
    }

    private int RecordsIn(string path)
    {
        using var store = new AccountStore(path);
        return store.Count();
    }

    /// <summary>
    /// A validator that recognises a SQLite file by its header without opening
    /// it. The sidecar tests need this: <see cref="AccountStore.IsIntactDatabase"/>
    /// opens the database to run <c>integrity_check</c>, and the databases here
    /// are in WAL mode, so that open legitimately creates a fresh <c>-wal</c>
    /// beside the restored file. With the real validator a test cannot tell the
    /// engine's work from SQLite's, which is what made the first version of
    /// these two tests fail for the wrong reason. Nothing but the engine touches
    /// the sidecars under this one.
    /// </summary>
    private static bool LooksLikeSqlite(string path)
    {
        if (!File.Exists(path)) return false;
        var header = new byte[16];
        using var stream = File.OpenRead(path);
        return stream.ReadAtLeast(header, 16, throwOnEndOfStream: false) == 16
            && System.Text.Encoding.ASCII.GetString(header, 0, 15) == "SQLite format 3";
    }

    private const byte StaleByte = 0xAB;

    private static void WriteStaleSidecar(string path, int length) =>
        File.WriteAllBytes(path, Enumerable.Repeat(StaleByte, length).ToArray());

    private static bool IsStaleSidecar(string path) =>
        File.Exists(path) && File.ReadAllBytes(path) is [StaleByte, ..];

    private static AccountRecord Record(string alias, uint accountId) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = $"login{accountId}",
    };

    public void Dispose()
    {
        foreach (var s in _open) s.Dispose();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    // ------------------------------------------------- the data-loss scenario

    [Fact]
    public void Backup_refuses_to_replace_a_populated_backup_with_an_empty_database()
    {
        // The defect, exactly as it ran. The user's database goes missing. SAV
        // offers to restore the backup and they decline -- the dialog tells
        // them, in so many words, that the backup is left untouched and can be
        // restored on any later start. AccountStore then opens the missing path
        // with ReadWriteCreate and creates an empty database, which reports
        // "ok (0 records)" because it is a perfectly healthy empty database.
        // The startup backup then copied that over the only good one.
        //
        // Guaranteed, irreversible, within one startup, on the single code path
        // written to prevent precisely this loss.
        var original = Open();
        original.Save(Record("alpha", 20001));
        original.Save(Record("beta", 20002));
        Assert.True(original.BackupToIfSafe(Bak, out _));
        original.Dispose();
        _open.Remove(original);

        File.Delete(Db);
        Assert.Equal(2, RecordsIn(Bak));

        var recreated = Open();
        Assert.Equal(0, recreated.Count());

        var allowed = recreated.BackupToIfSafe(Bak, out var refused);

        Assert.False(allowed);
        Assert.NotNull(refused);
        Assert.Equal(2, RecordsIn(Bak));
    }

    [Fact]
    public void Backup_refusal_does_not_rotate_the_previous_generation_away()
    {
        // A refusal must change nothing at all. Rotating .bak to .bak.1 and
        // then declining to write would leave the backup path empty, which is
        // the same loss by a slower route.
        var store = Open();
        store.Save(Record("alpha", 20011));
        Assert.True(store.BackupToIfSafe(Bak, out _));
        store.Dispose();
        _open.Remove(store);

        File.Delete(Db);
        var recreated = Open();
        Assert.False(recreated.BackupToIfSafe(Bak, out _));

        Assert.True(File.Exists(Bak));
        Assert.Equal(1, RecordsIn(Bak));
    }

    [Fact]
    public void Backup_keeps_one_previous_generation()
    {
        // A single backup refreshed on every start only protects against the
        // file being lost or damaged. It tracks deletions faithfully, so a user
        // who removes accounts by mistake and restarts has nothing to go back
        // to. One generation of history is cheap and covers that.
        var store = Open();
        store.Save(Record("alpha", 20021));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        store.Save(Record("beta", 20022));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        Assert.Equal(2, RecordsIn(Bak));
        Assert.Equal(1, RecordsIn(Bak + ".1"));
    }

    [Fact]
    public void Backup_proceeds_when_there_is_nothing_to_lose()
    {
        // An empty database backing up over nothing, and over an empty backup,
        // are both fine. The guard is about not destroying records, not about
        // refusing to run.
        var store = Open();
        Assert.True(store.BackupToIfSafe(Bak, out _));
        Assert.True(store.BackupToIfSafe(Bak, out _));
        Assert.Equal(0, RecordsIn(Bak));
    }

    [Fact]
    public void Backup_proceeds_when_the_existing_backup_is_unreadable()
    {
        // A corrupt backup holds nothing worth protecting, so a healthy
        // database must be allowed to replace it. Refusing here would mean one
        // damaged backup file permanently stopped SAV from taking new ones.
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Bak, "this is not a database");

        var store = Open();
        store.Save(Record("alpha", 20031));

        Assert.True(store.BackupToIfSafe(Bak, out _));
        Assert.Equal(1, RecordsIn(Bak));
    }

    // --------------------------------------- the loss that spans four startups

    [Fact]
    public void Declining_a_restore_survives_the_startups_that_follow_it()
    {
        // The first fix for the data-loss defect was a per-startup guard, and
        // the loss does not happen in one startup. It happens like this:
        //
        //   1. database missing, restore declined -- guard holds, backup safe
        //   2. the new empty database looks perfectly healthy, so no restore is
        //      offered and the user is simply shown an empty list
        //   3. they add an account, which is the obvious response to an empty
        //      list, and the database stops being in the "zero records" case
        //      the guard depends on
        //   4. the next start rotates the real backup to .bak.1
        //   5. the one after that rotates over it
        //
        // Decline, add one account, restart twice, everything gone. Each of the
        // nine tests around this one checks a single startup, which is the
        // blind spot that let the first fix look complete.
        var original = Open();
        original.Save(Record("alpha", 20071));
        original.Save(Record("beta", 20072));
        original.Save(Record("gamma", 20073));
        Assert.True(original.BackupToIfSafe(Bak, out _));
        original.Dispose();
        _open.Remove(original);

        File.Delete(Db);

        // Startup 1: the restore is declined. This is the durable step.
        var keptAside = KeptCopies.SetAside(Bak);
        Assert.NotNull(keptAside);
        Assert.Equal(3, RecordsIn(keptAside));

        // Startup 2: empty database, reports healthy, guard refuses the backup.
        var s2 = Open();
        Assert.False(s2.BackupToIfSafe(Bak, out _));

        // Step 3: the user adds an account. The guard no longer applies.
        s2.Save(Record("new", 20074));

        // Startups 3 and 4: rotation now runs freely and eats both the live
        // backup and the generation behind it.
        Assert.True(s2.BackupToIfSafe(Bak, out _));
        Assert.True(s2.BackupToIfSafe(Bak, out _));
        s2.Dispose();
        _open.Remove(s2);

        Assert.Equal(1, RecordsIn(Bak));
        Assert.Equal(1, RecordsIn(Bak + ".1"));

        // And the set-aside copy is still there, untouched, with all three.
        Assert.Equal(3, RecordsIn(keptAside));
    }

    [Fact]
    public void A_folder_holding_kept_copies_is_not_a_fresh_installation()
    {
        // With no database and no live backup, the recovery engine reports
        // Fresh, which reads as "new installation" and starts the user empty
        // without a word. If a rotated or set-aside copy is sitting right
        // there, that is wrong and silent -- the same shape as the original
        // defect.
        var store = Open();
        store.Save(Record("alpha", 20081));
        store.BackupTo(Bak);
        store.Dispose();
        _open.Remove(store);

        var kept = KeptCopies.SetAside(Bak);
        File.Delete(Db);
        File.Delete(Bak);

        Assert.Equal(RecoveryState.Fresh,
            new RecoveryEngine(Db, Bak, AccountStore.IsIntactDatabase).Assess().State);

        var copies = KeptCopies.Beside(Db);
        Assert.True(copies.Contains(kept), "expected the list to name this file");
    }

    [Fact]
    public void Kept_copies_exclude_the_live_backup_and_include_the_rotation()
    {
        var store = Open();
        store.Save(Record("alpha", 20091));
        Assert.True(store.BackupToIfSafe(Bak, out _));
        store.Save(Record("beta", 20092));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        var copies = KeptCopies.Beside(Db);

        Assert.False(copies.Contains(Bak), "the list must not name this file");
        Assert.True(copies.Contains(Bak + KeptCopies.RotatedSuffix), "expected the list to name this file");
    }

    [Fact]
    public void Setting_aside_twice_in_the_same_second_makes_two_copies()
    {
        // The quarantine path had exactly this collision, found by a real-file
        // test: a per-second stamp, File.Copy throwing, and the caller reading
        // the null as "nothing to keep".
        //
        // The two copies now have to differ in CONTENT for this to be the
        // collision case at all. Setting the same bytes aside twice is
        // deliberately deduplicated -- twenty declined restores used to make
        // twenty identical copies -- so the name clash can only still arise
        // between two genuinely different backups taken inside one second,
        // which is what this builds.
        var store = Open();
        store.Save(Record("alpha", 20101));
        store.BackupTo(Bak);

        var first = KeptCopies.SetAside(Bak);

        store.Save(Record("beta", 20102));
        store.BackupTo(Bak);

        var second = KeptCopies.SetAside(Bak);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.True(first != second, "the two quarantine names must differ");
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
        Assert.Equal(1, RecordsIn(first!));
        Assert.Equal(2, RecordsIn(second!));
    }

    [Fact]
    public void Setting_aside_a_backup_that_is_not_there_reports_so()
    {
        Directory.CreateDirectory(_dir);
        Assert.Null(KeptCopies.SetAside(Bak));
    }

    [Fact]
    public void A_failed_backup_write_leaves_the_previous_one_in_place()
    {
        // Rotate-then-write leaves nothing at the backup path when the write
        // fails, and the engine reads a missing backup as a fresh install: it
        // would start the user empty and silently with their data in a .1 that
        // nothing looks at. Write first, then rotate and install in one step.
        var store = Open();
        store.Save(Record("alpha", 20111));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        // Make the staged write fail by holding a directory at its path.
        Directory.CreateDirectory(Bak + ".new");

        Assert.ThrowsAny<Exception>(() => store.BackupToIfSafe(Bak, out _));

        Assert.True(File.Exists(Bak));
        Assert.Equal(1, RecordsIn(Bak));
    }

    // ----------------------------------------------------- one unreadable row

    [Fact]
    public void One_corrupted_row_does_not_empty_the_whole_list()
    {
        // Read parses GUIDs, SteamID64s and three timestamps. Any of those
        // throws on a row corrupted or hand-edited, and the exception used to
        // escape List(): the shell caught it and showed an empty account list,
        // while CheckHealth went on saying "ok" because integrity_check passes
        // on a structurally sound database that happens to hold a nonsense
        // value. Being shown none of your accounts, with nothing saying why,
        // invites you to add them all again over the top of the real ones.
        var store = Open();
        store.Save(Record("alpha", 20121));
        store.Save(Record("beta", 20122));
        store.Save(Record("gamma", 20123));
        store.Dispose();
        _open.Remove(store);

        // Targeted by account_name, not by alias. The alias column is now
        // ciphertext, so a WHERE on its plaintext matches nothing and the test
        // would corrupt no row at all while still passing its first assertion.
        Corrupt("UPDATE accounts SET created = 'not a timestamp' WHERE account_name = 'login20122'");

        var reopened = Open();
        var rows = reopened.List();

        Assert.Equal(2, rows.Count);
        Assert.Equal(1, reopened.UnreadableRows);
        Assert.StartsWith("ok", reopened.CheckHealth(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_clean_list_reports_no_unreadable_rows()
    {
        var store = Open();
        store.Save(Record("alpha", 20131));

        Assert.True(
            store.List().Count() == 1,
            "expected exactly one entry in store.List()");
        Assert.Equal(0, store.UnreadableRows);
    }

    [Fact]
    public void A_corrupted_steam_id_is_survivable_too()
    {
        var store = Open();
        store.Save(Record("alpha", 20141));
        store.Save(Record("beta", 20142));
        store.Dispose();
        _open.Remove(store);

        Corrupt("UPDATE accounts SET steam_id64 = 'xx' WHERE account_name = 'login20141'");

        var reopened = Open();

        Assert.True(
            reopened.List().Count() == 1,
            "expected exactly one entry in reopened.List()");
        Assert.Equal(1, reopened.UnreadableRows);
    }

    /// <summary>Writes straight to the file, bypassing validation, as damage would.</summary>
    private void Corrupt(string sql)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Db,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------ WAL sidecars on restore

    [Fact]
    public void Restore_moves_the_wal_sidecar_aside_with_the_damaged_primary()
    {
        // SQLite's -wal belongs to the database file beside it, and nothing
        // binds the two except the name: frames chain by checksum and page
        // number, with no identifier tying them to a particular database. The
        // restore moved the damaged primary aside and copied the backup into
        // its place, leaving the OLD write-ahead log sitting next to the NEW
        // file -- where SQLite tries to replay it on the next open. The user is
        // told the restore succeeded and gets a database that may be reverted
        // or corrupt.
        var store = Open();
        store.Save(Record("alpha", 20041));
        store.Save(Record("beta", 20042));
        store.BackupTo(Bak);
        store.Dispose();
        _open.Remove(store);

        // Damage the primary and leave a write-ahead log beside it.
        File.WriteAllText(Db, "corrupt");
        WriteStaleSidecar(Db + "-wal", 8192);
        WriteStaleSidecar(Db + "-shm", 32768);

        var result = new RecoveryEngine(Db, Bak, LooksLikeSqlite).Restore();

        Assert.True(result.Restored);
        Assert.False(IsStaleSidecar(Db + "-wal"));
        Assert.False(IsStaleSidecar(Db + "-shm"));

        // Kept, not deleted, and alongside the primary they belong to.
        Assert.NotNull(result.QuarantinedOriginal);
        Assert.True(IsStaleSidecar(result.QuarantinedOriginal + "-wal"));
        Assert.True(IsStaleSidecar(result.QuarantinedOriginal + "-shm"));

        Assert.Equal(2, RecordsIn(Db));
    }

    [Fact]
    public void Restore_clears_a_wal_left_behind_by_a_vanished_primary()
    {
        // The primary is gone but its sidecars are not -- a partial delete, a
        // sync tool, a half-finished copy. There is no primary to move aside,
        // so the loop that moves companions must still run.
        var store = Open();
        store.Save(Record("alpha", 20051));
        store.BackupTo(Bak);
        store.Dispose();
        _open.Remove(store);

        File.Delete(Db);
        WriteStaleSidecar(Db + "-wal", 8192);

        var result = new RecoveryEngine(Db, Bak, LooksLikeSqlite).Restore();

        Assert.True(result.Restored);
        Assert.False(IsStaleSidecar(Db + "-wal"));
        Assert.Equal(1, RecordsIn(Db));
    }

    [Fact]
    public void Restore_puts_the_companions_back_when_the_backup_is_also_bad()
    {
        // "Nothing was changed" has to mean the sidecars too. Undoing the
        // primary and leaving the -wal in quarantine would hand back a database
        // missing its newest commits -- silently, since the database itself
        // would open perfectly well.
        //
        // Reaching this branch needs a validator that accepts the backup and
        // rejects the copy of it, which a deterministic validator cannot do:
        // the engine checks the same predicate on both. That makes the undo
        // path unreachable in production today and worth testing anyway, since
        // it is what the result message promises.
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Db, "corrupt but present");
        File.WriteAllText(Bak, "stands in for a good backup");
        WriteStaleSidecar(Db + "-wal", 4096);

        static bool OnlyTheBackupIsValid(string path) =>
            path.EndsWith(".bak", StringComparison.Ordinal);

        var result = new RecoveryEngine(Db, Bak, OnlyTheBackupIsValid).Restore();

        Assert.False(result.Restored);
        Assert.Equal("corrupt but present", File.ReadAllText(Db));
        Assert.True(IsStaleSidecar(Db + "-wal"));
        Assert.Equal(4096, new FileInfo(Db + "-wal").Length);
    }

    [Fact]
    public void Backup_clears_a_stale_wal_beside_the_destination()
    {
        // Same hazard at the other end. BackupTo writes a complete database and
        // moves it into place; a -wal already sitting at that path belongs to
        // whatever was there before and would be replayed into the new backup.
        var store = Open();
        store.Save(Record("alpha", 20061));
        File.WriteAllBytes(Bak + "-wal", new byte[8192]);

        store.BackupTo(Bak);

        Assert.False(File.Exists(Bak + "-wal"));
        Assert.Equal(1, RecordsIn(Bak));
    }

    // --------------------------------- the loss one file along the rotation

    [Fact]
    public void Backup_refuses_when_only_the_rotated_generation_holds_records()
    {
        // The defect a re-audit found in the first fix, reproduced exactly.
        //
        // The guard looked only at the live backup. Lose the database and the
        // live backup together -- a half-finished sync, a partial delete, a
        // restore gone wrong -- and what is left is a .bak.1 holding the user's
        // records. The guard found no live backup to protect, so it allowed the
        // write, and the write went through the unguarded "no backup exists"
        // branch. One startup later the rotation carried that empty backup onto
        // the .bak.1.
        //
        // Two startups. Both guarded. Data gone. Same shape as the original
        // defect and as its first incomplete fix: a per-startup guard against a
        // loss that takes several startups.
        var original = Open();
        original.Save(Record("alpha", 20151));
        original.Save(Record("beta", 20152));
        original.Save(Record("gamma", 20153));
        Assert.True(original.BackupToIfSafe(Bak, out _));
        Assert.True(original.BackupToIfSafe(Bak, out _));
        original.Dispose();
        _open.Remove(original);

        Assert.Equal(3, RecordsIn(Bak + ".1"));

        // The loss: database and live backup both gone, rotation left behind.
        File.Delete(Db);
        File.Delete(Bak);

        // Startup: the store creates an empty database, which is healthy.
        var recreated = Open();
        Assert.Equal(0, recreated.Count());

        var allowed = recreated.BackupToIfSafe(Bak, out var refused);

        Assert.False(allowed);
        Assert.NotNull(refused);
        Assert.False(File.Exists(Bak));
        Assert.Equal(3, RecordsIn(Bak + ".1"));
    }

    [Fact]
    public void An_empty_database_never_reaches_the_rotated_generation()
    {
        // The same trace carried through the second startup, which is where the
        // records actually died. Without the guard this reads:
        //
        //   startup 2: backup RAN      -> .bak = 0 rec, .bak.1 = 3 rec
        //   startup 3: backup RAN      -> .bak = 0 rec, .bak.1 = 0 rec
        //
        // A single-startup test cannot see that, which is why both earlier
        // reviews of this code passed.
        var original = Open();
        for (uint i = 0; i < 3; i++) original.Save(Record("acct" + i, 20161 + i));
        Assert.True(original.BackupToIfSafe(Bak, out _));
        Assert.True(original.BackupToIfSafe(Bak, out _));
        original.Dispose();
        _open.Remove(original);

        File.Delete(Db);
        File.Delete(Bak);

        var recreated = Open();
        Assert.False(recreated.BackupToIfSafe(Bak, out _));
        Assert.False(recreated.BackupToIfSafe(Bak, out _));
        Assert.False(recreated.BackupToIfSafe(Bak, out _));

        Assert.Equal(3, RecordsIn(Bak + ".1"));
    }

    [Fact]
    public void Rotation_still_ages_the_previous_generation_out()
    {
        // The guard must not turn into a ratchet. Deliberately removing
        // accounts is a legitimate thing to do, and a backup that refused to
        // move once any older copy held more records would freeze permanently
        // after the first deletion -- which is not safety, it is a different
        // way of giving the user a backup that does not match their data.
        //
        // The guard is narrow on purpose: it fires only when the database holds
        // no records at all, which is the one state SAV cannot distinguish from
        // "the store just created this file".
        var store = Open();
        store.Save(Record("alpha", 20171));
        store.Save(Record("beta", 20172));
        store.Save(Record("gamma", 20173));
        Assert.True(store.BackupToIfSafe(Bak, out _));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        store.Delete(store.List()[0].Id);
        store.Delete(store.List()[0].Id);

        Assert.True(store.BackupToIfSafe(Bak, out _));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        Assert.Equal(1, RecordsIn(Bak));
        Assert.Equal(1, RecordsIn(Bak + ".1"));
    }

    [Fact]
    public void Rotation_clears_stale_sidecars_at_both_destinations()
    {
        // File.Replace moves content between three paths and carries no
        // sidecars with it, so a -wal left at either destination now belongs to
        // a database that is no longer there. SQLite would replay it anyway:
        // frames are matched by checksum and page number, with nothing tying
        // them to a file. BackupTo cleaned up after itself; the rotation did
        // not.
        var store = Open();
        store.Save(Record("alpha", 20181));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        WriteStaleSidecar(Bak + "-wal", 8192);
        WriteStaleSidecar(Bak + "-shm", 32768);
        WriteStaleSidecar(Bak + ".1-wal", 8192);
        WriteStaleSidecar(Bak + ".1-shm", 32768);

        store.Save(Record("beta", 20182));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        Assert.False(IsStaleSidecar(Bak + "-wal"));
        Assert.False(IsStaleSidecar(Bak + "-shm"));
        Assert.False(IsStaleSidecar(Bak + ".1-wal"));
        Assert.False(IsStaleSidecar(Bak + ".1-shm"));

        Assert.Equal(2, RecordsIn(Bak));
        Assert.Equal(1, RecordsIn(Bak + ".1"));
    }

    [Fact]
    public void A_rotation_that_cannot_finish_leaves_no_staging_file()
    {
        // The first version of this test could not fail. It ran the happy
        // path, where File.Replace consumes the staging file by itself, and
        // then asserted through KeptCopies.Beside -- which filters staging
        // names, so the assertion was true however many staging files existed.
        // An audit deleted the whole finally block and all 194 tests still
        // passed.
        //
        // This one forces both the File.Replace and the install move to fail,
        // which is the only state in which the staging file can outlive the
        // call, and looks at the directory rather than at a filtered view of
        // it.
        var store = Open();
        store.Save(Record("alpha", 20231));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        Directory.CreateDirectory(Bak + ".1");
        using (new FileStream(Bak, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            store.Save(Record("beta", 20232));
            Assert.False(store.BackupToIfSafe(Bak, out var refused));
            Assert.NotNull(refused);
        }

        Assert.False(File.Exists(Bak + ".new"));
        Assert.True(
            !Directory.GetFiles(_dir, "*.new").Any(),
            "expected nothing in Directory.GetFiles(_dir, '*.new')");
        Assert.True(
            !Directory.GetFiles(_dir, "*.tmp").Any(),
            "expected nothing in Directory.GetFiles(_dir, '*.tmp')");
    }

    [Fact]
    public void A_refused_rotation_leaves_both_generations_alone()
    {
        // When File.Replace fails, the fallback used to MOVE the live backup
        // into the rotation. That empties the backup path for an instant; if
        // the install then failed, the undo put the backup back and left the
        // rotated generation DELETED -- while the method returned false and
        // the caller logged "startup backup skipped". A generation destroyed
        // on a path that reports having done nothing is the worst kind of
        // silence.
        //
        // The fallback copies instead, so there is no step that removes either
        // file and no undo to get wrong.
        //
        // A third audit then showed this test could not fail, and that the code
        // it guarded was still wrong. It asserted the .bak.1 EXISTED and never
        // what it held -- and the copy landed directly on .bak.1, so a failed
        // install left the previous generation overwritten by the live backup
        // while the method reported having done nothing. Exactly the harm the
        // move was replaced to prevent, reached by a shorter route, under a
        // green test. The copy now goes to a staging name and is put into place
        // only after the install succeeds, and the record counts below are what
        // make that visible: assert existence and the defect hides.
        var store = Open();
        store.Save(Record("alpha", 20241));
        Assert.True(store.BackupToIfSafe(Bak, out _));
        store.Save(Record("beta", 20242));
        Assert.True(store.BackupToIfSafe(Bak, out _));

        Assert.Equal(2, RecordsIn(Bak));
        Assert.Equal(1, RecordsIn(Bak + ".1"));

        store.Save(Record("gamma", 20243));
        using (new FileStream(Bak, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(store.BackupToIfSafe(Bak, out _));

        Assert.True(File.Exists(Bak));
        Assert.True(File.Exists(Bak + ".1"));
        Assert.Equal(2, RecordsIn(Bak));
        Assert.Equal(1, RecordsIn(Bak + ".1"));
        Assert.False(File.Exists(Bak + ".1.tmp"));
    }

    // ------------------------------------------- copy aside vs. move aside

    [Fact]
    public void Setting_aside_keeps_the_live_backup_where_the_next_start_looks()
    {
        // The decline path copies. The backup has to stay at the path the
        // recovery engine reads, or the next start sees no backup and reports
        // Fresh -- which is the state this whole area exists to stop being
        // silent about.
        var store = Open();
        store.Save(Record("alpha", 20201));
        store.BackupTo(Bak);

        var kept = KeptCopies.SetAside(Bak);

        Assert.NotNull(kept);
        Assert.True(File.Exists(Bak));
        Assert.Equal(1, RecordsIn(Bak));
        Assert.Equal(1, RecordsIn(kept!));
    }

    [Fact]
    public void Moving_aside_takes_the_file_out_of_the_rotation_namespace()
    {
        // The startup path moves, and the difference is the entire fix. The
        // first version delegated to SetAside, which copies: the .bak.1 holding
        // the user's records stayed exactly where the rotation would overwrite
        // it, while the dialog said it would not be touched. Same promise,
        // same broken guarantee, one more layer in.
        var store = Open();
        store.Save(Record("alpha", 20211));
        store.BackupTo(Bak + ".1");

        var kept = KeptCopies.MoveAside(Bak + ".1");

        Assert.NotNull(kept);
        Assert.False(File.Exists(Bak + ".1"));
        Assert.Equal(1, RecordsIn(kept!));
        Assert.False(KeptCopies.Beside(Db).Contains(Bak + ".1"), "the list must not name this file");
    }

    [Fact]
    public void Sidecars_are_not_mistaken_for_copies_of_the_database()
    {
        // Beside globs on the backup name, so a -wal or -shm matched it. Moving
        // one aside under a .kept- name would separate it from the database it
        // belongs to for good, and it would be reported to the user as a copy
        // of their accounts, which it is not.
        var store = Open();
        store.Save(Record("alpha", 20221));
        store.BackupTo(Bak);
        WriteStaleSidecar(Bak + ".1-wal", 8192);
        WriteStaleSidecar(Bak + ".1-shm", 32768);

        var copies = KeptCopies.Beside(Db);

        Assert.False(copies.Contains(Bak + ".1-wal"), "the list must not name this file");
        Assert.False(copies.Contains(Bak + ".1-shm"), "the list must not name this file");
    }

    [Fact]
    public void A_rotation_never_overwrites_the_only_intact_generation()
    {
        // The same shape a third time, and this one was proven with a scratch
        // probe rather than argued about. Database gone, accounts.db.bak
        // corrupt, accounts.db.bak.1 holding three real accounts. The
        // record-count guard let the write through -- correctly, by its own
        // terms: the database the user had just added an account to was not
        // empty -- and the rotation then put the corrupt live backup straight
        // on top of the only readable copy.
        //
        // Counting records in the database being written is not enough. What
        // the two files on the receiving end actually contain decides whether
        // the rotation may run at all.
        var original = Open(Bak + ".1");
        for (uint i = 0; i < 3; i++) original.Save(Record("acct" + i, 20231 + i));
        original.Dispose();
        _open.Remove(original);

        File.WriteAllText(Bak, "this is not a database");

        var store = Open();
        store.Save(Record("added-by-user", 20239));

        var allowed = store.BackupToIfSafe(Bak, out var refused);

        // The write itself is fine: the live backup is worthless, so replacing
        // it costs nothing and leaves the user better off than before. What
        // must not happen is the rotation that would carry it onto the .1.
        Assert.True(allowed);
        Assert.Null(refused);
        Assert.Equal(1, RecordsIn(Bak));
        Assert.Equal(3, RecordsIn(Bak + ".1"));
    }

    [Fact]
    public void A_complete_staged_backup_is_never_staged_over()
    {
        // BackupTo ends in File.Move(staging, candidate, overwrite: true), and
        // that overwrite was the one unguarded write left in the store. A third
        // audit traced the loss through a single startup with a SUCCESS dialog
        // on screen: accounts.db.bak.new holding four records -- written, then
        // the process died before it could be installed -- accounts.db.bak
        // holding one, the primary gone. The restore succeeds from the
        // one-record backup, SAV says "Your accounts were restored", and the
        // refresh in that same startup stages straight over the four.
        //
        // The commit that introduced the .new protection argued, correctly,
        // that such a file is "either absent or a COMPLETE database holding the
        // NEWEST copy of the user's accounts". It then protected it on one
        // startup path only.
        var stranded = Open(Bak + ".new");
        for (uint i = 0; i < 4; i++) stranded.Save(Record("newest" + i, 20251 + i));
        stranded.Dispose();
        _open.Remove(stranded);

        var older = Open(Bak);
        older.Save(Record("older", 20259));
        older.Dispose();
        _open.Remove(older);

        var store = Open();
        store.Save(Record("current", 20260));

        Assert.True(store.BackupToIfSafe(Bak, out var refused));
        Assert.Null(refused);

        // The four records are still readable somewhere, under a name nothing
        // in SAV writes to.
        var kept = Directory.GetFiles(_dir, "accounts.db.bak.new.kept-*")
            .Where(path => AccountStore.IsIntactDatabase(path))
            .ToList();
        Assert.True(
            kept.Count() == 1,
            "expected exactly one entry in kept");
        Assert.Equal(4, RecordsIn(kept[0]));

        // And SAV can say so. The rescue renames a file the user may one day
        // need, into a name they have never seen; until this, nothing was
        // written anywhere, while the REFUSAL beside it was logged in detail.
        // So the one case SAV handled well was the one case it said nothing
        // about.
        var rescued = store.DrainRescued();
        Assert.True(
            rescued.Count() == 1,
            "expected exactly one entry in rescued");
        Assert.True(
            kept[0] == rescued[0],
            "the rescued file must be the one that was kept");

        // Draining is draining: the caller logs once per startup, and a store
        // that outlives the startup must not repeat it.
        Assert.True(
            !store.DrainRescued().Any(),
            "expected nothing in store.DrainRescued()");
    }

    [Fact]
    public void A_complete_staged_backup_counts_against_an_empty_database()
    {
        // The same file, through the record-count guard rather than the staging
        // overwrite. "best" compared the live backup and the rotated generation
        // and not the staging name, so an empty database was allowed to run a
        // backup that would destroy the newest copy there was.
        var stranded = Open(Bak + ".new");
        for (uint i = 0; i < 3; i++) stranded.Save(Record("stranded" + i, 20271 + i));
        stranded.Dispose();
        _open.Remove(stranded);

        var empty = Open();
        Assert.Equal(0, empty.Count());

        var allowed = empty.BackupToIfSafe(Bak, out var refused);

        Assert.False(allowed);
        Assert.NotNull(refused);
        Assert.Equal(3, RecordsIn(Bak + ".new"));
    }

    [Fact]
    public void A_staging_file_that_is_a_whole_database_is_not_simply_deleted()
    {
        // BackupTo's staging connection is closed before the File.Move, so a
        // process that dies in that window leaves a COMPLETE backup at
        // accounts.db.bak.tmp. KeptCopies.Beside filters .tmp out by name --
        // correctly, since a torn file is the thing that name is for -- so the
        // startup path never looks at it, and the only code that ever touched
        // it was the unguarded File.Delete at the top of the next BackupTo.
        //
        // Low severity: losing it needs the primary and the live backup gone
        // too. Closed anyway, because the check is one header read.
        var stranded = Open(Bak + ".tmp");
        for (uint i = 0; i < 5; i++) stranded.Save(Record("inflight" + i, 20281 + i));
        stranded.Dispose();
        _open.Remove(stranded);

        var store = Open();
        store.Save(Record("current", 20290));
        store.BackupTo(Bak);

        Assert.False(File.Exists(Bak + ".tmp"));

        var kept = Directory.GetFiles(_dir, "accounts.db.bak.tmp.kept-*")
            .Where(AccountStore.IsIntactDatabase)
            .ToList();
        Assert.True(
            kept.Count() == 1,
            "expected exactly one entry in kept");
        Assert.Equal(5, RecordsIn(kept[0]));

        // Reported, like the other rescue. This one matters more, not less:
        // KeptCopies.Beside filters .tmp out by name, so the startup path will
        // never offer this file to the user. The log line is the only trace
        // that it was ever there.
        var rescued = store.DrainRescued();
        Assert.True(
            rescued.Count() == 1,
            "expected exactly one entry in rescued");
        Assert.True(
            kept[0] == rescued[0],
            "the rescued file must be the one that was kept");
    }

    [Fact]
    public void A_name_clash_never_makes_setting_a_copy_aside_fail()
    {
        // The collision loop gave up at a thousand and returned a name that
        // already existed; SetAside then found both the copy and the move
        // refusing it, returned null, and the caller refused to start SAV --
        // over a name, with the user's data entirely intact.
        //
        // The timestamp is passed in rather than read from the clock, and that
        // is the whole reason this test is worth anything. The first version
        // built its thousand colliding names from its own DateTime.Now and
        // PASSED with the defect restored: writing a thousand files takes more
        // than a second, so the stamp the product computed never matched the
        // one the test had blocked, and the first candidate was free.
        const string stamp = "20261208-120000";

        var store = Open();
        store.Save(Record("alpha", 20301));
        store.BackupTo(Bak);

        File.WriteAllText($"{Bak}.kept-{stamp}", "taken");
        for (var n = 2; n < 1000; n++) File.WriteAllText($"{Bak}.kept-{stamp}-{n}", "taken");

        var name = KeptCopies.KeptName(Bak, stamp);

        Assert.False(File.Exists(name));
        Assert.StartsWith($"{Bak}.kept-{stamp}", name, StringComparison.Ordinal);
    }
}
