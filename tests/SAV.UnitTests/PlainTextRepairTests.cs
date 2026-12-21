using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;
using SAV.Core;
using SAV.Infrastructure;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// A version-2 database with a record sitting in it in PLAIN TEXT.
///
/// <para>This is not hypothetical. On 2026-12-16 a build from 7 December --
/// older than metadata protection -- was launched once against a real user's
/// encrypted database. It did not know the file was encrypted, so it wrote a
/// record the only way it knew: plaintext alias, and an <c>alias_key</c> that
/// is just the alias uppercased instead of an HMAC. The footer went on saying
/// "your names and notes are encrypted" over it.</para>
///
/// <para>The fixture here reproduces that with raw SQL rather than by
/// pretending: the file really is at the current schema version, really holds
/// ciphertext in its other rows, and really has one row written the old way.
/// A test over a store that was never encrypted cannot fail -- the same
/// mistake this project already made once with the scrubbing test.</para>
/// </summary>
public sealed class PlainTextRepairTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "sav-plainrepair-" + Guid.NewGuid().ToString("N"));

    private readonly List<AccountStore> _open = [];

    private string Path_(string name = "accounts.db") => System.IO.Path.Combine(_dir, name);

    private AccountStore Open()
    {
        Directory.CreateDirectory(_dir);
        var store = new AccountStore(Path_());
        _open.Add(store);
        return store;
    }

    private void Close(AccountStore store)
    {
        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();
    }

    private static AccountRecord Record(string alias, uint accountId, string? notes = null) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = $"login{accountId}",
        Notes = notes,
    };

    /// <summary>
    /// Every byte the database occupies, the sidecars included.
    ///
    /// <para>Scanning <c>accounts.db</c> alone is the exact mistake that made
    /// a plaintext value look absent when 103 KB of it was sitting in an
    /// uncheckpointed <c>-wal</c>. A write that has not been checkpointed is
    /// on disk and invisible to the main file.</para>
    /// </summary>
    private string AllBytesText()
    {
        var all = new StringBuilder();
        foreach (var name in new[] { "accounts.db", "accounts.db-wal", "accounts.db-shm" })
        {
            var path = Path_(name);
            if (!File.Exists(path)) continue;
            using var fs = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[fs.Length];
            fs.ReadExactly(buffer);
            all.Append(Encoding.UTF8.GetString(buffer));
        }
        return all.ToString();
    }

    /// <summary>
    /// Writes a row the way a build from before metadata protection did:
    /// alias in the clear, and <c>alias_key</c> as the uppercased alias.
    /// </summary>
    private void InsertRowTheOldWay(string alias, string? notes = null, string? aliasKey = null)
    {
        SqliteConnection.ClearAllPools();
        using var raw = new SqliteConnection($"Data Source={Path_()}");
        raw.Open();
        using var cmd = raw.CreateCommand();
        cmd.CommandText = """
            INSERT INTO accounts (id, steam_id64, account_name, alias, alias_key,
                                  notes, created, updated)
            VALUES ($id, NULL, NULL, $alias, $key, $notes, $now, $now)
            """;
        cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString());
        cmd.Parameters.AddWithValue("$alias", alias);
        cmd.Parameters.AddWithValue("$key", aliasKey ?? alias.ToUpperInvariant());
        cmd.Parameters.AddWithValue("$notes", (object?)notes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        foreach (var s in _open) s.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // --------------------------------------------------------- the control

    [Fact]
    public void The_fixture_really_does_put_the_plain_text_in_the_file()
    {
        // Without this the repair test below passes just as well if the
        // fixture never wrote anything readable in the first place.
        const string Plain = "Written By An Old Build";

        var store = Open();
        store.Save(Record("Encrypted One", 41001));
        Close(store);

        InsertRowTheOldWay(Plain);
        SqliteConnection.ClearAllPools();

        Assert.Contains(Plain, AllBytesText(), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------- the repair

    [Fact]
    public void A_record_an_old_build_left_in_the_clear_is_encrypted_when_the_file_is_opened()
    {
        const string Plain = "Written By An Old Build";
        const string Note = "and a note it left behind too";

        var first = Open();
        first.Save(Record("Encrypted One", 41002));
        Close(first);

        InsertRowTheOldWay(Plain, Note);

        // Opening is the whole trigger. No explicit repair call: a user who
        // launched the old build once must not have to know that happened.
        var reopened = Open();

        Assert.Equal(MetadataProtectionState.Protected, reopened.ProtectionState);

        // The record is still the user's, with its text intact. A repair that
        // encrypts the row into something unreadable is worse than the
        // plaintext it replaced.
        var aliases = new List<string>();
        foreach (var row in reopened.List()) aliases.Add(row.Alias);
        Assert.Contains(Plain, aliases);
        Assert.Contains("Encrypted One", aliases);
        Assert.All(reopened.List(), r => Assert.False(r.ProtectedFieldsUnreadable));

        Close(reopened);

        // And the bytes no longer hold it -- in the file OR in the log.
        var text = AllBytesText();
        Assert.DoesNotContain(Plain, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Note, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Plain.ToUpperInvariant(), text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_repaired_row_gets_a_real_index_key_not_the_upper_cased_alias()
    {
        const string Plain = "Indexed In The Clear";

        var first = Open();
        first.Save(Record("Encrypted One", 41003));
        Close(first);

        InsertRowTheOldWay(Plain);
        Close(Open());

        using var raw = new SqliteConnection($"Data Source={Path_()}");
        raw.Open();

        var keys = new List<string>();
        using (var cmd = raw.CreateCommand())
        {
            cmd.CommandText = "SELECT alias, alias_key FROM accounts";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                Assert.True(
                    MetadataProtection.IsProtected(reader.GetString(0)),
                    "no row should be left unprotected");
                keys.Add(reader.GetString(1));
            }
        }

        Assert.Equal(2, keys.Count);
        foreach (var key in keys)
        {
            Assert.Equal(64, key.Length);
            Assert.DoesNotContain("INDEXED", key, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void An_old_row_whose_alias_starts_with_an_upper_case_marker_is_still_repaired()
    {
        // SQLite's LIKE ignores ASCII case, so `alias LIKE 'dpapi1:%'` would
        // have called this ciphertext and skipped it. The marker test is
        // Ordinal for exactly this reason, and this pins it.
        const string Plain = "DPAPI1:not actually encrypted";

        var first = Open();
        first.Save(Record("Encrypted One", 41004));
        Close(first);

        InsertRowTheOldWay(Plain);

        var reopened = Open();
        var aliases = new List<string>();
        foreach (var row in reopened.List()) aliases.Add(row.Alias);
        Assert.Contains(Plain, aliases);
        Close(reopened);

        Assert.DoesNotContain("not actually encrypted", AllBytesText(), StringComparison.Ordinal);
    }

    // ------------------------------------- the log, with nobody checkpointing

    /// <summary>
    /// The case the real incident actually was.
    ///
    /// <para>Every other test here scans the bytes AFTER closing the store,
    /// and closing the last connection to a WAL database checkpoints and
    /// deletes the <c>-wal</c> by itself -- so those scans cannot tell a
    /// repair that removed the old frames from a close that did. The damage
    /// observed on 2026-12-16 was 103 KB of plaintext sitting in an
    /// uncheckpointed log while SAV held the file open, for hours.</para>
    ///
    /// <para>So this one holds a second connection open throughout, which
    /// keeps the log alive, and asserts against the log itself while the
    /// store is still running. <c>secure_delete</c> cannot help here: it
    /// zeroes space freed in a new page image and never rewrites a frame
    /// already written. Only the truncating checkpoint does.</para>
    /// </summary>
    [Fact]
    public void The_plain_text_is_taken_out_of_the_write_ahead_log_before_anything_is_closed()
    {
        const string Plain = "Left In The Log";

        var seeded = Open();
        seeded.Save(Record("Encrypted One", 41008));
        Close(seeded);

        // Held open from before the bad write until after the repair, so
        // nothing truncates the log behind the test's back.
        using var holder = HoldTheLog();

        InsertRowTheOldWay(Plain);

        // The control: it really is in the LOG, not merely somewhere.
        var logBefore = BytesOf("accounts.db-wal");
        Assert.Contains(Plain, logBefore, StringComparison.Ordinal);

        var store = new AccountStore(Path_());
        _open.Add(store);

        // Still open. Still holding. The frames must already be gone.
        Assert.DoesNotContain(Plain, BytesOf("accounts.db-wal"), StringComparison.Ordinal);
        Assert.DoesNotContain(Plain, BytesOf("accounts.db-shm"), StringComparison.Ordinal);

        // And the record survived being rescued.
        var aliases = new List<string>();
        foreach (var row in store.List()) aliases.Add(row.Alias);
        Assert.Contains(Plain, aliases);
    }

    /// <summary>
    /// The deterministic form of an intermittent failure in the test above.
    ///
    /// <para><c>PRAGMA wal_checkpoint(TRUNCATE)</c> reports being blocked in
    /// its result row (<c>busy = 1</c>), not as an error, and the store ran it
    /// through <c>ExecuteNonQuery</c>. A blocked checkpoint therefore counted
    /// as a scrub that WORKED: the owed note was cleared and the store reported
    /// <c>Protected</c> while the plaintext was still in the <c>-wal</c>. Under
    /// the full parallel suite something occasionally held the file for a
    /// moment and the test above saw the plaintext; here a reader holds a
    /// snapshot across the whole repair, so the checkpoint cannot finish.</para>
    /// </summary>
    [Fact]
    public void A_scrub_that_another_connection_blocks_is_reported_and_owed_not_counted_as_done()
    {
        const string Plain = "Pinned By A Reader";

        var seeded = Open();
        seeded.Save(Record("Encrypted Two", 41009));
        Close(seeded);

        using var holder = HoldTheLog();

        InsertRowTheOldWay(Plain);

        // A read transaction whose snapshot includes the plaintext frame. The
        // log cannot be reset underneath it, so the checkpoint stays busy.
        using var reader = new SqliteConnection($"Data Source={Path_()};Pooling=False");
        reader.Open();
        using (var begin = reader.CreateCommand())
        {
            begin.CommandText = "BEGIN DEFERRED";
            begin.ExecuteNonQuery();
            begin.CommandText = "SELECT COUNT(*) FROM accounts";
            begin.ExecuteScalar();
        }

        var store = new AccountStore(Path_());
        _open.Add(store);

        // The control: the fixture really did keep the plaintext in the log.
        Assert.Contains(Plain, BytesOf("accounts.db-wal"), StringComparison.Ordinal);

        // So the store must not claim the scrub happened.
        Assert.NotEqual(MetadataProtectionState.Protected, store.ProtectionState);
        Assert.Equal(MetadataProtectionState.ProtectedButOldTextMayRemain, store.ProtectionState);
        Assert.NotNull(store.ProtectionProblem);

        // The reader lets go; the owed scrub is retried on the next start and
        // the log is emptied while the store is still open.
        using (var end = reader.CreateCommand())
        {
            end.CommandText = "COMMIT";
            end.ExecuteNonQuery();
        }
        reader.Close();
        Close(store);

        var restarted = Open();
        Assert.Equal(MetadataProtectionState.Protected, restarted.ProtectionState);
        Assert.DoesNotContain(Plain, BytesOf("accounts.db-wal"), StringComparison.Ordinal);
        Assert.Contains(Plain, restarted.List().Select(r => r.Alias));
    }

    /// <summary>
    /// A connection that keeps the <c>-wal</c> on disk until it is disposed.
    ///
    /// <para>Opening is NOT enough, and that was the intermittent failure in
    /// the test above (3 in 15 full runs, always at its control, never at the
    /// security assertions). SQLite attaches a connection to the log only on
    /// its first read; before that it holds no lock, so when the fixture's
    /// pooled insert connection was really closed -- by ANY test class in the
    /// process calling <c>SqliteConnection.ClearAllPools()</c>, which several
    /// do, in parallel -- SQLite saw the last user of the log leaving,
    /// checkpointed it and deleted it. The plaintext moved into the main file
    /// and the control "it really is in the LOG" failed. Measured with a
    /// probe: a non-reading holder lost the log to one <c>ClearAllPools</c>,
    /// a reading one kept it. Unpooled so no pool clearing can touch it.</para>
    /// </summary>
    private SqliteConnection HoldTheLog()
    {
        var holder = new SqliteConnection($"Data Source={Path_()};Pooling=False");
        holder.Open();
        using var read = holder.CreateCommand();
        read.CommandText = "SELECT COUNT(*) FROM accounts";
        read.ExecuteScalar();
        return holder;
    }

    private string BytesOf(string name)
    {
        var path = Path_(name);
        if (!File.Exists(path)) return string.Empty;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[fs.Length];
        fs.ReadExactly(buffer);
        return Encoding.UTF8.GetString(buffer);
    }

    // ------------------------------------------------------- the collision

    [Fact]
    public void A_name_that_already_belongs_to_an_encrypted_record_is_left_whole_and_reported()
    {
        // The old build checked uniqueness against PLAINTEXT keys, so it
        // could happily store a name that an encrypted row already owns.
        // Recomputing this row's HMAC collides on ux_accounts_alias_key.
        const string Shared = "Main Account";

        var first = Open();
        first.Save(Record(Shared, 41005));
        Close(first);

        InsertRowTheOldWay(Shared);

        var reopened = Open();

        // The record is NOT dropped and NOT emptied. A readable alias in the
        // clear is a smaller harm than a deleted account.
        Assert.Equal(2, reopened.List().Count);
        Assert.All(reopened.List(), r => Assert.Equal(Shared, r.Alias));

        // And the footer must stop claiming protection while it is true.
        Assert.Equal(
            MetadataProtectionState.SomeRecordsStillPlainText,
            reopened.ProtectionState);
        Assert.NotNull(reopened.ProtectionProblem);

        Close(reopened);
    }

    [Fact]
    public void One_row_that_cannot_be_repaired_does_not_cost_the_others_their_repair()
    {
        // The mixed case, which is the realistic one: an old build that wrote
        // two records wrote them both the old way, and only one of them
        // happens to collide. A single transaction around the whole pass
        // would throw away the good repair along with the bad one.
        const string Shared = "Main Account";
        const string Repairable = "Nobody Else Owns This";

        var first = Open();
        first.Save(Record(Shared, 41009));
        Close(first);

        InsertRowTheOldWay(Shared);
        InsertRowTheOldWay(Repairable, "a note on the repairable one");

        var reopened = Open();

        // All three records are present and whole. Nothing was dropped to
        // make the encryption claim come out tidier.
        Assert.Equal(3, reopened.List().Count);

        // The repairable one really was repaired.
        Assert.Equal(
            MetadataProtectionState.SomeRecordsStillPlainText,
            reopened.ProtectionState);

        // And the reason is there to be shown. ProtectionProblem is the
        // footer's TOOLTIP: setting it before the scrub left this null,
        // because a successful ScrubFreeSpace clears it -- a state with no
        // explanation behind it, which is the shape of several defects in
        // this project already.
        Assert.NotNull(reopened.ProtectionProblem);
        Assert.Contains("plain text", reopened.ProtectionProblem!, StringComparison.Ordinal);

        Close(reopened);

        // The repairable row's text is gone from the file; the collider's is
        // not, and saying so is the honest half of this.
        var text = AllBytesText();
        Assert.DoesNotContain(Repairable, text, StringComparison.Ordinal);
        Assert.DoesNotContain("a note on the repairable one", text, StringComparison.Ordinal);
        Assert.Contains(Shared, text, StringComparison.Ordinal);
    }

    [Fact]
    public void Renaming_the_row_whose_name_was_taken_clears_the_warning_without_a_restart()
    {
        // The count is taken when the file opens, and the only thing the user
        // can do about it happens later. Without a recount the footer went on
        // saying "Partly unprotected" over a file that was by then fully
        // encrypted, until the app was restarted.
        const string Shared = "Main Account";

        var first = Open();
        first.Save(Record(Shared, 41010));
        Close(first);

        InsertRowTheOldWay(Shared);

        var reopened = Open();
        Assert.Equal(
            MetadataProtectionState.SomeRecordsStillPlainText,
            reopened.ProtectionState);

        // The user renames the record whose name was already taken.
        // The raw-inserted row is the one with no Steam identity, exactly as
        // the old build left it.
        AccountRecord? stuck = null;
        foreach (var row in reopened.List())
            if (row.Identity is null) stuck = row;
        Assert.NotNull(stuck);

        reopened.Save(stuck! with { Alias = "A Name Of Its Own" });

        Assert.Equal(MetadataProtectionState.Protected, reopened.ProtectionState);
        Assert.Null(reopened.ProtectionProblem);
        Close(reopened);
    }

    // ------------------------------------------------------- what it costs

    [Fact]
    public void The_scan_does_not_put_a_full_table_read_on_the_startup_path_twice()
    {
        // This runs on open, on the UI thread, for every launch -- and this
        // project has already frozen startup for over a minute by putting an
        // unbounded statement there. The scan reads three TEXT columns and
        // decrypts NOTHING, which is what keeps it off the per-record DPAPI
        // cost that makes List() linear. Measured rather than assumed.
        var records = new List<AccountRecord>();
        for (var i = 0; i < 2_000; i++)
            records.Add(Record($"account {i:D5}", (uint)(42_000 + i)));

        var seeded = Open();
        seeded.SaveMany(records);
        Close(seeded);

        var open = System.Diagnostics.Stopwatch.StartNew();
        var store = Open();
        open.Stop();

        Assert.Equal(MetadataProtectionState.Protected, store.ProtectionState);
        Assert.Equal(2_000, store.Count());

        // Generous on purpose: this is a regression bound, not a benchmark.
        // A full-table DECRYPT of 2,000 records would be some seconds.
        Assert.True(
            open.ElapsedMilliseconds < 1_000,
            $"opening a healthy 2,000-record file took {open.ElapsedMilliseconds} ms");

        Close(store);
    }

    [Fact]
    public void A_healthy_database_is_not_reported_as_partly_unprotected()
    {
        var store = Open();
        store.Save(Record("One", 41006));
        store.Save(Record("Two", 41007, notes: "a note"));
        Close(store);

        var reopened = Open();
        Assert.Equal(MetadataProtectionState.Protected, reopened.ProtectionState);
        Assert.Null(reopened.ProtectionProblem);
        Close(reopened);
    }
}
