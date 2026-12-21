using System.Text;
using Microsoft.Data.Sqlite;
using SAV.Core;
using SAV.Infrastructure;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// When is it true that the old plain text is gone from the FILE?
///
/// <para>An independent pre-release review of 1.0.3 found two ways the answer
/// was claimed too early. In WAL mode a VACUUM writes the rebuilt pages to the
/// <c>-wal</c>, so until a further checkpoint the main file still holds every
/// freed plain-text page (F1). And the note that a scrub is owed was written
/// only when a scrub FAILED, so a process that died between encrypting the
/// rows and scrubbing left nothing for the next start to act on (F2).</para>
///
/// <para>Every scan here runs while the store is still open and a second
/// connection holds the log. Closing the last connection checkpoints by
/// itself, which is why the older scrub test, which scans after closing,
/// stayed green over F1.</para>
/// </summary>
public sealed class ScrubCompletionTests : IDisposable
{
    private const string Marker = "FREED-PLAIN-TEXT-";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sav-scrub-" + Guid.NewGuid().ToString("N"));
    private readonly List<IDisposable> _open = [];

    public ScrubCompletionTests() => Directory.CreateDirectory(_dir);

    private string Db => Path.Combine(_dir, "accounts.db");

    public void Dispose()
    {
        foreach (var d in _open) d.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static AccountRecord Record(string alias, uint accountId) => new()
    {
        Id = Guid.NewGuid(), Alias = alias, Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = $"login{accountId}", Notes = "note of " + alias,
    };

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static SqliteConnection Raw(string db)
    {
        var c = new SqliteConnection($"Data Source={db};Pooling=False");
        c.Open();
        return c;
    }

    /// <summary>
    /// Leaves many freed pages of plain text in the main file, the way a build
    /// from before <c>secure_delete</c> did: large rows, deleted.
    /// </summary>
    private void FreePlainTextPages()
    {
        using (var raw = Raw(Db))
        {
            Exec(raw, "PRAGMA secure_delete=OFF");
            for (var i = 0; i < 60; i++)
                Exec(raw, $"""
                    INSERT INTO accounts(id, alias, alias_key, notes, created, updated)
                    VALUES ('{Guid.NewGuid()}', 'x{i}', 'FREED{i}', '{Marker}{new string('Z', 2500)}',
                            '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00')
                    """);
            Exec(raw, "DELETE FROM accounts WHERE alias_key LIKE 'FREED%'");
        }
        SqliteConnection.ClearAllPools();

        // The control: without this the tests below would prove nothing.
        Assert.True(Count(Db, Marker) >= 20, $"fixture holds only {Count(Db, Marker)} freed markers");
    }

    private void SeedUnprotected(params AccountRecord[] records)
    {
        using (var store = new AccountStore(Db, new NoProtection()))
        {
            Assert.Equal(1, store.SchemaVersion());
            foreach (var r in records) store.Save(r);
        }
        SqliteConnection.ClearAllPools();
    }

    private void SeedProtected(params AccountRecord[] records)
    {
        using (var store = new AccountStore(Db))
            foreach (var r in records) store.Save(r);
        SqliteConnection.ClearAllPools();
    }

    private static int Count(string path, string needle)
    {
        if (!File.Exists(path)) return 0;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[fs.Length];
        fs.ReadExactly(bytes);
        var text = Encoding.Latin1.GetString(bytes);
        int n = 0, i = 0;
        while ((i = text.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { n++; i += needle.Length; }
        return n;
    }

    private static int CountAll(string db, string needle) =>
        Count(db, needle) + Count(db + "-wal", needle) + Count(db + "-shm", needle);

    /// <summary>A second, reading, unpooled connection, so nothing can close the log for us.</summary>
    private SqliteConnection HoldTheLog()
    {
        var c = Raw(Db);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM accounts";
        cmd.ExecuteScalar();
        _open.Add(c);
        return c;
    }

    private AccountStore Open(Action<AccountStore.ScrubStep>? onStep = null, string? db = null)
    {
        var s = new AccountStore(db ?? Db, null, onStep);
        _open.Add(s);
        return s;
    }

    /// <summary>What a killed process leaves: the file and its log, exactly as they are now.</summary>
    private string SnapshotAsIfKilled()
    {
        var to = Path.Combine(_dir, "killed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(to);
        foreach (var name in new[] { "accounts.db", "accounts.db-wal" })
        {
            var from = Path.Combine(_dir, name);
            if (!File.Exists(from)) continue;
            using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var dst = File.Create(Path.Combine(to, name));
            src.CopyTo(dst);
        }
        return Path.Combine(to, "accounts.db");
    }

    // ------------------------------------------------------------------- F1

    [Fact]
    public void The_freed_plain_text_is_out_of_the_main_file_while_the_store_is_still_open()
    {
        SeedUnprotected(Record("Kept", 51001));
        FreePlainTextPages();
        HoldTheLog();

        var store = Open();

        Assert.Equal(0, CountAll(Db, Marker));
        Assert.Equal(MetadataProtectionState.Protected, store.ProtectionState);
        var kept = Assert.Single(store.List());
        Assert.Equal("Kept", kept.Alias);
        Assert.Equal("note of Kept", kept.Notes);
    }

    [Fact]
    public void A_final_checkpoint_that_is_blocked_is_reported_and_owed_not_counted_as_done()
    {
        SeedUnprotected(Record("Kept", 51002));
        FreePlainTextPages();
        var reader = HoldTheLog();

        // The reader's snapshot starts after the log was emptied and before the
        // file is rewritten, so ONLY the final checkpoint can be blocked.
        var store = Open(step =>
        {
            if (step != AccountStore.ScrubStep.BeforeRewrite) return;
            Exec(reader, "BEGIN DEFERRED");
            using var cmd = reader.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM accounts";
            cmd.ExecuteScalar();
        });

        Assert.True(Count(Db, Marker) > 0, "the fixture did not block the checkpoint");
        Assert.Equal(MetadataProtectionState.ProtectedButOldTextMayRemain, store.ProtectionState);
        Assert.NotNull(store.ProtectionProblem);

        // Once the reader lets go, the next start finishes the job.
        Exec(reader, "COMMIT");
        store.Dispose();
        var restarted = Open();
        Assert.Equal(0, CountAll(Db, Marker));
        Assert.Equal(MetadataProtectionState.Protected, restarted.ProtectionState);
        Assert.Null(restarted.ProtectionProblem);
        Assert.Equal("Kept", Assert.Single(restarted.List()).Alias);
    }

    [Fact]
    public void A_database_an_earlier_build_already_called_protected_is_scrubbed_once()
    {
        // 1.0.2 and earlier could stop between encrypting and scrubbing and
        // leave no note. Nothing in such a file says so, so a file that has
        // never recorded a complete scrub gets one.
        SeedProtected(Record("Kept", 51003));
        FreePlainTextPages();
        using (var raw = Raw(Db)) Exec(raw, "DELETE FROM secrets WHERE name LIKE 'scrub-%'");
        HoldTheLog();

        var scrubs = 0;
        var store = Open(s => { if (s == AccountStore.ScrubStep.Starting) scrubs++; });
        Assert.Equal(0, CountAll(Db, Marker));
        Assert.Equal(MetadataProtectionState.Protected, store.ProtectionState);
        Assert.Equal("Kept", Assert.Single(store.List()).Alias);
        Assert.Equal(1, scrubs);

        // Once: an ordinary later start does not rewrite the file again.
        store.Dispose();
        Open(s => { if (s == AccountStore.ScrubStep.Starting) scrubs++; });
        Assert.Equal(1, scrubs);
    }

    [Fact]
    public void A_database_that_was_never_encrypted_is_not_scrubbed_and_not_said_to_be()
    {
        // Encryption is unavailable, so the text in this file is the live text.
        // Rewriting it at every start would cost time and prove nothing.
        SeedUnprotected(Record("Kept", 51010));
        for (var start = 0; start < 2; start++)
        {
            var scrubs = 0;
            using var store = new AccountStore(Db, new NoProtection(), _ => scrubs++);
            Assert.Equal(0, scrubs);
            Assert.NotEqual(MetadataProtectionState.ProtectedButOldTextMayRemain, store.ProtectionState);
            Assert.NotEqual(MetadataProtectionState.Protected, store.ProtectionState);
            Assert.Equal("Kept", Assert.Single(store.List()).Alias);
        }
    }

    // ------------------------------------------------------------------- F2

    [Fact]
    public void A_process_killed_between_the_migration_and_the_scrub_still_scrubs_on_the_next_start()
    {
        SeedUnprotected(Record("Kept", 51004));
        FreePlainTextPages();

        string? killed = null;
        Open(s => { if (s == AccountStore.ScrubStep.Starting) killed ??= SnapshotAsIfKilled(); });

        AssertRecovers(killed!, "Kept");
    }

    [Fact]
    public void A_process_killed_between_a_repair_and_the_scrub_still_scrubs_on_the_next_start()
    {
        SeedProtected(Record("Kept", 51005));
        FreePlainTextPages();
        using (var raw = Raw(Db))
            Exec(raw, $"""
                INSERT INTO accounts(id, alias, alias_key, created, updated)
                VALUES ('{Guid.NewGuid()}', 'Written By An Old Build', 'WRITTEN BY AN OLD BUILD',
                        '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00')
                """);

        string? killed = null;
        Open(s => { if (s == AccountStore.ScrubStep.Starting) killed ??= SnapshotAsIfKilled(); });

        AssertRecovers(killed!, "Kept", "Written By An Old Build");
    }

    [Fact]
    public void A_process_killed_after_starting_again_still_scrubs_on_the_next_start()
    {
        SeedProtected(Record("Kept", 51006));
        FreePlainTextPages();
        using (var raw = Raw(Db)) Exec(raw, "UPDATE secrets SET value = X'00' WHERE name = 'alias-index-key-v1'");
        SqliteConnection.ClearAllPools();

        string? killed = null;
        var store = Open(s => { if (s == AccountStore.ScrubStep.Starting) killed ??= SnapshotAsIfKilled(); });
        store.StartAgainOnThisMachine(Path.Combine(_dir, "before.db"));

        AssertRecovers(killed!, "Kept");
    }

    private void AssertRecovers(string killed, params string[] aliases)
    {
        // The controls: the rows were already encrypted and committed, and the
        // freed plain text was still there.
        Assert.True(CountAll(killed, Marker) > 0, "nothing was left to scrub");
        using (var raw = Raw(killed))
        {
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "SELECT MAX(version) FROM schema_version";
            Assert.Equal(2L, cmd.ExecuteScalar());
        }

        var hold = Raw(killed);
        _open.Add(hold);
        using (var read = hold.CreateCommand())
        {
            read.CommandText = "SELECT COUNT(*) FROM accounts";
            read.ExecuteScalar();
        }

        var restarted = Open(db: killed);
        Assert.Equal(0, CountAll(killed, Marker));
        Assert.Equal(MetadataProtectionState.Protected, restarted.ProtectionState);
        Assert.Equal(aliases.Order(), restarted.List().Select(r => r.Alias).Order());
    }

    [Fact]
    public void The_owed_scrub_is_recorded_in_the_same_transaction_as_the_encrypted_rows()
    {
        // The property itself, apart from the one-time scrub that also covers
        // it: at the instant the rows are committed, the note is there.
        SeedUnprotected(Record("Kept", 51007));
        long owed = -1;
        Open(s =>
        {
            if (s != AccountStore.ScrubStep.Starting || owed >= 0) return;
            using var raw = Raw(Db);
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM secrets WHERE name = 'scrub-owed-v1'";
            owed = (long)cmd.ExecuteScalar()!;
        });
        Assert.Equal(1, owed);
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("link")]
    [InlineData("merge")]
    [InlineData("delete")]
    [InlineData("delete unlinked")]
    public void Dealing_with_the_last_plain_text_record_by_hand_also_empties_the_log(string how)
    {
        // The row that could not be repaired at start is encrypted or removed
        // later, by the user. Each of those displaces plain text too.
        SeedProtected(Record("Main Account", 51008));
        using (var raw = Raw(Db))
            Exec(raw, $"""
                INSERT INTO accounts(id, alias, alias_key, notes, created, updated)
                VALUES ('{Guid.NewGuid()}', 'Main Account', 'MAIN ACCOUNT', '{Marker}',
                        '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00')
                """);
        HoldTheLog();

        var store = Open();
        Assert.Equal(MetadataProtectionState.SomeRecordsStillPlainText, store.ProtectionState);
        Assert.True(CountAll(Db, Marker) > 0);

        var stuck = store.List().Single(r => r.Identity is null);
        var own = stuck with { Alias = "A Name Of Its Own" };
        switch (how)
        {
            case "rename": store.Save(own); break;
            case "link": store.LinkRecord(own with { Identity = SteamIdentity.FromAccountId(51009), AccountName = "login51009" }); break;
            case "merge": store.MergeRecords(store.List().Single(r => r.Identity is not null), stuck.Id); break;
            case "delete": Assert.True(store.Delete(stuck.Id)); break;
            case "delete unlinked": Assert.True(store.DeleteUnlinked(stuck.Id)); break;
        }

        Assert.Equal(0, CountAll(Db, Marker));
        Assert.Equal(MetadataProtectionState.Protected, store.ProtectionState);
        Assert.Null(store.ProtectionProblem);
        var kept = how is "rename" or "link";
        Assert.Equal(kept ? 2 : 1, store.List().Count);
        if (kept) Assert.Contains(store.List(), r => r.Alias == "A Name Of Its Own" && r.Notes == Marker);
    }

    private sealed class NoProtection : IDataProtector
    {
        public byte[] Protect(byte[] plaintext) => throw new System.Security.Cryptography.CryptographicException("off");
        public byte[] Unprotect(byte[] ciphertext) => throw new System.Security.Cryptography.CryptographicException("off");
    }
}
