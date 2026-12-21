using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using SAV.Core;
using SAV.Infrastructure;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// DPAPI protection of the metadata SAV owns: the alias, group and notes the
/// user typed. Steam's own account names and ids are deliberately left in the
/// clear and that is asserted here too, because the reason is easy to forget
/// and "encrypt everything" looks more thorough than it is.
/// </summary>
public sealed class MetadataProtectionTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "sav-dpapi-" + Guid.NewGuid().ToString("N"));

    private readonly List<AccountStore> _open = [];

    private string Path_(string name = "accounts.db") => System.IO.Path.Combine(_dir, name);

    private AccountStore Open(IDataProtector? protector = null, string name = "accounts.db")
    {
        Directory.CreateDirectory(_dir);
        var store = new AccountStore(Path_(name), protector);
        _open.Add(store);
        return store;
    }

    private static AccountRecord Record(
        string alias, uint accountId, string? group = null, string? notes = null) => new()
    {
        Id = Guid.NewGuid(),
        Alias = alias,
        Identity = SteamIdentity.FromAccountId(accountId),
        AccountName = $"login{accountId}",
        Group = group,
        Notes = notes,
    };

    public void Dispose()
    {
        foreach (var s in _open) s.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ------------------------------------------------- the anti-no-op test

    [Fact]
    public void The_file_on_disk_does_not_contain_the_alias_the_group_or_the_notes()
    {
        // Without this, every other test here passes just as well if Protect
        // returns its input unchanged. It uses the REAL DPAPI, not a double,
        // because what is being asserted is that the bytes actually reaching
        // the disk are not the user's words.
        var store = Open();
        store.Save(Record("the user's main account", 31001,
            group: "Household", notes: "the one with the library on it"));
        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();

        var bytes = File.ReadAllBytes(Path_());
        var text = Encoding.UTF8.GetString(bytes);
        var utf16 = Encoding.Unicode.GetString(bytes);

        foreach (var secret in new[]
                 { "the user's main account", "Household", "the one with the library on it" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secret, utf16, StringComparison.OrdinalIgnoreCase);
        }

        // And the control: Steam's own account name IS still in the clear, on
        // purpose. Steam keeps it unencrypted in loginusers.vdf beside this
        // file, so hiding SAV's copy would protect nothing and claim
        // something. If this line ever has to change, change the security
        // documentation in the same commit.
        Assert.Contains("login31001", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_alias_indexes_differently_in_two_databases()
    {
        // The property the HMAC exists for, and the one the suite could not
        // see: with an UNKEYED digest, or a key of zeroes, every test here
        // still passed. Either makes alias_key a global precomputable hash
        // of the uppercased alias, so "Main account" falls to a dictionary
        // in seconds -- the exact attack the design cites as the reason not
        // to use a plain hash.
        const string Same = "Main account";

        string IndexIn(string file)
        {
            var store = Open(name: file);
            store.Save(Record(Same, 31500));
            store.Dispose();
            _open.Remove(store);
            SqliteConnection.ClearAllPools();

            using var raw = new SqliteConnection($"Data Source={Path_(file)}");
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "SELECT alias_key FROM accounts";
            var key = (string)cmd.ExecuteScalar()!;
            SqliteConnection.ClearAllPools();
            return key;
        }

        var first = IndexIn("one.db");
        var second = IndexIn("two.db");

        Assert.NotEqual(first, second);

        // And neither is the alias, nor an unkeyed digest of it.
        foreach (var index in new[] { first, second })
        {
            Assert.DoesNotContain("MAIN ACCOUNT", index, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual(
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    Encoding.UTF8.GetBytes(AccountRecord.AliasKeyFor(Same)))),
                index);
        }
    }

    [Fact]
    public void The_alias_index_does_not_give_the_alias_back()
    {
        // alias_key used to be the alias uppercased, and it carries a UNIQUE
        // index. Encrypting the alias while leaving that key in place would
        // have protected nothing at all.
        var store = Open();
        store.Save(Record("Reversible?", 31002));
        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();

        var text = Encoding.UTF8.GetString(File.ReadAllBytes(Path_()));
        Assert.DoesNotContain("REVERSIBLE?", text, StringComparison.OrdinalIgnoreCase);
    }

    // ----------------------------------------------------------- round trip

    [Fact]
    public void Everything_the_user_typed_comes_back_after_a_restart()
    {
        var store = Open();
        var id = Guid.NewGuid();
        store.Save(new AccountRecord
        {
            Id = id,
            Alias = "My Main",
            Identity = SteamIdentity.FromAccountId(31010),
            AccountName = "login31010",
            Group = "Primary",
            Notes = "line one\nline two",
            Color = "#2F8FF0",
            Favorite = true,
        });
        store.Dispose();
        _open.Remove(store);

        // A new process would do exactly this.
        var reopened = Open();
        var back = reopened.Get(id)!;

        Assert.Equal("My Main", back.Alias);
        Assert.Equal("Primary", back.Group);
        Assert.Equal("line one\nline two", back.Notes);
        Assert.Equal("#2F8FF0", back.Color);
        Assert.True(back.Favorite);
        Assert.False(back.ProtectedFieldsUnreadable);
        Assert.Equal(0, reopened.UnreadableRows);
    }

    [Fact]
    public void Two_accounts_still_cannot_share_an_alias()
    {
        // The unique index has to keep working through an HMAC.
        var store = Open();
        store.Save(Record("Shared", 31020));

        Assert.Throws<DuplicateAliasException>(() => store.Save(Record("Shared", 31021)));
        Assert.Throws<DuplicateAliasException>(() => store.Save(Record("SHARED", 31022)));
        Assert.Equal(1, store.Count());
    }

    [Fact]
    public void The_list_is_still_ordered_by_alias_not_by_ciphertext()
    {
        // SQL used to sort on the alias column. With that column holding
        // base64, an ORDER BY there is an arbitrary order that looks like a
        // real one, so the sort moved into memory after decryption.
        var store = Open();
        store.Save(Record("Charlie", 31030));
        store.Save(Record("alpha", 31031));
        store.Save(Record("Bravo", 31032));

        Assert.Equal(["alpha", "Bravo", "Charlie"], store.List().Select(r => r.Alias));
    }

    // ------------------------------------------------------------ migration

    [Fact]
    public void A_version_one_database_migrates_and_keeps_every_field()
    {
        var plain = Open(new NoProtection());
        var ids = new List<Guid>();
        foreach (var (alias, group, notes) in new[]
                 {
                     ("First", "A", "note one"),
                     ("Second", (string?)null, (string?)null),
                     ("Third", "B", "note three"),
                 })
        {
            var r = Record(alias, (uint)(31040 + ids.Count), group, notes);
            ids.Add(r.Id);
            plain.Save(r);
        }

        Assert.Equal(1, plain.SchemaVersion());
        plain.Dispose();
        _open.Remove(plain);

        // Reopened by a build that protects. The migration runs here.
        var protectedStore = Open();

        Assert.Equal(2, protectedStore.SchemaVersion());
        Assert.True(protectedStore.MetadataProtected);
        Assert.Null(protectedStore.ProtectionProblem);

        var rows = protectedStore.List();
        Assert.Equal(3, rows.Count);
        Assert.Equal(["First", "Second", "Third"], rows.Select(r => r.Alias).Order());
        Assert.Equal("A", rows.Single(r => r.Alias == "First").Group);
        Assert.Equal("note three", rows.Single(r => r.Alias == "Third").Notes);
        Assert.Null(rows.Single(r => r.Alias == "Second").Group);
        Assert.All(rows, r => Assert.False(r.ProtectedFieldsUnreadable));
    }

    [Fact]
    public void An_interrupted_migration_leaves_the_database_exactly_as_it_was()
    {
        // The requirement is a transactional migration. Protection fails part
        // way through, so the transaction rolls back: the file stays at
        // version 1 with every alias in plaintext and nothing half-written.
        var plain = Open(new NoProtection());
        plain.Save(Record("One", 31050, "G", "n1"));
        plain.Save(Record("Two", 31051, "G", "n2"));
        plain.Save(Record("Three", 31052, "G", "n3"));
        plain.Dispose();
        _open.Remove(plain);

        // FailProtectAfter must be high enough that a row has actually been
        // WRITTEN before the throw, or the rollback is vacuous. At 2 the
        // calls were: key, row 1 alias, row 1 group -- and all the
        // parameters are bound before ExecuteNonQuery, so no UPDATE had ever
        // run and removing the transaction entirely left this green. At 4,
        // row 1 is committed to the statement and row 2 throws.
        var breaker = new ScriptedProtector { FailProtectAfter = 4 };
        var store = Open(breaker);

        Assert.Equal(1, store.SchemaVersion());
        Assert.False(store.MetadataProtected);
        Assert.NotNull(store.ProtectionProblem);

        // Every record still there, still readable, still plaintext -- and
        // crucially NOT ONE of them encrypted, which is what the rollback
        // has to guarantee once a row really has been written.
        var rows = store.List();
        Assert.Equal(3, rows.Count);
        Assert.Equal(["One", "Three", "Two"], rows.Select(r => r.Alias).Order());
        Assert.All(rows, r => Assert.False(r.ProtectedFieldsUnreadable));

        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "SELECT alias FROM accounts";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                Assert.False(MetadataProtection.IsProtected(reader.GetString(0)));
        }

        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();

        var text = Encoding.UTF8.GetString(File.ReadAllBytes(Path_()));
        Assert.Contains("One", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_second_open_does_not_migrate_again()
    {
        var plain = Open(new NoProtection());
        plain.Save(Record("Once", 31060));
        plain.Dispose();
        _open.Remove(plain);

        var first = Open();
        Assert.Equal(2, first.SchemaVersion());
        first.Dispose();
        _open.Remove(first);

        var second = Open();
        Assert.Equal(2, second.SchemaVersion());
        Assert.Equal("Once", second.List().Single().Alias);
    }

    // --------------------------------------------- failure, and what it costs

    [Fact]
    public void A_record_whose_fields_cannot_be_read_is_still_returned_whole()
    {
        // The database moves to another Windows user. The requirement is
        // explicit: never silently replace unreadable encrypted data with
        // empty records.
        var mine = Open(new UserScopedProtector());
        var id = Guid.NewGuid();
        mine.Save(new AccountRecord
        {
            Id = id,
            Alias = "Private name",
            Identity = SteamIdentity.FromAccountId(31070),
            AccountName = "login31070",
            Group = "Secret group",
            Notes = "secret note",
            Favorite = true,
            Archived = true,
        });
        mine.Dispose();
        _open.Remove(mine);

        var theirs = Open(new UserScopedProtector { Who = 2 });
        var row = theirs.List().Single();

        Assert.True(row.ProtectedFieldsUnreadable);
        Assert.Equal(id, row.Id);
        Assert.Equal("login31070", row.AccountName);       // Steam's, still there
        Assert.Equal(31070u, row.Identity!.Value.AccountId);
        Assert.True(row.Favorite);
        Assert.True(row.Archived);

        // The alias is a label so the interface has something to show. It is
        // NOT the user's alias, and the user's alias is not gone.
        Assert.NotEqual("Private name", row.Alias);
        Assert.False(string.IsNullOrWhiteSpace(row.Alias));
        Assert.Null(row.Group);
        Assert.Null(row.Notes);

        Assert.NotNull(theirs.ProtectionProblem);
        Assert.False(theirs.MetadataProtected);
    }

    [Fact]
    public void Saving_a_record_that_could_not_be_read_is_refused()
    {
        // Without this the placeholder above would be written back over the
        // ciphertext on the very next edit, and the real alias would be gone
        // for good.
        var mine = Open(new UserScopedProtector());
        mine.Save(Record("Keep me", 31080, "Group", "Note"));
        mine.Dispose();
        _open.Remove(mine);

        var theirs = Open(new UserScopedProtector { Who = 2 });
        var row = theirs.List().Single();

        // ProtectionUnavailableException, not the per-record one: when the
        // whole database's key will not open, nothing can be saved at all,
        // and that is the more accurate thing to say. The per-record refusal
        // is still live for a damaged row in a database whose key is fine --
        // see Tampered_ciphertext_does_not_empty_the_record.
        Assert.Throws<ProtectionUnavailableException>(() => theirs.Save(row));
        Assert.Throws<ProtectionUnavailableException>(
            () => theirs.Save(row with { Favorite = true }));
        Assert.Throws<ProtectionUnavailableException>(() => theirs.SaveMany([row]));

        theirs.Dispose();
        _open.Remove(theirs);

        // Back as the original user: everything is exactly as it was.
        var back = Open(new UserScopedProtector()).List().Single();
        Assert.Equal("Keep me", back.Alias);
        Assert.Equal("Group", back.Group);
        Assert.Equal("Note", back.Note_OrNull());
    }

    [Fact]
    public void Neither_refusal_message_can_carry_a_label_into_a_log()
    {
        // Both of the store's refusals are shown to the user and may reach
        // errors.log. Neither may quote what the user typed. The alias is
        // available on a property for the dialog, and nothing logs properties.
        var unreadable = new ProtectedDataUnreadableException();
        var duplicate = new DuplicateAliasException("A Very Private Label");

        foreach (var text in new[]
                 {
                     unreadable.Message, unreadable.ToString(),
                     duplicate.Message, duplicate.ToString(),
                 })
        {
            Assert.DoesNotContain("A Very Private Label", text, StringComparison.Ordinal);
        }

        Assert.Equal("A Very Private Label", duplicate.Alias);
    }

    [Fact]
    public void A_database_that_cannot_be_protected_still_opens_and_still_works()
    {
        // Failed encryption. Refusing to open would lock the user out of
        // their own records over a feature that is meant to protect them.
        var store = Open(new ScriptedProtector { FailProtectAfter = 0 });

        Assert.NotNull(store.ProtectionProblem);
        Assert.False(store.MetadataProtected);

        store.Save(Record("Still works", 31090, "G", "N"));
        Assert.Equal("Still works", store.List().Single().Alias);
        Assert.Equal(1, store.SchemaVersion());
    }

    [Fact]
    public void Tampered_ciphertext_does_not_empty_the_record()
    {
        // Database corruption, in the one place encryption adds a new way to
        // be corrupt: the blob itself.
        var store = Open(new UserScopedProtector());
        store.Save(Record("Original", 31100, "G", "N"));
        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();

        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "UPDATE accounts SET alias = 'dpapi1:!!!not base64!!!'";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var reopened = Open(new UserScopedProtector());
        var row = reopened.List().Single();

        Assert.True(row.ProtectedFieldsUnreadable);
        Assert.Equal("login31100", row.AccountName);
        Assert.False(string.IsNullOrWhiteSpace(row.Alias));
        Assert.Throws<ProtectedDataUnreadableException>(() => reopened.Save(row));
    }

    [Fact]
    public void Health_and_backup_are_unaffected_by_protection()
    {
        var store = Open();
        store.Save(Record("Backed up", 31110, "G", "N"));

        Assert.StartsWith("ok", store.CheckHealth(), StringComparison.Ordinal);

        var backup = Path_("copy.db");
        store.BackupTo(backup);
        store.Dispose();
        _open.Remove(store);

        // Restoring is a file copy; the key travels inside the file.
        File.Copy(backup, Path_("restored.db"), overwrite: true);
        var restored = Open(name: "restored.db");

        var row = restored.List().Single();
        Assert.False(row.ProtectedFieldsUnreadable);
        Assert.Equal("Backed up", row.Alias);
        Assert.Equal("G", row.Group);
        Assert.Equal(2, restored.SchemaVersion());
    }

    [Fact]
    public void A_usable_key_with_rows_that_will_not_open_is_damage_not_another_user()
    {
        // Found by rendering. A database whose key opens here but whose rows
        // do not drew a green "High protection" footer while every row on
        // screen had fallen back to its Steam account name: the key opening
        // and the data opening are two different questions.
        //
        // The first correction then over-shot and called it
        // KeyBelongsToAnotherUser, which was worse than the bug. That state
        // puts "Start again on this machine" on screen, and the store refuses
        // to re-key a database whose key works -- so the button could only
        // ever report failure. It also let one damaged row announce that the
        // whole database belonged to somebody else.
        var store = Open(new ProtectsButNeverOpens());
        store.Save(Record("Will not open again", 31300, "G", "N"));

        Assert.True(store.MetadataProtected);   // the key really is fine

        var rows = store.List();
        Assert.True(rows.Single().ProtectedFieldsUnreadable);
        Assert.Equal(1, store.ProtectedRowsUnreadable);
        Assert.Equal(0, store.UnreadableRows);  // the row parsed; it is not damaged goods

        Assert.Equal(MetadataProtectionState.SomeRecordsUnreadable, store.ProtectionState);
        Assert.NotEqual(MetadataProtectionState.Protected, store.ProtectionState);
        Assert.NotEqual(MetadataProtectionState.KeyBelongsToAnotherUser, store.ProtectionState);

        // And the remedy offered for the other state is still refused here,
        // which is why the two must not share a value.
        Assert.Throws<InvalidOperationException>(
            () => store.StartAgainOnThisMachine(Path_("never.db")));
    }

    [Fact]
    public void One_damaged_row_does_not_change_what_is_said_about_the_rest()
    {
        // Tampering with a single value used to flip the whole footer.
        var store = Open(new UserScopedProtector());
        store.Save(Record("Fine one", 31310, "G", "N"));
        store.Save(Record("Fine two", 31311, "G", "N"));
        store.Save(Record("Damaged", 31312, "G", "N"));
        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();

        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "UPDATE accounts SET alias = 'dpapi1:!!!' WHERE account_name = 'login31312'";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var reopened = Open(new UserScopedProtector());
        var rows = reopened.List();

        Assert.Equal(3, rows.Count);
        Assert.Equal(1, reopened.ProtectedRowsUnreadable);
        Assert.Equal(2, rows.Count(r => !r.ProtectedFieldsUnreadable));
        Assert.Equal(["Fine one", "Fine two"],
            rows.Where(r => !r.ProtectedFieldsUnreadable).Select(r => r.Alias).Order());

        Assert.Equal(MetadataProtectionState.SomeRecordsUnreadable, reopened.ProtectionState);
    }

    // ------------------------------- what a failed or missing key may claim

    [Fact]
    public void A_migration_that_failed_never_reports_protection()
    {
        // The worst of the review's findings. MetadataProtection.None() did
        // not set State, so it kept the enum's default -- which is
        // Protected -- and ProtectionState returned that verbatim whenever
        // the key was unusable. A migration that failed part-way therefore
        // drew "High protection" over a database that was still entirely
        // plain text, and went on writing new records in the clear.
        var plain = Open(new NoProtection());
        plain.Save(Record("Plain Alias Here", 31400, "G", "a private note"));
        plain.Dispose();
        _open.Remove(plain);

        // FailProtectAfter must be 1, not 0, and that single character is the
        // difference between this test reproducing its scenario and not. At 0
        // the protector throws during the KEY MINT inside MetadataProtection.Open,
        // so the migration never starts and None() -- the thing this test is
        // named and commented for -- is never reached. An independent review
        // reverted both halves of the fix and this test stayed GREEN. At 1 the
        // key mints and the migration itself fails, which is the half-migrated
        // database the finding was about; it then goes red under the revert.
        var store = Open(new ScriptedProtector { FailProtectAfter = 1 });

        Assert.Equal(1, store.SchemaVersion());
        Assert.False(store.MetadataProtected);
        Assert.Equal(MetadataProtectionState.Unavailable, store.ProtectionState);
        Assert.NotEqual(MetadataProtectionState.Protected, store.ProtectionState);
    }

    [Fact]
    public void The_unmigrated_protector_states_that_it_protects_nothing()
    {
        // Pinning the exact line that was missing, so the default can never
        // silently mean "Protected" again.
        Assert.Equal(
            MetadataProtectionState.Unavailable,
            MetadataProtection.None(new NoProtection()).State);
    }

    [Fact]
    public void A_protected_database_whose_key_will_not_open_refuses_to_store_plaintext()
    {
        // The second HIGH finding. Hide() fell back to the raw value
        // whenever the key was unusable. That is right for a version-1
        // database and badly wrong for a version-2 one: starring an account
        // or adding a new one wrote the alias, group and notes into a
        // protected file in the clear -- with alias_key back to being the
        // uppercased alias -- while the footer said it was all encrypted.
        var mine = Open(new UserScopedProtector());
        mine.Save(Record("Already here", 31410, "G", "N"));
        mine.Dispose();
        _open.Remove(mine);

        var theirs = Open(new UserScopedProtector { Who = 2 });
        Assert.Equal(MetadataProtectionState.KeyBelongsToAnotherUser, theirs.ProtectionState);

        var fresh = Record("Brand New Secret", 31411, "New Group", "A new private note");
        Assert.Throws<ProtectionUnavailableException>(() => theirs.Save(fresh));
        Assert.Throws<ProtectionUnavailableException>(() => theirs.SaveMany([fresh]));

        theirs.Dispose();
        _open.Remove(theirs);
        SqliteConnection.ClearAllPools();

        var text = Encoding.UTF8.GetString(File.ReadAllBytes(Path_()));
        foreach (var secret in new[]
                 { "Brand New Secret", "New Group", "A new private note", "BRAND NEW SECRET" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_database_that_was_never_protected_still_accepts_writes()
    {
        // The other side of that guard. Refusing here would lock a user out
        // of their own records on a machine where Windows protection simply
        // does not work, which the footer already states plainly.
        var store = Open(new NoProtection());
        store.Save(Record("Perfectly fine", 31420, "G", "N"));

        Assert.Equal(MetadataProtectionState.Unavailable, store.ProtectionState);
        Assert.Equal("Perfectly fine", store.List().Single().Alias);
    }

    [Fact]
    public void Starting_again_encrypts_the_readable_rows_rather_than_leaving_them_bare()
    {
        // The re-key used to skip rows whose alias had no marker, meaning to
        // spare a readable version-1 row -- then stamp the file as version 2
        // anyway. Those rows stayed in plain text inside a database the
        // footer called encrypted, and the migration could never return for
        // them because it only runs below version 2.
        // The state has to be built directly. Opening a version-1 file under
        // user 1 migrates it, so every row would be encrypted and there
        // would be no plaintext left for the re-key to meet. What this
        // reproduces is a version-2 file that still holds a bare row --
        // a half-written or hand-edited database, and exactly what the old
        // re-key produced on every run.
        var mine = Open(new UserScopedProtector());
        mine.Save(Record("Locked one", 31431, "G", "N"));
        mine.Dispose();
        _open.Remove(mine);
        SqliteConnection.ClearAllPools();

        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO accounts(id, alias, alias_key, account_name, steam_id64,
                                     created, updated, favorite, archived,
                                     group_name, notes)
                VALUES ('{Guid.NewGuid()}', 'Fresh Secret Alias', 'FRESH SECRET ALIAS',
                        'login31430', '76561197960297158',
                        '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00', 0, 0,
                        'Fresh Group', 'plain1:dpapi1:Fresh Note')
                """;
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var theirs = Open(new UserScopedProtector { Who = 2 });
        Assert.Equal(MetadataProtectionState.KeyBelongsToAnotherUser, theirs.ProtectionState);

        theirs.StartAgainOnThisMachine(Path_("before.db"));
        Assert.Equal(MetadataProtectionState.Protected, theirs.ProtectionState);

        // The readable row kept everything the user typed...
        var row = theirs.List().Single(r => r.AccountName == "login31430");
        Assert.Equal("Fresh Secret Alias", row.Alias);
        Assert.Equal("Fresh Group", row.Group);
        // Stored escaped because it looks like ciphertext. The re-key has
        // to strip the escape before encrypting, or the escape becomes part
        // of the user's text for good -- the migration was fixed for this
        // and the re-key was not.
        Assert.Equal("dpapi1:Fresh Note", row.Notes);

        // ...and the genuinely locked one was replaced, not kept.
        Assert.Equal(2, theirs.List().Count);
        Assert.DoesNotContain(theirs.List(), r => r.Alias == "Locked one");

        theirs.Dispose();
        _open.Remove(theirs);
        SqliteConnection.ClearAllPools();

        // ...and none of it is in the file in the clear any more.
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(Path_()));
        foreach (var secret in new[]
                 { "Fresh Secret Alias", "Fresh Group", "Fresh Note", "FRESH SECRET ALIAS" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_failed_rekey_leaves_the_key_matching_what_is_on_disk()
    {
        // The in-memory key used to be swapped inside the transaction. A
        // rollback does not undo a field, so the database kept the old key
        // while the store held the new one: every record added afterwards
        // was encrypted with a key nobody had stored, and came back
        // undecryptable after the next restart -- under "Nothing was
        // changed".
        var mine = Open(new UserScopedProtector());
        mine.Save(Record("Original", 31440, "G", "N"));
        mine.Dispose();
        _open.Remove(mine);

        // Wrong user, so the re-key is allowed to start, and fails on the
        // THIRD Protect. The calls are: 1 the CanProtect probe that runs
        // when the stored key will not open, 2 the fresh key, 3 the
        // replacement alias for the one locked row. Only the third is
        // inside the transaction and after the new key has been written
        // to `secrets`, which is the shape that left the field and the
        // database holding different keys.
        //
        // This number is load-bearing and has already been wrong once:
        // the probe was added later, shifting every index by one, and the
        // revert-check silently went green over it. If this test stops
        // going red when `_protection = previous` is removed, the count
        // is stale.
        var theirs = Open(new UserScopedProtector { Who = 2, FailProtectAt = 3 });
        Assert.Throws<CryptographicException>(
            () => theirs.StartAgainOnThisMachine(Path_("before-failed.db")));

        // The decisive part. The transaction rolled back, so the database
        // still holds the OLD key -- which this Windows account cannot open.
        // The store must therefore still refuse to write. If the field had
        // kept the new key, it would look perfectly usable, the write would
        // be accepted, and the record would be encrypted with a key nobody
        // ever stored.
        Assert.Throws<ProtectionUnavailableException>(
            () => theirs.Save(Record("Added after the failure", 31441)));

        theirs.Dispose();
        _open.Remove(theirs);

        // And a restart under the original user finds exactly what was there
        // before the attempt: one record, readable, nothing extra.
        var restarted = Open(new UserScopedProtector());
        var back = restarted.List().Single();

        Assert.False(back.ProtectedFieldsUnreadable);
        Assert.Equal("Original", back.Alias);
        Assert.Equal(MetadataProtectionState.Protected, restarted.ProtectionState);
    }

    [Fact]
    public void Text_that_looks_like_ciphertext_survives_being_stored_and_migrated()
    {
        // A user on a machine with no working DPAPI who types an alias
        // beginning with the marker used to lose it on the spot: it was
        // stored in the clear, read back as ciphertext, skipped by the
        // migration as already protected, and left permanently uneditable.
        const string Alias = "dpapi1:my main";
        const string Notes = "dpapi1:note";

        var plain = Open(new NoProtection());
        plain.Save(Record(Alias, 31450, "G", Notes));

        var row = plain.List().Single();
        Assert.False(row.ProtectedFieldsUnreadable);
        Assert.Equal(Alias, row.Alias);
        Assert.Equal(Notes, row.Notes);

        plain.Dispose();
        _open.Remove(plain);

        // And it still reads back the same once the machine can protect.
        var migrated = Open();
        Assert.Equal(2, migrated.SchemaVersion());

        var after = migrated.List().Single();
        Assert.False(after.ProtectedFieldsUnreadable);
        Assert.Equal(Alias, after.Alias);
        Assert.Equal(Notes, after.Notes);

        // Editable, not bricked.
        migrated.Save(after with { Alias = "renamed" });
        Assert.Equal("renamed", migrated.List().Single().Alias);
    }

    [Fact]
    public void Protection_that_stopped_working_is_not_blamed_on_another_account()
    {
        // Both halves of the same state. A stored key that will not open is
        // reported as another Windows account's ONLY when protection still
        // works here -- because that is the only case the re-key can fix.
        // With DPAPI broken outright, the old code offered "Start again on
        // this machine" anyway: every press took a full copy of the
        // database, failed, and left the card exactly where it was.
        var mine = Open(new UserScopedProtector());
        mine.Save(Record("Original", 31460));
        mine.Dispose();
        _open.Remove(mine);

        var broken = Open(new NoProtection());

        // NOT Unavailable, and that distinction is the point. Unavailable's
        // footer text says the names and notes are "stored as plain text".
        // This file is version 2 and every value in it is ciphertext, so
        // that wording would be the exact wrong-direction claim the state
        // enum exists to prevent -- and it would be telling the user their
        // private data is exposed when it is not.
        Assert.Equal(MetadataProtectionState.EncryptedButProtectionBrokenHere,
                     broken.ProtectionState);
        Assert.NotEqual(MetadataProtectionState.Unavailable, broken.ProtectionState);
        Assert.NotEqual(MetadataProtectionState.KeyBelongsToAnotherUser, broken.ProtectionState);
        Assert.Contains("not working on this computer", broken.ProtectionProblem);
        broken.Dispose();
        _open.Remove(broken);

        // The other user's key, with protection working: this one IS worth
        // offering a re-key for.
        var theirs = Open(new UserScopedProtector { Who = 2 });
        Assert.Equal(MetadataProtectionState.KeyBelongsToAnotherUser, theirs.ProtectionState);
    }

    [Fact]
    public void A_scrub_that_failed_is_remembered_across_a_restart()
    {
        // The version is bumped before the scrub runs, so the migration
        // never comes back. With the failure held only in a field, the next
        // launch reported full protection over a file that could still have
        // had plaintext in its free pages -- the footer claiming exactly
        // what it was built not to claim.
        //
        // The failure is caused, not simulated: another connection holds a
        // write lock, which is what VACUUM cannot work around. Writing the
        // note by hand instead left the half that RECORDS the failure
        // unpinned, and removing that line kept the test green.
        var plain = Open(new NoProtection());
        plain.Save(Record("Something private", 31470, "G", "a private note"));
        plain.Dispose();
        _open.Remove(plain);
        SqliteConnection.ClearAllPools();

        var store = Open();
        Assert.Equal(2, store.SchemaVersion());
        Assert.Equal(MetadataProtectionState.Protected, store.ProtectionState);

        using (var blocker = new SqliteConnection($"Data Source={Path_()}"))
        {
            blocker.Open();
            using var begin = blocker.CreateCommand();

            // A write lock. In WAL mode a reader does not stop VACUUM --
            // measured: with a read lock the scrub succeeded and this test
            // went green over the defect.
            begin.CommandText = "BEGIN IMMEDIATE; CREATE TABLE IF NOT EXISTS _hold(x)";
            begin.ExecuteNonQuery();

            store.ScrubFreeSpace();

            Assert.NotEqual(MetadataProtectionState.Protected, store.ProtectionState);
            Assert.Equal(
                MetadataProtectionState.ProtectedButOldTextMayRemain, store.ProtectionState);
            Assert.NotNull(store.ProtectionProblem);

            using var rollback = blocker.CreateCommand();
            rollback.CommandText = "ROLLBACK";
            rollback.ExecuteNonQuery();
        }

        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();

        // The note outlived the process that wrote it.
        Assert.Equal(1L, OwedNotes());

        // A restart must see it and keep saying so until a scrub works --
        // not quietly report full protection, which is what the in-memory
        // flag did.
        var restarted = Open();
        Assert.Equal(MetadataProtectionState.Protected, restarted.ProtectionState);

        // And the REASON is cleared with it. The startup retry sets the
        // reason before attempting the scrub; a successful scrub that left
        // it set would put "old copies may remain" in the footer's tooltip
        // underneath a badge saying "High protection" -- the two halves of
        // the same control contradicting each other.
        Assert.Null(restarted.ProtectionProblem);

        restarted.Dispose();
        _open.Remove(restarted);
        SqliteConnection.ClearAllPools();

        Assert.Equal(0L, OwedNotes());

        long OwedNotes()
        {
            using var raw = new SqliteConnection($"Data Source={Path_()}");
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM secrets WHERE name = 'scrub-owed-v1'";
            var n = (long)cmd.ExecuteScalar()!;
            SqliteConnection.ClearAllPools();
            return n;
        }
    }

    [Fact]
    public void A_version_one_row_that_merely_looks_encrypted_is_migrated_not_skipped()
    {
        // Found by migrating a realistic database, not by a unit test, and
        // it was data loss. The migration skipped any row whose alias began
        // with the marker, on the theory that it was already ciphertext.
        // A version-1 file holds NO ciphertext by definition, so those rows
        // were the user's own words: they stayed in plain text inside a file
        // stamped version 2 -- where the migration could never return for
        // them -- and every read afterwards tried to decrypt the user's text
        // and reported the record unreadable and uneditable.
        //
        // The escape added for new writes does not help here: a version-1
        // database written by an older build has no escapes in it.
        const string Alias = "dpapi1:looks like cipher";

        var plain = Open(new NoProtection());
        plain.Save(Record("placeholder", 31480, "G", "N"));
        plain.Dispose();
        _open.Remove(plain);
        SqliteConnection.ClearAllPools();

        // Write the raw value straight in, as a build with no escaping did.
        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "UPDATE accounts SET alias = $a, alias_key = $k";
            cmd.Parameters.AddWithValue("$a", Alias);
            cmd.Parameters.AddWithValue("$k", Alias.ToUpperInvariant());
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var migrated = Open();
        Assert.Equal(2, migrated.SchemaVersion());

        var row = migrated.List().Single();
        Assert.False(row.ProtectedFieldsUnreadable);
        Assert.Equal(Alias, row.Alias);
        Assert.Equal(MetadataProtectionState.Protected, migrated.ProtectionState);

        // Editable, not stuck.
        migrated.Save(row with { Alias = "renamed" });
        Assert.Equal("renamed", migrated.List().Single().Alias);

        migrated.Dispose();
        _open.Remove(migrated);
        SqliteConnection.ClearAllPools();

        // And it really was encrypted, not merely left alone.
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(Path_()));
        Assert.DoesNotContain("looks like cipher", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_database_from_a_newer_build_is_readable_but_not_writable()
    {
        // There was no forward-version check at all. The upgrade step is
        // skipped for anything already at or above the current version, so a
        // version-3 file was read as a version-2 one and then written with
        // this version's assumptions -- silently discarding whatever the
        // newer build had added.
        var store = Open();
        store.Save(Record("Written by the future", 31490, "G", "N"));
        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();

        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "UPDATE schema_version SET version = 99";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var future = Open();
        Assert.True(future.WrittenByANewerVersion);

        // Reading still works: showing the user their accounts is the point.
        var row = future.List().Single();
        Assert.Equal("Written by the future", row.Alias);

        // Writing does not.
        var ex = Assert.Throws<NewerDatabaseVersionException>(
            () => future.Save(row with { Alias = "clobbered" }));
        Assert.Equal(99, ex.FoundVersion);
        Assert.Throws<NewerDatabaseVersionException>(() => future.SaveMany([row]));

        // And the message gives nothing away.
        Assert.DoesNotContain("Written by the future", ex.Message, StringComparison.Ordinal);
        Assert.Equal("Written by the future", future.List().Single().Alias);

        // The version stays 99. Nothing in this build may relabel it.
        Assert.Equal(99, future.SchemaVersion());
    }

    [Fact]
    public void The_unreadable_row_count_does_not_depend_on_the_callers_filter()
    {
        // The count behind the footer's protection state was set by whatever
        // List() had last been asked for. The query filtered archived rows
        // in SQL, so a view that excluded them would have quietly stopped
        // reporting a damaged archived record -- a security indicator going
        // silent because of an unrelated filter. Latent rather than live
        // (every caller passes the default today), which is exactly how it
        // would have survived to become live.
        var store = Open();
        var archived = Record("Archived and damaged", 31495) with { Archived = true };
        store.Save(archived);
        store.Save(Record("Ordinary", 31496));
        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();

        // Damage only the archived row's ciphertext.
        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText =
                "UPDATE accounts SET alias = 'dpapi1:bm90Y2lwaGVy' WHERE archived = 1";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var reopened = Open();

        _ = reopened.List(includeArchived: false);
        Assert.Equal(1, reopened.ProtectedRowsUnreadable);
        Assert.Equal(MetadataProtectionState.SomeRecordsUnreadable, reopened.ProtectionState);

        _ = reopened.List(includeArchived: true);
        Assert.Equal(1, reopened.ProtectedRowsUnreadable);
        Assert.Equal(MetadataProtectionState.SomeRecordsUnreadable, reopened.ProtectionState);

        // And the filter itself still works.
        Assert.Single(reopened.List(includeArchived: false));
        Assert.Equal(2, reopened.List(includeArchived: true).Count);
    }

    [Fact]
    public void Starting_again_refuses_to_downgrade_a_newer_database()
    {
        // StartAgainOnThisMachine finishes by stamping the file at this
        // build's version. On a newer file that is a downgrade: it would
        // re-key and relabel a database this build does not understand,
        // which is exactly what the newer-version refusal exists to stop.
        // The guard on Save did not cover it -- this path never calls
        // GuardWrite.
        var mine = Open(new UserScopedProtector());
        mine.Save(Record("Original", 31498));
        mine.Dispose();
        _open.Remove(mine);
        SqliteConnection.ClearAllPools();

        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "UPDATE schema_version SET version = 99";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var theirs = Open(new UserScopedProtector { Who = 2 });
        var backup = Path_("must-not-appear.db");

        Assert.Throws<NewerDatabaseVersionException>(
            () => theirs.StartAgainOnThisMachine(backup));

        // Refused before the backup, so nothing was written at all.
        Assert.False(File.Exists(backup));
        Assert.Equal(99, theirs.SchemaVersion());
        Assert.Equal("Original", Open(new UserScopedProtector()).List().Single().Alias);
    }

    [Fact]
    public void A_damaged_index_key_does_not_make_readable_details_unreadable()
    {
        // The index key and the field values fail SEPARATELY, and Unprotect
        // used to conflate them: it returned "unreadable" for every field the
        // moment the alias index key would not open, without once attempting
        // the decryption. The index key feeds the alias_key HMAC and nothing
        // else; the fields are protected with DPAPI directly.
        var mine = Open(new UserScopedProtector());
        mine.Save(Record("Readable alias", 31500, "Readable group", "a readable note"));
        mine.Dispose();
        _open.Remove(mine);
        SqliteConnection.ClearAllPools();

        // Damage ONLY the stored key. Every field blob is untouched, the
        // Windows user is the same, and DPAPI itself works.
        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            // A BLOB, not text. The column is read back with `as byte[]`,
            // so a TEXT value reads as null and sends Open down the
            // mint-a-fresh-key path instead -- which is a different state
            // entirely, and the key then opens.
            cmd.CommandText = "UPDATE secrets SET value = X'00112233445566778899aabbccddeeff'";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var hurt = Open(new UserScopedProtector());
        var row = hurt.List().Single();

        // The whole point: the details were always readable.
        Assert.False(row.ProtectedFieldsUnreadable);
        Assert.Equal("Readable alias", row.Alias);
        Assert.Equal("Readable group", row.Group);
        Assert.Equal("a readable note", row.Notes);
        Assert.Equal(0, hurt.ProtectedRowsUnreadable);
    }

    [Fact]
    public void Starting_again_never_replaces_a_value_it_could_have_read()
    {
        // The destructive half of the same defect. StartAgainOnThisMachine
        // decided which rows to replace with a placeholder by testing the
        // MARKER on the alias -- never by trying to decrypt it. So in the
        // damaged-index-key state every encrypted alias, group and note was
        // overwritten with "account <id>" and nulls, by the one button the
        // interface offers to rescue them, and the before-rekey backup
        // carried the same damaged key so restoring it changed nothing.
        var mine = Open(new UserScopedProtector());
        mine.Save(Record("Keep this alias", 31501, "Keep this group", "keep this note"));
        mine.Dispose();
        _open.Remove(mine);
        SqliteConnection.ClearAllPools();

        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            // A BLOB, not text. The column is read back with `as byte[]`,
            // so a TEXT value reads as null and sends Open down the
            // mint-a-fresh-key path instead -- which is a different state
            // entirely, and the key then opens.
            cmd.CommandText = "UPDATE secrets SET value = X'00112233445566778899aabbccddeeff'";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var hurt = Open(new UserScopedProtector());
        var replaced = hurt.StartAgainOnThisMachine(Path_("before-rekey.db"));

        // Nothing was beyond saving, so nothing was replaced.
        Assert.Equal(0, replaced);

        var after = hurt.List().Single();
        Assert.Equal("Keep this alias", after.Alias);
        Assert.Equal("Keep this group", after.Group);
        Assert.Equal("keep this note", after.Notes);
        Assert.Equal(MetadataProtectionState.Protected, hurt.ProtectionState);
    }

    [Fact]
    public void A_newer_database_does_not_have_its_records_deleted()
    {
        // Delete skipped GuardWrite, so a database this build refuses to EDIT
        // could still have whole records removed from it. Of the three writers
        // that skip the guard it is the only one that destroys a record.
        var mine = Open(new UserScopedProtector());
        var record = Record("Not yours to delete", 31502);
        mine.Save(record);
        mine.Dispose();
        _open.Remove(mine);
        SqliteConnection.ClearAllPools();

        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "UPDATE schema_version SET version = 99";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();

        var future = Open(new UserScopedProtector());
        Assert.Throws<NewerDatabaseVersionException>(() => future.Delete(record.Id));
        Assert.Equal("Not yours to delete", future.List().Single().Alias);
    }

    // ------------------------------------------------------- the way back

    [Fact]
    public void Starting_again_on_this_machine_keeps_every_row_and_backs_up_first()
    {
        var mine = Open(new UserScopedProtector());
        mine.Save(Record("Theirs one", 31120, "G1", "N1"));
        mine.Save(Record("Theirs two", 31121, "G2", "N2"));
        mine.Dispose();
        _open.Remove(mine);

        var theirs = Open(new UserScopedProtector { Who = 2 });
        Assert.False(theirs.MetadataProtected);

        var backup = Path_("before-rekey.db");
        var replaced = theirs.StartAgainOnThisMachine(backup);

        Assert.Equal(2, replaced);
        Assert.True(File.Exists(backup));
        Assert.True(theirs.MetadataProtected);

        // Both rows kept, with their Steam identity and flags.
        var rows = theirs.List();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.False(r.ProtectedFieldsUnreadable));
        Assert.Contains(rows, r => r.AccountName == "login31120");
        Assert.Contains(rows, r => r.AccountName == "login31121");

        // And they are editable again, which is the whole point.
        theirs.Save(rows[0] with { Alias = "Mine now" });
        Assert.Contains(theirs.List(), r => r.Alias == "Mine now");
    }

    [Fact]
    public void Starting_again_is_refused_when_the_key_already_opens()
    {
        var store = Open();
        store.Save(Record("Fine", 31130));

        Assert.Throws<InvalidOperationException>(
            () => store.StartAgainOnThisMachine(Path_("never.db")));
    }

    [Fact]
    public void Migrating_a_real_database_scrubs_plaintext_already_in_its_free_pages()
    {
        // VACUUM is here for ONE thing: text written by a version of SAV that
        // had no secure_delete, sitting in pages the file freed long ago. A
        // fixture built through today's AccountStore cannot produce that --
        // it switches secure_delete on in its constructor, so its own freed
        // pages are already zeroed and the test would pass with VACUUM gone.
        //
        // So the remnant is made deliberately, through a raw connection with
        // secure_delete OFF, which is exactly the state a v0.9.0 file arrives
        // in.
        // One deleted row, left in the free list by a connection with
        // secure_delete OFF -- the state a pre-upgrade file arrives in. The
        // pragma SAV switches on covers pages freed from then on and can do
        // nothing about this one.
        //
        // A 40-row version of this fixture was tried and rejected: deleting
        // them all let SQLite truncate the file instead of keeping a free
        // list, so the control below failed and there was no remnant to
        // scrub at all.
        const string Remnant = "DeletedLongAgoByAnOlderBuild";

        var plain = Open(new NoProtection());
        plain.Save(Record("Kept one", 31200, "Household machines", "a note worth keeping"));
        plain.Dispose();
        _open.Remove(plain);
        SqliteConnection.ClearAllPools();

        using (var raw = new SqliteConnection($"Data Source={Path_()}"))
        {
            raw.Open();
            foreach (var sql in new[]
                     {
                         "PRAGMA secure_delete=OFF",
                         $"""
                          INSERT INTO accounts(id, alias, alias_key, account_name, steam_id64,
                                               created, updated, favorite, archived)
                          VALUES ('{Guid.NewGuid()}', '{Remnant}', 'KEYKEYKEY', 'login31299',
                                  '76561197960297027', '2026-01-01T00:00:00+00:00',
                                  '2026-01-01T00:00:00+00:00', 0, 0)
                          """,
                         "DELETE FROM accounts WHERE alias_key = 'KEYKEYKEY'",
                     })
            {
                using var cmd = raw.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }
        SqliteConnection.ClearAllPools();

        // The control. If this fails the fixture no longer reproduces the
        // situation and the rest of the test proves nothing.
        Assert.Contains(
            Remnant,
            Encoding.UTF8.GetString(File.ReadAllBytes(Path_())),
            StringComparison.Ordinal);

        var migrated = Open();
        Assert.Equal(2, migrated.SchemaVersion());
        Assert.Equal("Kept one", migrated.List().Single().Alias);
        migrated.Dispose();
        _open.Remove(migrated);
        SqliteConnection.ClearAllPools();

        // Every file the database consists of, not just the main one: a
        // write-ahead log left beside it with the old frames in it would be
        // exactly as readable.
        foreach (var file in Directory.GetFiles(_dir))
        {
            var bytes = File.ReadAllBytes(file);
            foreach (var secret in new[]
                     { Remnant, "Kept one", "Household machines", "a note worth keeping" })
            {
                Assert.DoesNotContain(secret, Encoding.UTF8.GetString(bytes),
                    StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(secret, Encoding.Unicode.GetString(bytes),
                    StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void Deleting_an_account_does_not_leave_its_name_in_the_file()
    {
        // This is what secure_delete is actually for, and the only thing it
        // can be shown to do.
        //
        // A previous version of this test renamed an account instead and
        // asserted the old alias was gone. It passed with secure_delete
        // removed, because SQLite rewrites an updated cell in place: a
        // measured probe found the old text absent after a same-length
        // update AND after one that grew the cell past 4 KB, with the pragma
        // both on and off. Updates were never the hazard. Deletes are: with
        // the pragma off, the same probe found deleted text still in the
        // file.
        const string Gone = "An account the user deleted";

        var store = Open(new NoProtection());   // plaintext, as on a machine with no DPAPI
        var record = Record(Gone, 31210, "A group that goes too", "a note that goes too");
        store.Save(record);
        Assert.True(store.Delete(record.Id));
        store.Dispose();
        _open.Remove(store);
        SqliteConnection.ClearAllPools();

        foreach (var file in Directory.GetFiles(_dir))
        {
            var text = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            foreach (var secret in new[] { Gone, "A group that goes too", "a note that goes too" })
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Starting_again_keeps_two_accounts_that_share_a_steam_name_apart()
    {
        // The placeholder is the Steam account name, and the alias index is
        // UNIQUE. Two rows carrying the same account name would collide on
        // it, roll the transaction back, and leave the user stuck at the one
        // point this path exists to get them past.
        var mine = Open(new UserScopedProtector());
        var shared = Guid.NewGuid();
        foreach (var alias in new[] { "First copy", "Second copy" })
        {
            mine.Save(new AccountRecord
            {
                Id = Guid.NewGuid(),
                Alias = alias,
                Identity = SteamIdentity.FromAccountId(alias == "First copy" ? 31220u : 31221u),
                AccountName = "the_same_login",   // the collision
            });
        }
        mine.Dispose();
        _open.Remove(mine);

        var theirs = Open(new UserScopedProtector { Who = 2 });
        var replaced = theirs.StartAgainOnThisMachine(Path_("before-collide.db"));

        Assert.Equal(2, replaced);
        Assert.Equal(2, theirs.List().Count);
        Assert.Equal(2, theirs.List().Select(r => r.Alias).Distinct().Count());
        _ = shared;
    }

    // --------------------------------------------------------------- doubles

    /// <summary>Protects nothing. Stands in for the pre-DPAPI build.</summary>
    private sealed class NoProtection : IDataProtector
    {
        public byte[] Protect(byte[] plaintext) =>
            throw new CryptographicException("this build does not protect");

        public byte[] Unprotect(byte[] ciphertext) =>
            throw new CryptographicException("this build does not protect");
    }

    /// <summary>
    /// Models DPAPI CurrentUser: every blob is stamped with the user who
    /// protected it, and Unprotect refuses a blob stamped by anyone else.
    ///
    /// <para>Faithful on the point that matters. A different Windows user can
    /// still PROTECT perfectly well with their own key -- they simply cannot
    /// open the first user's data. An earlier version of this double failed
    /// both operations, which made the re-key test fail for a reason the real
    /// system would never produce.</para>
    /// </summary>
    private sealed class UserScopedProtector : IDataProtector
    {
        /// <summary>Which "Windows user" this protector belongs to.</summary>
        public byte Who { get; init; } = 1;

        /// <summary>
        /// Fail the Nth Protect (1-based) and no other. One-shot on purpose:
        /// a protector that stays broken cannot show what happens to writes
        /// made AFTER a failed re-key, which is where the damage was.
        /// </summary>
        public int FailProtectAt { get; init; }

        private int _protects;

        public byte[] Protect(byte[] plaintext)
        {
            if (++_protects == FailProtectAt)
                throw new CryptographicException("stopped mid-transaction");

            var copy = new byte[plaintext.Length + 1];
            copy[0] = Who;
            for (var i = 0; i < plaintext.Length; i++) copy[i + 1] = (byte)(plaintext[i] ^ 0x5A);
            return copy;
        }

        public byte[] Unprotect(byte[] ciphertext)
        {
            if (ciphertext.Length == 0 || ciphertext[0] != Who)
                throw new CryptographicException("protected by a different user");

            var copy = new byte[ciphertext.Length - 1];
            for (var i = 0; i < copy.Length; i++) copy[i] = (byte)(ciphertext[i + 1] ^ 0x5A);
            return copy;
        }
    }

    /// <summary>
    /// Encrypts happily and never decrypts: the shape of a database whose
    /// key was made here but whose rows came from somewhere else.
    /// </summary>
    private sealed class ProtectsButNeverOpens : IDataProtector
    {
        private readonly Dictionary<string, byte[]> _roundTrip = [];
        private bool _keyDone;

        public byte[] Protect(byte[] plaintext)
        {
            var copy = new byte[plaintext.Length];
            for (var i = 0; i < plaintext.Length; i++) copy[i] = (byte)(plaintext[i] ^ 0x5A);

            // ONLY the first value -- the index key the store mints when it
            // opens -- round-trips. Everything after it is a field, and no
            // field opens. Memorising every value instead made the double
            // decrypt perfectly and the test assert nothing.
            if (!_keyDone)
            {
                _roundTrip[Convert.ToBase64String(copy)] = plaintext;
                _keyDone = true;
            }

            return copy;
        }

        public byte[] Unprotect(byte[] ciphertext) =>
            _roundTrip.TryGetValue(Convert.ToBase64String(ciphertext), out var plain)
                ? plain
                : throw new CryptographicException("this value does not open here");
    }

    /// <summary>Works a fixed number of times, then fails. For interruption.</summary>
    private sealed class ScriptedProtector : IDataProtector
    {
        private int _done;

        public int FailProtectAfter { get; init; } = int.MaxValue;

        public byte[] Protect(byte[] plaintext)
        {
            if (_done++ >= FailProtectAfter) throw new CryptographicException("stopped here");
            var copy = new byte[plaintext.Length];
            for (var i = 0; i < plaintext.Length; i++) copy[i] = (byte)(plaintext[i] ^ 0x5A);
            return copy;
        }

        public byte[] Unprotect(byte[] ciphertext)
        {
            var copy = new byte[ciphertext.Length];
            for (var i = 0; i < ciphertext.Length; i++) copy[i] = (byte)(ciphertext[i] ^ 0x5A);
            return copy;
        }
    }
}

internal static class RecordNoteExtensions
{
    /// <summary>Reads Notes without tripping the nullable analyser in a test.</summary>
    public static string? Note_OrNull(this AccountRecord record) => record.Notes;
}
