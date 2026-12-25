using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SAV.Core;
using SAV.Recovery;

namespace SAV.Infrastructure;

/// <summary>One recorded switch attempt. Dry runs are never recorded.</summary>
public sealed record SwitchHistoryRow(Guid? AccountId, DateTimeOffset At, string Outcome, bool Verified);

/// <summary>
/// SQLite-backed store for SAV's own account records.
///
/// <para><b>No credential is stored here, ever.</b> The schema has no column for
/// a password, token or Steam Guard secret, and <see cref="AccountRecord"/> has
/// no field to hold one. Authentication material stays with Steam.</para>
///
/// <para>Writes go through <c>BEGIN IMMEDIATE</c> transactions so a crash cannot
/// leave a half-applied change, and the import path is all-or-nothing.</para>
/// </summary>
public sealed class AccountStore : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();
    private readonly IDataProtector _dataProtector;
    private MetadataProtection _protection;

    /// <summary>The schema this build writes. Version 1 is unprotected metadata.</summary>
    private const int CurrentSchemaVersion = 2;

    /// <param name="protector">
    /// The protect/unprotect primitive. Defaults to Windows DPAPI at
    /// CurrentUser scope; tests pass their own so that failure is reachable.
    /// </param>
    public AccountStore(string databasePath, IDataProtector? protector = null)
        : this(databasePath, protector, onScrubStep: null)
    {
    }

    /// <summary>
    /// For tests only: <paramref name="onScrubStep"/> runs at exact points
    /// inside the scrub, so a crash or a second reader can be placed BETWEEN
    /// two steps instead of hoped for.
    /// </summary>
    internal AccountStore(string databasePath, IDataProtector? protector, Action<ScrubStep>? onScrubStep)
    {
        _onScrubStep = onScrubStep;
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _dataProtector = protector ?? new DpapiProtector();

        if (databasePath != ":memory:")
        {
            var full = Path.GetFullPath(databasePath);
            GuardLocalPath(full);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            databasePath = full;
        }

        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = databasePath == ":memory:" ? SqliteCacheMode.Shared : SqliteCacheMode.Default,
        }.ToString());

        _connection.Open();
        // busy_timeout first: defensive ordering, so the two pragmas below
        // are covered by it too. Not measured to have fixed anything -- the
        // startup freeze that prompted this turned out to be CommandTimeout,
        // not busy_timeout (see ScrubFreeSpace).
        Execute("PRAGMA busy_timeout=3000");
        Execute("PRAGMA journal_mode=WAL");
        Execute("PRAGMA foreign_keys=ON");

        // Overwrite content as it is freed instead of leaving it in the free
        // list.
        //
        // What this does and does not do, measured rather than assumed. A
        // probe over raw SQLite found that an UPDATE never leaves the old
        // text behind -- not at the same length, not when the value grows
        // past 4 KB, with this pragma on or off. SQLite rewrites the cell.
        // So renaming an account was never the hazard, and an earlier
        // comment here saying otherwise was wrong.
        //
        // DELETE is the hazard: with the pragma off, the same probe found a
        // deleted row's text still in the file afterwards. That is what this
        // line is for, and `Deleting_an_account_does_not_leave_its_name_in_
        // _the_file` goes red without it.
        Execute("PRAGMA secure_delete=ON");
        CreateSchema();

        _protection = MetadataProtection.None(_dataProtector);
        ProtectMetadata();
    }

    /// <summary>
    /// Refuses a database on a network share or a non-fixed drive: SAV's data is
    /// local, and a UNC path invites both corruption and surprising exposure.
    /// </summary>
    private static void GuardLocalPath(string full)
    {
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("Choose a local drive; network paths are not supported.");

        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root)) throw new InvalidDataException("Path has no root.");

        var drive = new DriveInfo(root);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new InvalidDataException($"Choose a local drive ({drive.DriveType} is not supported).");
    }

    private void CreateSchema()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS schema_version (version INTEGER NOT NULL);

            CREATE TABLE IF NOT EXISTS accounts (
                id                  TEXT    PRIMARY KEY NOT NULL,
                steam_id64          TEXT    NULL,
                account_name        TEXT    NULL,
                alias               TEXT    NOT NULL,
                alias_key           TEXT    NOT NULL,
                group_name          TEXT    NULL,
                favorite            INTEGER NOT NULL DEFAULT 0,
                archived            INTEGER NOT NULL DEFAULT 0,
                color               TEXT    NULL,
                notes               TEXT    NULL,
                last_verified_login TEXT    NULL,
                created             TEXT    NOT NULL,
                updated             TEXT    NOT NULL
            );

            CREATE UNIQUE INDEX IF NOT EXISTS ux_accounts_alias_key ON accounts(alias_key);
            CREATE INDEX IF NOT EXISTS ix_accounts_group     ON accounts(group_name);
            CREATE INDEX IF NOT EXISTS ix_accounts_favorite  ON accounts(favorite);
            CREATE INDEX IF NOT EXISTS ix_accounts_archived  ON accounts(archived);
            CREATE INDEX IF NOT EXISTS ix_accounts_steam_id  ON accounts(steam_id64);

            -- The key that the alias index is derived from, DPAPI-protected.
            -- It lives IN the database because backups are taken with SQLite's
            -- backup API, which copies the database and nothing beside it: a
            -- key in its own file would not travel with a backup, and every
            -- restore would arrive unable to reproduce its own alias keys.
            CREATE TABLE IF NOT EXISTS secrets (
                name  TEXT PRIMARY KEY NOT NULL,
                value BLOB NOT NULL
            );

            CREATE TABLE IF NOT EXISTS switch_history (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                account_id TEXT    NULL REFERENCES accounts(id) ON DELETE SET NULL,
                at         TEXT    NOT NULL,
                outcome    TEXT    NOT NULL,
                verified   INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_history_at ON switch_history(at);
            """);

        using var read = _connection.CreateCommand();
        read.CommandText = "SELECT COUNT(*) FROM schema_version";
        if (Convert.ToInt64(read.ExecuteScalar()) == 0) Execute("INSERT INTO schema_version(version) VALUES (1)");
    }

    /// <summary>The schema version recorded in the file.</summary>
    /// <summary>
    /// True when this file was written by a build NEWER than this one.
    ///
    /// <para>There was no such check. A version-3 database would have been
    /// read as a version-2 one -- the migration is skipped for anything at
    /// or above the current version -- and then written to with this
    /// version's assumptions, which is how a newer build's data gets
    /// quietly mangled by an older one. Reported rather than thrown: the
    /// records are the point, and refusing to open at all would be worse.</para>
    /// </summary>
    public bool WrittenByANewerVersion => SchemaVersion() > CurrentSchemaVersion;

    public int SchemaVersion()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT MAX(version) FROM schema_version";
            var value = cmd.ExecuteScalar();
            return value is null or DBNull ? 1 : Convert.ToInt32(value);
        }
    }

    /// <summary>
    /// Why the metadata could not be protected, or null when it is. Surfaced
    /// so the interface can say so rather than claiming protection it does not
    /// have -- the same rule as the footer in CLAUDE.md.
    /// </summary>
    public string? ProtectionProblem { get; private set; }

    /// <summary>True when alias, group and notes are encrypted on disk.</summary>
    public bool MetadataProtected => _protection.Usable && SchemaVersion() >= 2;

    /// <summary>
    /// Set when the post-migration VACUUM did not run, so pre-upgrade
    /// plaintext may still be in the file's free pages.
    /// </summary>
    private bool _oldTextMayRemain;

    /// <summary>
    /// Whether the last <see cref="List"/> met a row it could not decrypt.
    /// Read by <see cref="ProtectionState"/>, because a usable key says
    /// nothing about whether the stored values open.
    /// </summary>
    private bool _lastReadHadUnreadableRows;

    /// <summary>
    /// What is actually true about protection here. The interface binds to
    /// this rather than to <see cref="MetadataProtected"/>, because that bool
    /// is the same value in two states that must be described differently:
    /// a database carried over from another Windows user (encrypted, just not
    /// readable here) and a machine where Windows protection does not work at
    /// all (genuinely plaintext).
    /// </summary>
    public MetadataProtectionState ProtectionState
    {
        get
        {
            lock (_gate)
            {
                // Belt and braces after a real defect: a MetadataProtection
                // built by a path that forgot to set State reported the
                // enum's default, which is Protected. A database that is not
                // at version 2 is not protected, whatever any object says
                // about itself, so that is decided here rather than trusted.
                var migrated = SchemaVersion() >= CurrentSchemaVersion;

                if (!_protection.Usable)
                {
                    // Version 1: never encrypted, so "plain text" is the
                    // truth and Unavailable is the right answer.
                    if (!migrated) return MetadataProtectionState.Unavailable;

                    // Version 2 with no usable key. The data IS encrypted,
                    // so this must NOT come out as Unavailable -- that
                    // state's text tells the user their names and notes are
                    // stored as plain text, which is the opposite of what
                    // is on disk. Only the other-account case keeps its own
                    // state, because only that one has a remedy to offer.
                    //
                    // Decided here rather than in MetadataProtection so
                    // that every path producing an unusable key lands on
                    // it, including the catch that falls back to None().
                    return _protection.State == MetadataProtectionState.KeyBelongsToAnotherUser
                        ? MetadataProtectionState.KeyBelongsToAnotherUser
                        : MetadataProtectionState.EncryptedButProtectionBrokenHere;
                }

                if (!migrated) return MetadataProtectionState.Unavailable;

                // The key opening is not the same as the DATA opening, and
                // this gap was found by rendering rather than by reasoning:
                // a database whose key was minted here but whose rows were
                // encrypted elsewhere drew a green "High protection" footer
                // while every single row had fallen back to its Steam account
                // name on screen. The key was fine; nothing else was.
                //
                // Reported as damage, NOT as "this database belongs to
                // another Windows account". A whole database that does belong
                // to another account fails earlier, on the key in `secrets`,
                // and never reaches here. What reaches here is individual
                // rows: tampered ciphertext, or values that arrived from
                // somewhere else. Re-keying is not the remedy, and claiming
                // it is put a button on screen that could only ever fail.
                if (_lastReadHadUnreadableRows)
                    return MetadataProtectionState.SomeRecordsUnreadable;

                // Below unreadable rows, which risk losing data, and above
                // ProtectedButOldTextMayRemain, which is about discarded
                // copies rather than a live value. Reporting Protected here
                // is the precise failure that let an encrypted-looking file
                // carry a readable alias with a green badge over it.
                if (_rowsLeftInPlainText > 0)
                    return MetadataProtectionState.SomeRecordsStillPlainText;

                return _oldTextMayRemain
                    ? MetadataProtectionState.ProtectedButOldTextMayRemain
                    : MetadataProtectionState.Protected;
            }
        }
    }

    /// <summary>
    /// Opens this database's key and, on a version-1 file, rewrites every row
    /// with its alias, group and notes protected.
    ///
    /// <para>The rewrite and the version bump are <b>one transaction</b>, so an
    /// interruption leaves a version-1 database with plaintext rows -- exactly
    /// what it started as -- rather than a half-protected one. There is no
    /// state in between for a crash to land in.</para>
    ///
    /// <para>If protection is unavailable the migration does not run and the
    /// database stays at version 1, readable. An unprotected database is a
    /// worse outcome than a protected one; a destroyed database is worse than
    /// both, and refusing to open at all would be worse than either.</para>
    /// </summary>
    private void ProtectMetadata()
    {
        try
        {
            _protection = MetadataProtection.Open(
                _connection,
                _dataProtector,
                sql =>
                {
                    using var cmd = _connection.CreateCommand();
                    cmd.CommandText = sql;
                    var value = cmd.ExecuteScalar();
                    return value is DBNull ? null : value;
                },
                key =>
                {
                    using var cmd = _connection.CreateCommand();
                    cmd.CommandText =
                        "INSERT OR REPLACE INTO secrets(name, value) VALUES ('alias-index-key-v1', $v)";
                    cmd.Parameters.AddWithValue("$v", key);
                    cmd.ExecuteNonQuery();
                });

            ProtectionProblem = _protection.UnusableBecause;

            if (!_protection.Usable) return;

            if (SchemaVersion() >= CurrentSchemaVersion)
            {
                // A scrub that failed on an earlier launch. The records are
                // encrypted, but old plaintext may still be sitting in free
                // pages, so try again -- and keep saying so until it works.
                //
                // Also true of a file that has never recorded a COMPLETE
                // scrub: builds up to 1.0.2 could stop between encrypting and
                // scrubbing without leaving a note, and they never confirmed
                // the final checkpoint. Such a file gets one scrub, once.
                if (ScrubIsOwed())
                {
                    _oldTextMayRemain = true;
                    ProtectionProblem =
                        "Older copies of the text may still be inside the file: it is not confirmed "
                        + "that the free space was rewritten after this database was encrypted.";
                    ScrubFreeSpace();
                }

                // A record written in the clear INTO an encrypted file. The
                // migration cannot reach these: it only runs below the
                // current version, and this file is already at it.
                RepairUnprotectedRows();

                return;
            }

            MigrateToProtectedMetadata();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Opening the store must not fail because protection could not be
            // set up. The records are the point; the encryption is a property
            // of how they are held.
            ProtectionProblem = "Protection could not be set up: " + ex.GetType().Name;
            _protection = MetadataProtection.None(_dataProtector);
        }
    }

    /// <summary>
    /// Replaces this database's key with a fresh one, after the old key has
    /// turned out to be unopenable here, and writes a placeholder into every
    /// field that could not be read.
    ///
    /// <para><b>This destroys the unreadable aliases, groups and notes.</b>
    /// It exists because the alternative is worse: without it, a database
    /// restored under a different Windows user is read-only for ever, with no
    /// way back short of deleting the file and every record in it. It takes a
    /// backup first, so the ciphertext is still on disk afterwards for anyone
    /// who later signs in as the original user.</para>
    ///
    /// <para>That backup is at <paramref name="backupPath"/> and is NOT part
    /// of the `.bak` rotation: the rotation globs `accounts.db.bak*`, and
    /// this file is deliberately outside it, because a rotation would age
    /// out the one copy of the old user's data. Nothing deletes it, so the
    /// caller must tell the user where it is -- an earlier version of this
    /// comment claimed the rotation handled it, which was wrong in both
    /// directions.</para>
    ///
    /// <para>It is never automatic. Doing this silently would wipe the
    /// aliases of someone who had simply opened the wrong profile by
    /// accident, which is the single most likely way to arrive here.</para>
    /// </summary>
    /// <param name="backupPath">Where to put the backup taken first.</param>
    /// <returns>How many rows had a field replaced.</returns>
    public int StartAgainOnThisMachine(string backupPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupPath);

        if (_protection.Usable)
            throw new InvalidOperationException(
                "This database's key opens here; there is nothing to start again from.");

        // Checked BEFORE the backup, so a refused call costs nothing. This
        // method ends by stamping the file at CurrentSchemaVersion, which
        // on a newer file is a DOWNGRADE -- it would re-key and relabel a
        // database this build does not understand, which is precisely the
        // damage NewerDatabaseVersionException exists to refuse. The guard
        // on Save did not cover it, because this path does not go through
        // GuardWrite.
        RefuseIfWrittenByANewerVersion();

        // Before anything is overwritten. If this throws, nothing has changed.
        BackupTo(backupPath);

        lock (_gate)
        {
            var replaced = 0;

            // The field is only moved to the new key once the transaction has
            // COMMITTED. It used to be assigned inside, and a rollback does
            // not undo a field: the database kept the old key while this
            // object held the new one, so every record added afterwards was
            // encrypted with a key that was never stored and came back
            // undecryptable after the next restart -- while the user was
            // told "Nothing was changed".
            var previous = _protection;
            var committed = false;

            try
            {
                InTransaction(() =>
                {
                    Execute("DELETE FROM secrets WHERE name = 'alias-index-key-v1'");

                    var fresh = RandomNumberGenerator.GetBytes(32);
                    using (var put = _connection.CreateCommand())
                    {
                        put.CommandText =
                            "INSERT INTO secrets(name, value) VALUES ('alias-index-key-v1', $v)";
                        put.Parameters.AddWithValue("$v", _dataProtector.Protect(fresh));
                        put.ExecuteNonQuery();
                    }

                    _protection = MetadataProtection.Open(
                        _connection, _dataProtector,
                        sql =>
                        {
                            using var c = _connection.CreateCommand();
                            c.CommandText = sql;
                            var v = c.ExecuteScalar();
                            return v is DBNull ? null : v;
                        },
                        _ => { });

                    // Every row, not only the protected ones. An earlier version
                    // skipped rows whose alias had no marker, meaning to leave a
                    // readable version-1 row alone -- but it then stamped the
                    // file as version 2 regardless, so those rows stayed in
                    // PLAIN TEXT inside a database the footer called encrypted,
                    // and the migration (which only runs below version 2) could
                    // never come back for them. Readable rows keep their values
                    // and get encrypted; unreadable ones get a placeholder.
                    var rows = new List<(string Id, string? Name, string Alias,
                                         string? Group, string? Notes, bool Locked)>();
                    using (var read = _connection.CreateCommand())
                    {
                        read.CommandText =
                            "SELECT id, account_name, alias, group_name, notes FROM accounts";
                        using var reader = read.ExecuteReader();
                        while (reader.Read())
                        {
                            var rawAlias = reader.GetString(2);
                            var rawGroup = reader.IsDBNull(3) ? null : reader.GetString(3);
                            var rawNotes = reader.IsDBNull(4) ? null : reader.GetString(4);

                            // A row counts as locked only when decryption is
                            // actually ATTEMPTED and fails. This used to be
                            // MetadataProtection.IsProtected(alias) -- a test of
                            // the marker and nothing else -- so every encrypted
                            // value was declared beyond saving without once
                            // trying to open it, and the placeholder branch below
                            // then threw it away. When only the alias INDEX key
                            // was damaged, the field values decrypted perfectly
                            // and were destroyed anyway, by the very button
                            // offered to rescue them.
                            //
                            // Carry the DECRYPTED value forward, so a value that
                            // does open is re-encrypted under the new key rather
                            // than discarded. Group and notes are each judged on
                            // their own: a readable note must not be lost
                            // because the alias beside it was not.
                            var alias = _protection.Unprotect(rawAlias, out var aliasLocked)
                                        ?? rawAlias;
                            var group = _protection.Unprotect(rawGroup, out var groupLocked);
                            var notes = _protection.Unprotect(rawNotes, out var notesLocked);

                            rows.Add((
                                reader.GetString(0),
                                reader.IsDBNull(1) ? null : reader.GetString(1),
                                aliasLocked ? rawAlias : alias,
                                groupLocked ? null : group,
                                notesLocked ? null : notes,
                                aliasLocked));
                        }
                    }

                    // The alias index is UNIQUE, and two accounts can carry the
                    // same Steam account name in a damaged file. Without this the
                    // second placeholder would violate the index and roll the
                    // whole transaction back, leaving the user stuck at exactly
                    // the point this method exists to get them past.
                    var used = new HashSet<string>(StringComparer.Ordinal);

                    foreach (var (id, name, oldAlias, oldGroup, oldNotes, locked) in rows)
                    {
                        var shortId = Guid.Parse(id).ToString("N")[..8];

                        string alias;
                        string? group;
                        string? notes;

                        if (locked)
                        {
                            // Encrypted under the old key: nothing to carry over.
                            alias = name is { Length: > 0 } ? name : "account " + shortId;
                            group = null;
                            notes = null;
                            replaced++;
                        }
                        else
                        {
                            // Readable. Keep what the user typed and encrypt it
                            // under the new key. The values arriving here have
                            // already been through Unprotect above, so anything
                            // that could be opened was opened; a group or note
                            // that genuinely would not decrypt is already null.
                            //
                            // FromPlaintext, exactly as the migration does: a
                            // value escaped because it looked like ciphertext
                            // must be encrypted as what the user typed, not
                            // with the escape baked in permanently.
                            alias = MetadataProtection.FromPlaintext(oldAlias)!;
                            group = MetadataProtection.FromPlaintext(oldGroup);
                            notes = MetadataProtection.FromPlaintext(oldNotes);
                        }

                        if (!used.Add(_protection.AliasIndex(alias)))
                        {
                            alias = $"{alias} ({shortId})";
                            used.Add(_protection.AliasIndex(alias));
                        }

                        using var write = _connection.CreateCommand();
                        write.CommandText = """
                            UPDATE accounts
                               SET alias = $alias, alias_key = $key,
                                   group_name = $group, notes = $notes
                             WHERE id = $id
                            """;
                        write.Parameters.AddWithValue("$alias", _protection.Protect(alias)!);
                        write.Parameters.AddWithValue("$key", _protection.AliasIndex(alias));
                        write.Parameters.AddWithValue(
                            "$group", (object?)_protection.Protect(group) ?? DBNull.Value);
                        write.Parameters.AddWithValue(
                            "$notes", (object?)_protection.Protect(notes) ?? DBNull.Value);
                        write.Parameters.AddWithValue("$id", id);
                        write.ExecuteNonQuery();
                    }

                    Execute($"UPDATE schema_version SET version = {CurrentSchemaVersion}");
                    OweScrub();
                });

                committed = true;
            }
            finally
            {
                // Rolled back: the stored key is still the old one, so this
                // object must go back to matching it.
                if (!committed) _protection = previous;
            }

            // Set BEFORE the scrub, not after: assigning it afterwards
            // overwrote a scrub failure's reason with null, so the one run
            // that most needs to report a problem reported none.
            ProtectionProblem = _protection.UnusableBecause;

            // The old user's ciphertext is in the free list now. The backup
            // taken above is the copy that keeps it; this file should not.
            ScrubFreeSpace();

            return replaced;
        }
    }

    /// <summary>
    /// How many records are still held in plain text inside an encrypted
    /// file after <see cref="RepairUnprotectedRows"/> has run. Read by
    /// <see cref="ProtectionState"/>; zero on every healthy database.
    /// </summary>
    private int _rowsLeftInPlainText;

    /// <summary>
    /// True when a failure is another process holding the write lock, rather
    /// than something about this particular row.
    /// </summary>
    private static bool IsBusyOrLocked(Exception ex) =>
        ex is SqliteException { SqliteErrorCode: 5 or 6 }
        || (ex.InnerException is SqliteException { SqliteErrorCode: 5 or 6 });

    private static bool IsPlainTextValue(string? stored) =>
        stored is not null && !MetadataProtection.IsProtected(stored);

    /// <summary>
    /// The value to store for a field that may or may not already be
    /// protected. An already-protected value is returned untouched, because
    /// protecting it twice would make it unreadable.
    /// </summary>
    private string? Reprotected(string? stored) =>
        stored is null ? null
        : MetadataProtection.IsProtected(stored) ? stored
        : _protection.Protect(MetadataProtection.FromPlaintext(stored));

    /// <summary>
    /// Encrypts records that are sitting in PLAIN TEXT inside a file already
    /// stamped at the current version.
    ///
    /// <para><b>How a database gets into this state.</b> The schema version
    /// guard stops new code opening a file from the future; nothing stops an
    /// OLD build opening a file from the present. A build from before
    /// metadata protection existed does not know the file is encrypted, so it
    /// writes a record the old way -- plaintext alias, and an
    /// <c>alias_key</c> that is the uppercased alias rather than an HMAC --
    /// into a version-2 file, under a footer claiming encryption. Observed on
    /// a real user's database on 2026-12-16, not hypothesised.</para>
    ///
    /// <para>The migration cannot cover this: it runs only when the file is
    /// BELOW the current version, and this file is already at it.</para>
    ///
    /// <para><b>One row at a time, each in its own transaction.</b> The old
    /// build checked uniqueness against plaintext keys, so it could store an
    /// alias that duplicates one already encrypted here. Recomputing that
    /// row's HMAC then collides on <c>ux_accounts_alias_key</c>. A single
    /// transaction would lose every other repair to that one collision, so
    /// each row stands alone: a row that cannot be repaired is counted and
    /// left exactly as it was, and <see cref="ProtectionState"/> stops
    /// claiming protection. Never abort the open, and never drop the row --
    /// a readable alias in the clear is a smaller harm than a deleted
    /// record.</para>
    ///
    /// <para><b>Known blind spot, deliberately not chased.</b> A plaintext
    /// alias that happens to begin with the ciphertext marker is
    /// indistinguishable from real ciphertext here, so it is left alone and
    /// reads as unreadable. Current code can never create one -- it escapes
    /// such values on write -- so only a build older than that escape can,
    /// and it is the same build this method exists to clean up after.</para>
    /// </summary>
    private void RepairUnprotectedRows()
    {
        lock (_gate)
        {
            var damaged = new List<(string Id, string Alias, string? Key, string? Group, string? Notes)>();

            using (var read = _connection.CreateCommand())
            {
                read.CommandText = "SELECT id, alias, alias_key, group_name, notes FROM accounts";

                // Capped, like the scrub's. busy_timeout does NOT govern
                // this: Microsoft.Data.Sqlite retries a busy statement until
                // CommandTimeout, which defaults to thirty seconds. This runs
                // at startup, on the UI thread, inside the gate.
                read.CommandTimeout = 5;
                using var reader = read.ExecuteReader();
                while (reader.Read())
                {
                    var alias = reader.GetString(1);
                    var key = reader.IsDBNull(2) ? null : reader.GetString(2);
                    var group = reader.IsDBNull(3) ? null : reader.GetString(3);
                    var notes = reader.IsDBNull(4) ? null : reader.GetString(4);

                    if (IsPlainTextValue(alias) || IsPlainTextValue(group) || IsPlainTextValue(notes))
                        damaged.Add((reader.GetString(0), alias, key, group, notes));
                }
            }

            _rowsLeftInPlainText = 0;
            if (damaged.Count == 0) return;

            var repaired = 0;
            for (var i = 0; i < damaged.Count; i++)
            {
                var (id, rawAlias, rawKey, rawGroup, rawNotes) = damaged[i];
                try
                {
                    InTransaction(() =>
                    {
                        // Only recomputable when the alias itself was in the
                        // clear: that is the only case where its true value
                        // is known here without a decryption.
                        var key = IsPlainTextValue(rawAlias)
                            ? _protection.AliasIndex(MetadataProtection.FromPlaintext(rawAlias)!)
                            : rawKey;

                        using var write = _connection.CreateCommand();
                        write.CommandText = """
                            UPDATE accounts
                               SET alias = $alias, alias_key = $key,
                                   group_name = $group, notes = $notes
                             WHERE id = $id
                            """;
                        write.Parameters.AddWithValue("$alias", Reprotected(rawAlias)!);
                        write.Parameters.AddWithValue("$key", (object?)key ?? DBNull.Value);
                        write.Parameters.AddWithValue("$group", (object?)Reprotected(rawGroup) ?? DBNull.Value);
                        write.Parameters.AddWithValue("$notes", (object?)Reprotected(rawNotes) ?? DBNull.Value);
                        write.Parameters.AddWithValue("$id", id);
                        write.CommandTimeout = 5;
                        write.ExecuteNonQuery();
                        OweScrub();
                    });
                    repaired++;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
                {
                    if (IsBusyOrLocked(ex))
                    {
                        // Another instance holds the write lock -- and three
                        // SAV processes at once is an observed state, not a
                        // hypothetical. Every remaining row would wait out
                        // its own five seconds before failing the same way,
                        // so stop and count the rest. The next launch
                        // retries, and the footer says what is still true in
                        // the meantime.
                        _rowsLeftInPlainText += damaged.Count - i;
                        break;
                    }

                    // Counted, not thrown. The commonest cause is the alias
                    // collision described above, and the record is still
                    // whole and readable -- just not yet encrypted.
                    _rowsLeftInPlainText++;
                }
            }

            // Only after a repair, and only if one landed: the plaintext the
            // UPDATE displaced can be in pages this rewrites, and in an
            // uncheckpointed log that nothing else truncates while SAV holds
            // the file open. Skipping it when nothing changed keeps an
            // ordinary launch off the VACUUM path.
            if (repaired > 0) ScrubFreeSpace();

            // AFTER the scrub, never before. A successful ScrubFreeSpace
            // sets ProtectionProblem to null, so setting the message first
            // left the footer in a state with no reason behind it -- and
            // ProtectionProblem is the footer's tooltip, so the explanation
            // simply vanished. The "missing producer" trap, one more time.
            if (_rowsLeftInPlainText > 0) ProtectionProblem = PlainTextRowsProblem();
        }
    }

    private string PlainTextRowsProblem() =>
        _rowsLeftInPlainText
        + " record(s) are still stored as plain text inside this encrypted database, "
        + "and could not be encrypted automatically. The most likely reason is that "
        + "the name on such a record is already used by another account.";

    private void MigrateToProtectedMetadata()
    {
        lock (_gate)
        {
            InTransaction(() =>
            {
                var rows = new List<(string Id, string Alias, string? Group, string? Notes)>();

                using (var read = _connection.CreateCommand())
                {
                    read.CommandText = "SELECT id, alias, group_name, notes FROM accounts";
                    using var reader = read.ExecuteReader();
                    while (reader.Read())
                    {
                        rows.Add((
                            reader.GetString(0),
                            reader.GetString(1),
                            reader.IsDBNull(2) ? null : reader.GetString(2),
                            reader.IsDBNull(3) ? null : reader.GetString(3)));
                    }
                }

                foreach (var (id, rawAlias, rawGroup, rawNotes) in rows)
                {
                    // Unescape first: a value escaped as plaintext must be
                    // encrypted as what the user typed, not with the escape
                    // baked into it.
                    var alias = MetadataProtection.FromPlaintext(rawAlias)!;
                    var group = MetadataProtection.FromPlaintext(rawGroup);
                    var notes = MetadataProtection.FromPlaintext(rawNotes);

                    // There is deliberately NO "already protected, skip it"
                    // check here, and removing it fixed real data loss.
                    //
                    // A version-1 database holds no ciphertext by
                    // definition, so a value that merely starts with the
                    // marker is the user's own text -- from a build older
                    // than the escape below. Skipping those rows left them
                    // in plain text inside a file stamped version 2, where
                    // the migration could never return for them, and every
                    // read then tried to decrypt the user's words and
                    // reported the record unreadable. Found by migrating a
                    // realistic database, not by a unit test.
                    //
                    // The two states the old check was written for cannot
                    // occur: an interrupted migration rolls back whole (it
                    // is one transaction), and a file from a newer build
                    // has a version above CurrentSchemaVersion, so this
                    // method is never called for it.

                    using var write = _connection.CreateCommand();
                    write.CommandText = """
                        UPDATE accounts
                           SET alias = $alias, alias_key = $key,
                               group_name = $group, notes = $notes
                         WHERE id = $id
                        """;
                    write.Parameters.AddWithValue("$alias", _protection.Protect(alias)!);
                    write.Parameters.AddWithValue("$key", _protection.AliasIndex(alias));
                    write.Parameters.AddWithValue("$group", _protection.Protect(group) ?? (object)DBNull.Value);
                    write.Parameters.AddWithValue("$notes", _protection.Protect(notes) ?? (object)DBNull.Value);
                    write.Parameters.AddWithValue("$id", id);
                    write.ExecuteNonQuery();
                }

                Execute($"UPDATE schema_version SET version = {CurrentSchemaVersion}");
                OweScrub();
            });

            ScrubFreeSpace();
        }
    }

    /// <summary>
    /// Rebuilds the file so that no trace of the pre-migration plaintext is
    /// left in it.
    ///
    /// <para><c>secure_delete</c> covers pages freed from here on, but it
    /// cannot do anything about what was already written before this build
    /// ever opened the file -- an existing database arrives with its aliases,
    /// groups and notes in the clear across pages that the migration's
    /// UPDATEs then abandon rather than overwrite. Checkpointing the
    /// write-ahead log and then VACUUMing rewrites the whole file from the
    /// live rows, so the abandoned pages do not survive into it.</para>
    ///
    /// <para><b>The second checkpoint is the one that finishes the job.</b>
    /// In WAL mode VACUUM writes the rebuilt file to the <c>-wal</c>; until
    /// those pages are copied back, the main file still holds every freed
    /// page of plaintext, and it stays that way for as long as SAV is open.
    /// Up to 1.0.3's first candidate the scrub was called finished right after
    /// the VACUUM. An independent review found that, and
    /// <c>ScrubCompletionTests</c> pins it by scanning the file while the store
    /// is still open.</para>
    ///
    /// <para>What this does NOT promise: that nothing survives on the drive.
    /// Space the file gave back, SSD wear levelling, volume snapshots and
    /// backups made earlier are all outside a database's reach.</para>
    ///
    /// <para>VACUUM cannot run inside a transaction, so it is deliberately
    /// outside the one above. If it fails, the records are safe and
    /// encrypted; only the old free pages remain, so it is reported rather
    /// than thrown.</para>
    /// </summary>
    internal void ScrubFreeSpace()
    {
        _onScrubStep?.Invoke(ScrubStep.Starting);
        try
        {
            // Capped. busy_timeout does not govern these: Microsoft.Data.Sqlite
            // keeps retrying a busy statement until CommandTimeout, which
            // defaults to THIRTY SECONDS each. With another process holding
            // the database open for writing, the two together froze for over
            // a minute -- at startup, on the UI thread. Five seconds is long
            // enough for a passing lock and short enough not to look hung;
            // failing just means the scrub is owed and retried next launch.
            TruncateLog();
            _onScrubStep?.Invoke(ScrubStep.BeforeRewrite);
            Execute("VACUUM", timeoutSeconds: 5);
            TruncateLog();
            _oldTextMayRemain = false;
            ProtectionProblem = null;
            RecordScrubComplete();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            _oldTextMayRemain = true;
            ProtectionProblem =
                "The database was encrypted, but its free space could not be rewritten ("
                + ex.GetType().Name + "), so older copies of the text may remain inside the file.";

            // Recorded in the file, not just in this object: a failed scrub has
            // to outlive the process that failed it. The write that displaced
            // the plaintext has normally left this note already, in its own
            // transaction; this covers a scrub that nothing owed.
            RememberScrubOwed();
        }
    }

    /// <summary>
    /// Empties the write-ahead log, or throws.
    ///
    /// <para><c>PRAGMA wal_checkpoint(TRUNCATE)</c> does NOT fail when it is
    /// blocked. It returns a row whose first column, <c>busy</c>, is 1, and
    /// leaves the log exactly as it was. Run through <c>ExecuteNonQuery</c>,
    /// that row was discarded, so a blocked checkpoint counted as a scrub that
    /// worked: the owed note was cleared and the footer said "High protection"
    /// over a <c>-wal</c> still holding the plaintext the scrub existed to
    /// remove. Any other connection to the file can block it for a moment --
    /// another SAV, a backup, a pooled handle being closed -- which is why the
    /// test that measures the log failed only sometimes, and only under the
    /// full parallel suite.</para>
    ///
    /// <para>One attempt, no loop of its own. For a TRUNCATE checkpoint SQLite
    /// already calls the busy handler while it waits for readers, so
    /// <c>busy_timeout</c> (3 s) has done the waiting by the time
    /// <c>busy = 1</c> comes back; retrying here would only lengthen a startup
    /// freeze on the UI thread. Still busy means this throws, and the caller
    /// records the scrub as owed and retries it on the next launch.</para>
    /// </summary>
    private void TruncateLog()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        cmd.CommandTimeout = 5;
        using var row = cmd.ExecuteReader();
        if (!row.Read() || row.GetInt64(0) != 0)
            throw new IOException(
                "The write-ahead log could not be emptied: another connection was using the database.");
    }

    private const string ScrubOwedKey = "scrub-owed-v1";

    private readonly Action<ScrubStep>? _onScrubStep;

    /// <summary>The points a test can stop at; see the internal constructor.</summary>
    internal enum ScrubStep
    {
        /// <summary>The encrypted rows are committed; nothing has been scrubbed.</summary>
        Starting,
        /// <summary>The log is empty; the file has not been rewritten.</summary>
        BeforeRewrite,
    }

    /// <summary>
    /// Present once a scrub has run to its end, final checkpoint included.
    /// Its absence is what tells a file last written by an older build.
    /// </summary>
    private const string ScrubCompleteKey = "scrub-complete-v1";

    /// <summary>
    /// Records that a scrub is owed. <b>Call it inside the transaction that
    /// displaces the plaintext</b>, and let it throw: the two facts "these
    /// rows are encrypted now" and "their old text still has to go" must reach
    /// the disk together or not at all. Recorded only when a scrub failed, a
    /// process killed before the scrub left a file that looked finished.
    /// </summary>
    private void OweScrub()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO secrets(name, value) VALUES ($n, zeroblob(0))";
        cmd.Parameters.AddWithValue("$n", ScrubOwedKey);
        cmd.CommandTimeout = 5;
        cmd.ExecuteNonQuery();
    }

    /// <summary><see cref="OweScrub"/> for a scrub that has just failed, where a second failure must not escape.</summary>
    private void RememberScrubOwed()
    {
        try { OweScrub(); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Nothing more to do: the in-memory flag still reports it for
            // this session.
        }
    }

    /// <summary>Only after the final checkpoint succeeded. One transaction, so both facts or neither.</summary>
    private void RecordScrubComplete()
    {
        try
        {
            InTransaction(() =>
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    DELETE FROM secrets WHERE name = $owed;
                    INSERT OR REPLACE INTO secrets(name, value) VALUES ($done, zeroblob(0));
                    """;
                cmd.Parameters.AddWithValue("$owed", ScrubOwedKey);
                cmd.Parameters.AddWithValue("$done", ScrubCompleteKey);
                cmd.CommandTimeout = 5;
                cmd.ExecuteNonQuery();
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Leaving the note behind only costs another scrub attempt.
        }
    }

    /// <summary>
    /// Whether old plaintext may still be in the file. A question that cannot
    /// be answered is answered "yes": the cost of that is one more scrub, and
    /// the cost of "no" is a false claim of protection.
    /// </summary>
    private bool ScrubIsOwed()
    {
        try
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT name FROM secrets WHERE name IN ($owed, $done)";
            cmd.Parameters.AddWithValue("$owed", ScrubOwedKey);
            cmd.Parameters.AddWithValue("$done", ScrubCompleteKey);
            cmd.CommandTimeout = 5;
            bool owed = false, done = false;
            using (var row = cmd.ExecuteReader())
                while (row.Read())
                    if (row.GetString(0) == ScrubOwedKey) owed = true; else done = true;

            // A file from a newer build is not this build's to judge or stamp.
            return owed || (!done && !WrittenByANewerVersion);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return true;
        }
    }

    /// <summary>
    /// For a write that is about to replace or remove a record: if that record
    /// is still held in plain text, its old text is about to be displaced, so
    /// a scrub is owed. Inside the write's transaction. Costs nothing on a
    /// healthy database, where no such record exists.
    /// </summary>
    private bool OweScrubIfPlainText(params Guid[] ids)
    {
        if (_rowsLeftInPlainText == 0) return false;
        foreach (var id in ids)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT alias, group_name, notes FROM accounts WHERE id = $id COLLATE NOCASE";
            cmd.Parameters.AddWithValue("$id", id.ToString("D"));
            using var row = cmd.ExecuteReader();
            if (!row.Read()) continue;
            for (var i = 0; i < 3; i++)
            {
                if (row.IsDBNull(i) || !IsPlainTextValue(row.GetString(i))) continue;
                row.Close();
                OweScrub();
                return true;
            }
        }
        return false;
    }

    /// <summary>After such a write: scrub, then say again what is still true.</summary>
    private void AfterPlainTextWrite(bool displaced)
    {
        // The recount comes second because a successful scrub clears the
        // reason, and a record that is still in the clear needs one.
        if (displaced) ScrubFreeSpace();
        if (_rowsLeftInPlainText > 0) RecountPlainTextRows();
    }

    // ------------------------------------------------------------------ reads

    public IReadOnlyList<AccountRecord> List(bool includeArchived = true)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, steam_id64, account_name, alias, group_name, favorite, archived,
                       color, notes, last_verified_login, created, updated
                FROM accounts
                """;

            // The filter is applied BELOW, in memory, not in SQL. It used to
            // be " WHERE archived = 0" here, which made the unreadable-row
            // count -- and therefore the footer's protection state -- depend
            // on what the caller happened to ask for. A view filtered to
            // unarchived accounts would have quietly stopped reporting a
            // damaged archived row. Every caller passes the default today,
            // so this was latent rather than live; it is the kind of latent
            // that becomes live the first time someone adds a filter.
            // Reading every row costs nothing extra: the sort is in memory
            // already, because the alias is ciphertext in SQL.

            // Deliberately NOT "ORDER BY alias COLLATE NOCASE" any more. With
            // the alias encrypted, SQL would be sorting base64 ciphertext,
            // which is an arbitrary order that looks like a real one. The sort
            // happens below, on the decrypted values.

            using var reader = cmd.ExecuteReader();
            var rows = new List<AccountRecord>();
            var unreadable = 0;

            while (reader.Read())
            {
                // Read() parses GUIDs, SteamID64s and three timestamps, any of
                // which throws on a row that has been corrupted or edited by
                // hand. One such row used to take the whole list with it: the
                // exception escaped List(), the shell caught it and showed an
                // empty account list, and CheckHealth went on reporting "ok"
                // because integrity_check passes on a structurally sound
                // database holding a nonsense value. Losing one row is bad;
                // being shown none of them, with nothing saying why, invites
                // the user to start adding their accounts again over the top.
                try { rows.Add(Read(reader)); }
                catch (Exception ex) when (ex is FormatException or OverflowException
                                              or ArgumentException or InvalidCastException)
                {
                    unreadable++;
                }
            }

            UnreadableRows = unreadable;

            // Counted separately from `unreadable`, and deliberately so.
            // `UnreadableRows` means "this row would not parse at all" --
            // a corrupt timestamp or SteamID. This means "the row is fine,
            // but the words the user typed into it will not decrypt here".
            // They need different numbers because they need different
            // responses: the first is damage, the second is a key.
            ProtectedRowsUnreadable = rows.Count(r => r.ProtectedFieldsUnreadable);
            _lastReadHadUnreadableRows = ProtectedRowsUnreadable > 0;

            return rows
                .Where(r => includeArchived || !r.Archived)
                .OrderByDescending(r => r.Favorite)
                .ThenBy(r => r.Alias, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(r => r.Id)
                .ToList();
        }
    }

    /// <summary>
    /// How many rows the last <see cref="List"/> call could not parse. Surfaced
    /// so the UI can say the list is incomplete rather than quietly shortening
    /// it; <see cref="CheckHealth"/> cannot detect this, because the database is
    /// structurally intact and only a value inside it is nonsense.
    /// </summary>
    public int UnreadableRows { get; private set; }

    /// <summary>
    /// How many rows the last <see cref="List"/> returned whole but could not
    /// decrypt the alias, group or notes of. Distinct from
    /// <see cref="UnreadableRows"/>, which counts rows that would not parse.
    /// </summary>
    public int ProtectedRowsUnreadable { get; private set; }

    public AccountRecord? Get(Guid id)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT id, steam_id64, account_name, alias, group_name, favorite, archived,
                       color, notes, last_verified_login, created, updated
                FROM accounts WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$id", id.ToString("D"));
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? Read(reader) : null;
        }
    }

    public int Count()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM accounts";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    /// <summary>
    /// Maps one row, decrypting the three protected columns.
    ///
    /// <para>A row whose protected fields will not open is still returned. It
    /// keeps its id, its Steam account name, its favourite and archived flags
    /// and its dates, and it is flagged
    /// <see cref="AccountRecord.ProtectedFieldsUnreadable"/>. The alias falls
    /// back to the Steam account name, or to a short form of the id when there
    /// is none, because the column is NOT NULL and
    /// <see cref="AccountRecord.Validated"/> requires one -- but the fallback
    /// is a label for the interface, not a value that may be saved. Saving
    /// such a record is refused: writing the placeholder back would destroy
    /// the only copy of what the user actually typed.</para>
    /// </summary>
    private AccountRecord Read(SqliteDataReader r)
    {
        var id = Guid.Parse(r.GetString(0));
        var accountName = r.IsDBNull(2) ? null : r.GetString(2);

        var alias = _protection.Unprotect(r.GetString(3), out var aliasLost);
        var group = _protection.Unprotect(r.IsDBNull(4) ? null : r.GetString(4), out var groupLost);
        var notes = _protection.Unprotect(r.IsDBNull(8) ? null : r.GetString(8), out var notesLost);

        var lost = aliasLost || groupLost || notesLost;

        return new AccountRecord
        {
            Id = id,
            Identity = r.IsDBNull(1) ? null : SteamIdentity.FromSteamId64(ulong.Parse(r.GetString(1))),
            AccountName = accountName,
            Alias = alias ?? (accountName is { Length: > 0 }
                ? accountName
                : "account " + id.ToString("N")[..8]),
            Group = group,
            Favorite = r.GetInt32(5) != 0,
            Archived = r.GetInt32(6) != 0,
            Color = r.IsDBNull(7) ? null : r.GetString(7),
            Notes = notes,
            LastVerifiedLogin = r.IsDBNull(9) ? null : DateTimeOffset.Parse(r.GetString(9)),
            Created = DateTimeOffset.Parse(r.GetString(10)),
            Updated = DateTimeOffset.Parse(r.GetString(11)),
            ProtectedFieldsUnreadable = lost,
        };
    }

    // ----------------------------------------------------------------- writes

    /// <summary>Inserts or updates a record. Throws if the alias collides with a different record.</summary>
    public void Save(AccountRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        GuardWrite(record);
        var row = record.Validated() with { Updated = DateTimeOffset.UtcNow };

        lock (_gate)
        {
            var displaced = false;
            InTransaction(() =>
            {
                using var check = _connection.CreateCommand();
                check.CommandText = "SELECT COUNT(*) FROM accounts WHERE alias_key = $key AND id <> $id";
                check.Parameters.AddWithValue("$key", AliasIndexFor(row));
                check.Parameters.AddWithValue("$id", row.Id.ToString("D"));
                if (Convert.ToInt64(check.ExecuteScalar()) > 0)
                    throw new DuplicateAliasException(row.Alias);

                displaced = OweScrubIfPlainText(row.Id);
                Upsert(row, onlyNew: false);
            });

            // The leftover count is taken when the file opens, and the one
            // thing the user can do about it -- rename the row whose name
            // was already taken -- happens here. Without this the footer
            // kept saying "Partly unprotected" until the app was restarted,
            // over a file that had just become fully encrypted. Only when
            // there is something to clear, so an ordinary save does not pay
            // for a query it cannot need.
            AfterPlainTextWrite(displaced);
        }
    }

    /// <summary>
    /// Re-counts the records still held in plain text. Reads the three
    /// protected columns raw and decrypts nothing, so it costs one query
    /// rather than three DPAPI calls per record.
    /// </summary>
    private void RecountPlainTextRows()
    {
        try
        {
            var left = 0;
            using (var read = _connection.CreateCommand())
            {
                read.CommandText = "SELECT alias, group_name, notes FROM accounts";
                read.CommandTimeout = 5;
                using var reader = read.ExecuteReader();
                while (reader.Read())
                {
                    var alias = reader.GetString(0);
                    var group = reader.IsDBNull(1) ? null : reader.GetString(1);
                    var notes = reader.IsDBNull(2) ? null : reader.GetString(2);
                    if (IsPlainTextValue(alias) || IsPlainTextValue(group) || IsPlainTextValue(notes))
                        left++;
                }
            }

            _rowsLeftInPlainText = left;
            if (left > 0) ProtectionProblem = PlainTextRowsProblem();
            else if (!_oldTextMayRemain) ProtectionProblem = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // The save itself succeeded. Leaving the old count in place
            // over-reports rather than under-reports, which is the safe
            // direction for a claim about encryption.
        }
    }

    public bool Delete(Guid id)
    {
        // Delete bypassed GuardWrite entirely, so a database written by a
        // NEWER build could be read-only for edits and still have whole
        // records removed from it. Of the three writers that skip GuardWrite
        // (this, RecordSwitch and TrimHistory) only this one destroys a
        // record, which is why it gets the guard and the two history writers
        // get the limitation written down instead.
        RefuseIfWrittenByANewerVersion();

        lock (_gate)
        {
            var displaced = false;
            var gone = InTransaction(() =>
            {
                displaced = OweScrubIfPlainText(id);
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "DELETE FROM accounts WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id.ToString("D"));
                return cmd.ExecuteNonQuery() > 0;
            });
            AfterPlainTextWrite(displaced);
            return gone;
        }
    }

    // ------------------------------------------- unlinked records (1.0.1)
    //
    // Records that name no Steam account -- the three imported from the old
    // preview's catalog.json are the real case -- can be linked to an
    // account, merged into the record an account already has, or deleted.
    // Each of the three re-checks, INSIDE its own transaction, that the
    // database still looks the way the user was shown it. A button that is
    // only enabled for unlinked rows is a courtesy; these checks are the
    // guard, because every path meets here and the tray menu, a stale
    // dialog or a second window would not meet the button.

    /// <summary>
    /// Saves <paramref name="linked"/> -- a record that named no Steam account
    /// and now names one -- in place of the unlinked row with the same id.
    ///
    /// <para>Refused when the row is gone or already names an account, and
    /// when ANY other record already names the same AccountID or login name:
    /// two records for one account is how a record ends up displayed as
    /// "Previously Remembered" beside the live one. That case is a merge
    /// (<see cref="MergeRecords"/>), and the caller is told so.</para>
    /// </summary>
    public void LinkRecord(AccountRecord linked)
    {
        ArgumentNullException.ThrowIfNull(linked);
        GuardWrite(linked);
        if (!linked.IsLinked) throw new ArgumentException("The record must name a Steam account.", nameof(linked));
        var row = linked.Validated() with { Updated = DateTimeOffset.UtcNow };

        lock (_gate)
        {
            var displaced = false;
            InTransaction(() =>
            {
                var current = Get(row.Id) ?? throw new RecordLinkRefusedException(RecordLinkRefusal.NotFound);
                if (current.IsLinked) throw new RecordLinkRefusedException(RecordLinkRefusal.AlreadyLinked);
                GuardUnreadableRow(current);

                if (OtherRecordNames(row, exceptIds: [row.Id]))
                    throw new RecordLinkRefusedException(RecordLinkRefusal.AccountAlreadyHasRecord);

                RefuseDuplicateAlias(row, exceptIds: [row.Id]);
                displaced = OweScrubIfPlainText(row.Id);
                Upsert(row, onlyNew: false);
            });
            AfterPlainTextWrite(displaced);
        }
    }

    /// <summary>
    /// Merges the unlinked record <paramref name="absorbedId"/> into
    /// <paramref name="survivor"/>, the record that already names the Steam
    /// account, in ONE transaction: switch history is re-pointed to the
    /// survivor, the absorbed row is deleted, and the survivor is written
    /// through the normal encrypt-and-index path.
    ///
    /// <para>The delete comes before the write on purpose. When the user
    /// keeps the absorbed record's alias, writing the survivor first would
    /// collide with the unique alias index while the absorbed row still held
    /// that alias, and the merge would be refused for a name it is moving,
    /// not duplicating.</para>
    ///
    /// <para>If anything fails -- a refusal, a lock, encryption failing half
    /// way -- the transaction rolls back and both records are exactly as they
    /// were. Ciphertext is never copied between rows: the survivor's fields
    /// are encrypted fresh from the plan's values.</para>
    /// </summary>
    public void MergeRecords(AccountRecord survivor, Guid absorbedId)
    {
        ArgumentNullException.ThrowIfNull(survivor);
        GuardWrite(survivor);
        if (!survivor.IsLinked) throw new ArgumentException("The surviving record must name a Steam account.", nameof(survivor));
        if (survivor.Id == absorbedId) throw new ArgumentException("A record cannot be merged with itself.", nameof(absorbedId));
        var row = survivor.Validated() with { Updated = DateTimeOffset.UtcNow };

        lock (_gate)
        {
            var displaced = false;
            InTransaction(() =>
            {
                var current = Get(row.Id) ?? throw new RecordLinkRefusedException(RecordLinkRefusal.NotFound);
                var absorbed = Get(absorbedId) ?? throw new RecordLinkRefusedException(RecordLinkRefusal.NotFound);

                // The survivor's identity is not the merge's to change. A plan
                // built against one account and applied after the row was
                // re-linked elsewhere would otherwise move it silently.
                if (current.Identity?.AccountId != row.Identity?.AccountId
                    || !string.Equals(current.AccountName ?? "", row.AccountName ?? "", StringComparison.OrdinalIgnoreCase))
                    throw new RecordLinkRefusedException(RecordLinkRefusal.SurvivorChanged);

                if (absorbed.IsLinked) throw new RecordLinkRefusedException(RecordLinkRefusal.AlreadyLinked);

                // Deleting a row whose details would not decrypt deletes the
                // only copy of what the user typed, and the survivor could not
                // have been planned against them either.
                GuardUnreadableRow(current);
                GuardUnreadableRow(absorbed);

                if (OtherRecordNames(row, exceptIds: [row.Id, absorbedId]))
                    throw new RecordLinkRefusedException(RecordLinkRefusal.AccountAlreadyHasRecord);

                displaced = OweScrubIfPlainText(row.Id, absorbedId);

                using (var history = _connection.CreateCommand())
                {
                    history.CommandText = "UPDATE switch_history SET account_id = $to WHERE account_id = $from";
                    history.Parameters.AddWithValue("$to", row.Id.ToString("D"));
                    history.Parameters.AddWithValue("$from", absorbedId.ToString("D"));
                    history.ExecuteNonQuery();
                }

                using (var delete = _connection.CreateCommand())
                {
                    delete.CommandText = "DELETE FROM accounts WHERE id = $id";
                    delete.Parameters.AddWithValue("$id", absorbedId.ToString("D"));
                    delete.ExecuteNonQuery();
                }

                RefuseDuplicateAlias(row, exceptIds: [row.Id]);
                Upsert(row, onlyNew: false);
            });
            AfterPlainTextWrite(displaced);
        }
    }

    /// <summary>
    /// Deletes a record that names no Steam account. Refused for any record
    /// that does: removing an account's record is not what the confirmation
    /// the user saw described. Returns false when the row was already gone.
    ///
    /// <para>Steam is not touched, and cannot be: an unlinked record has no
    /// account for anything to reach. Switch history rows that pointed at it
    /// are kept, unattached, like the history of any other deleted
    /// record.</para>
    /// </summary>
    public bool DeleteUnlinked(Guid id)
    {
        RefuseIfWrittenByANewerVersion();

        lock (_gate)
        {
            var displaced = false;
            var gone = InTransaction(() =>
            {
                var current = Get(id);
                if (current is null) return false;
                if (current.IsLinked) throw new RecordLinkRefusedException(RecordLinkRefusal.AlreadyLinked);

                // A row that will not decrypt here may open fine under the
                // Windows account that wrote it. The user was shown a
                // placeholder, not what they typed, so "delete this" was not
                // a decision about the real record.
                GuardUnreadableRow(current);

                displaced = OweScrubIfPlainText(id);
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "DELETE FROM accounts WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id.ToString("D"));
                return cmd.ExecuteNonQuery() > 0;
            });
            AfterPlainTextWrite(displaced);
            return gone;
        }
    }

    /// <summary>
    /// Whether any record other than <paramref name="exceptIds"/> names the
    /// same Steam account as <paramref name="row"/>, by AccountID or by login
    /// name ignoring case -- the same two keys
    /// <see cref="AccountListMerge.IsSameAccount(AccountRecord, uint, string?)"/>
    /// pairs on, so "a second record" here means exactly what would be
    /// displayed as a second row.
    ///
    /// <para>Enforced here rather than by making <c>ix_accounts_steam_id</c>
    /// unique: a database that already holds a duplicate would then fail to
    /// open, and a 1.0.0 build could no longer read a 1.0.1 file.</para>
    /// </summary>
    private bool OtherRecordNames(AccountRecord row, Guid[] exceptIds)
    {
        var excluded = exceptIds.Select(i => i.ToString("D")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var steamId = row.Identity is { AccountId: > 0 } id ? id.SteamId64.ToString() : null;
        var name = row.AccountName is { Length: > 0 } n ? n : null;

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT id, steam_id64, account_name FROM accounts";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (excluded.Contains(reader.GetString(0))) continue;
            var otherSteam = reader.IsDBNull(1) ? null : reader.GetString(1);
            var otherName = reader.IsDBNull(2) ? null : reader.GetString(2);
            if (steamId is not null && otherSteam == steamId) return true;
            if (name is not null && otherName is { Length: > 0 }
                && string.Equals(otherName, name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private void RefuseDuplicateAlias(AccountRecord row, Guid[] exceptIds)
    {
        var excluded = exceptIds.Select(i => i.ToString("D")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var key = AliasIndexFor(row);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT id FROM accounts WHERE alias_key = $key";
        cmd.Parameters.AddWithValue("$key", key);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!excluded.Contains(reader.GetString(0))) throw new DuplicateAliasException(row.Alias);
        }
    }

    /// <summary>The stored row, as read now, must have decrypted.</summary>
    private static void GuardUnreadableRow(AccountRecord current) => GuardUnreadable(current);

    /// <summary>Bulk insert in one transaction. Used for seeding and import.</summary>
    public int SaveMany(IEnumerable<AccountRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var rows = records.Select(r => { GuardWrite(r); return r.Validated(); }).ToList();

        // In-memory comparison between the records in this batch, so the plain
        // normalised key is the right one here. The database comparison below
        // is against the stored column, which is an HMAC.
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!keys.Add(row.AliasKey()))
                throw new InvalidDataException($"Duplicate alias in the batch: '{row.Alias}'.");
        }
        if (rows.Select(r => r.Id).Distinct().Count() != rows.Count)
            throw new InvalidDataException("Duplicate record id in the batch.");

        lock (_gate)
        {
            return InTransaction(() =>
            {
                var existing = new HashSet<string>(StringComparer.Ordinal);
                using (var read = _connection.CreateCommand())
                {
                    read.CommandText = "SELECT alias_key FROM accounts";
                    using var reader = read.ExecuteReader();
                    while (reader.Read()) existing.Add(reader.GetString(0));
                }

                var written = 0;
                foreach (var row in rows)
                {
                    if (!existing.Add(AliasIndexFor(row)))
                        throw new DuplicateAliasException(row.Alias);
                    written += Upsert(row, onlyNew: true);
                }
                return written;
            });
        }
    }

    public void RecordSwitch(Guid? accountId, SwitchOutcome outcome, bool verified)
    {
        lock (_gate)
        {
            InTransaction(() =>
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO switch_history(account_id, at, outcome, verified)
                    VALUES ($account, $at, $outcome, $verified)
                    """;
                cmd.Parameters.AddWithValue("$account", accountId?.ToString("D") ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
                cmd.Parameters.AddWithValue("$outcome", outcome.ToString());
                cmd.Parameters.AddWithValue("$verified", verified ? 1 : 0);
                cmd.ExecuteNonQuery();
            });
        }
    }

    /// <summary>
    /// Past switch attempts, newest first. Includes the account id, which the
    /// table has always stored, so a caller can name the account rather than
    /// showing a bare outcome with no subject.
    /// </summary>
    public IReadOnlyList<SwitchHistoryRow> History(int limit = 100)
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT account_id, at, outcome, verified FROM switch_history ORDER BY id DESC LIMIT $limit";
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            var rows = new List<SwitchHistoryRow>();
            while (reader.Read())
            {
                Guid? accountId = reader.IsDBNull(0) || !Guid.TryParse(reader.GetString(0), out var parsed)
                    ? null
                    : parsed;
                rows.Add(new SwitchHistoryRow(
                    accountId,
                    DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                    reader.GetString(2),
                    reader.GetInt32(3) != 0));
            }
            return rows;
        }
    }

    /// <summary>
    /// Trims the history table to its most recent <paramref name="keep"/> rows.
    /// Unbounded growth here would be a slow leak in the user's own data file.
    /// </summary>
    public void TrimHistory(int keep = 500)
    {
        if (keep < 0) throw new ArgumentOutOfRangeException(nameof(keep));
        lock (_gate)
        {
            InTransaction(() =>
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = """
                    DELETE FROM switch_history
                    WHERE id NOT IN (SELECT id FROM switch_history ORDER BY id DESC LIMIT $keep)
                    """;
                cmd.Parameters.AddWithValue("$keep", keep);
                cmd.ExecuteNonQuery();
            });
        }
    }

    /// <summary>
    /// Protects a value for storage, or passes it through unchanged on a
    /// database that has no usable key.
    ///
    /// <para>The pass-through is not a silent downgrade: <see cref="Save"/>
    /// has already refused any record whose protected fields could not be
    /// read, and <see cref="ProtectionProblem"/> says what is wrong. Without
    /// it, a machine where DPAPI is unavailable could not save at all, which
    /// is a worse answer than saving in the clear and saying so.</para>
    /// </summary>
    /// <summary>
    /// Encrypts a value, or returns it unchanged on a database that is not
    /// protected at all.
    ///
    /// <para>The <see cref="RefuseIfProtectionLost"/> guard on every write
    /// path is what makes the fallback safe. Without it this silently wrote
    /// plaintext into a PROTECTED database whenever the key would not open,
    /// which is the one combination that must never happen.</para>
    /// </summary>
    private string? Hide(string? value) =>
        _protection.Usable ? _protection.Protect(value) : MetadataProtection.AsPlaintext(value);

    /// <summary>
    /// Refuses a write that would put plaintext into a database that is
    /// supposed to be protected.
    ///
    /// <para>Reached when the file is at version 2 but this Windows account
    /// cannot open its key. Everything already stored is intact and
    /// encrypted; what cannot be done is add to it. Settings offers the way
    /// back.</para>
    /// </summary>
    private void RefuseIfWrittenByANewerVersion()
    {
        if (!WrittenByANewerVersion) return;

        // Reading a newer file is a guess; writing one is damage. An older
        // build does not know what a newer version added, so a save here
        // would drop or overwrite whatever that is. The user keeps their
        // records and is told to use the newer build.
        throw new NewerDatabaseVersionException(SchemaVersion(), CurrentSchemaVersion);
    }

    private void RefuseIfProtectionLost()
    {
        if (_protection.Usable) return;
        if (SchemaVersion() < CurrentSchemaVersion) return;   // never protected: plaintext is honest

        throw new ProtectionUnavailableException();
    }

    /// <summary>
    /// The value written to <c>alias_key</c>. An HMAC under this database's
    /// key once protection is on, and the plain normalised alias before that,
    /// so a version-1 database keeps working until it is migrated.
    /// </summary>
    private string AliasIndexFor(AccountRecord row) =>
        _protection.Usable ? _protection.AliasIndex(row.Alias) : row.AliasKey();

    /// <summary>
    /// Both guards every write path runs, in the order their messages make
    /// sense: whether this database can be written to at all, then whether
    /// this particular record may be written back.
    /// </summary>
    private void GuardWrite(AccountRecord row)
    {
        RefuseIfWrittenByANewerVersion();
        RefuseIfProtectionLost();
        GuardUnreadable(row);
    }

    /// <summary>
    /// Refuses to write a record whose protected fields could not be read.
    ///
    /// <para>Such a record carries a placeholder alias that the interface put
    /// there to have something to show, and nulls where the group and notes
    /// are. Saving it would replace the ciphertext -- the only copy of what
    /// the user typed -- with that placeholder. The requirement is explicit:
    /// never silently replace unreadable encrypted data with empty
    /// records.</para>
    /// </summary>
    private static void GuardUnreadable(AccountRecord record)
    {
        if (record.ProtectedFieldsUnreadable)
            throw new ProtectedDataUnreadableException();
    }

    private int Upsert(AccountRecord row, bool onlyNew)
    {
        var conflict = onlyNew
            ? "DO NOTHING"
            : """
              DO UPDATE SET steam_id64=excluded.steam_id64, account_name=excluded.account_name,
                            alias=excluded.alias, alias_key=excluded.alias_key,
                            group_name=excluded.group_name, favorite=excluded.favorite,
                            archived=excluded.archived, color=excluded.color, notes=excluded.notes,
                            last_verified_login=excluded.last_verified_login, updated=excluded.updated
              """;

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"""
            INSERT INTO accounts(id, steam_id64, account_name, alias, alias_key, group_name,
                                 favorite, archived, color, notes, last_verified_login, created, updated)
            VALUES ($id, $steam, $name, $alias, $key, $group, $fav, $arch, $color, $notes, $last, $created, $updated)
            ON CONFLICT(id) {conflict}
            """;
        cmd.Parameters.AddWithValue("$id", row.Id.ToString("D"));
        cmd.Parameters.AddWithValue("$steam", row.Identity?.SteamId64.ToString() ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$name", row.AccountName ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$alias", Hide(row.Alias)!);
        cmd.Parameters.AddWithValue("$key", AliasIndexFor(row));
        cmd.Parameters.AddWithValue("$group", Hide(row.Group) ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$fav", row.Favorite ? 1 : 0);
        cmd.Parameters.AddWithValue("$arch", row.Archived ? 1 : 0);
        cmd.Parameters.AddWithValue("$color", row.Color ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$notes", Hide(row.Notes) ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$last", row.LastVerifiedLogin?.ToString("O") ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("$created", row.Created.ToString("O"));
        cmd.Parameters.AddWithValue("$updated", row.Updated.ToString("O"));
        return cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// The SQLite engine version actually loaded at runtime. Asserted by a
    /// test, because SQLite's security fixes are engine versions rather than
    /// package versions, so the package number alone proves nothing.
    /// </summary>
    public string SqliteEngineVersion()
    {
        lock (_gate)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT sqlite_version()";
            return (string)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>Reports whether the database is readable and structurally sound.</summary>
    public string CheckHealth()
    {
        lock (_gate)
        {
            try
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "PRAGMA integrity_check";
                var result = cmd.ExecuteScalar() as string ?? "unknown";
                return result == "ok" ? $"ok ({Count()} records)" : $"integrity_check: {result}";
            }
            catch (SqliteException ex)
            {
                return $"unreadable (SQLite {ex.SqliteErrorCode})";
            }
        }
    }

    /// <summary>
    /// Takes a consistent copy of the database at <paramref name="path"/>.
    ///
    /// Uses SQLite's own backup API rather than copying the file. The database
    /// runs in WAL mode, so recent commits live in the <c>-wal</c> sidecar and a
    /// plain File.Copy of the main file would silently produce a backup missing
    /// the newest records -- the worst kind of backup, one that looks fine.
    ///
    /// Writes to a temporary file and moves it into place, so a crash halfway
    /// through cannot replace a good backup with a truncated one.
    /// </summary>
    private readonly List<string> _rescued = [];

    /// <summary>
    /// Files this store moved out of harm's way instead of overwriting them,
    /// and has not yet reported. Reading it clears it.
    ///
    /// <para>This exists because two of those moves were silent. The store
    /// rescues a complete backup it is about to stage over, and a finished
    /// backup stranded at <c>.tmp</c> by a process that died in the one-second
    /// window before the install -- both of which rename a file the user may
    /// one day need, into a name they have never seen, with nothing written
    /// anywhere. A re-verification pointed out the asymmetry: a REFUSAL is
    /// logged, in detail, and the successful rescue beside it is not, so the
    /// case where SAV did the right thing is the case the user cannot find
    /// out about. The recovery path has said this for several versions
    /// through SayKeptAside; the store had no way to.</para>
    ///
    /// <para>Draining rather than exposing a growing list, because the caller
    /// logs these once per startup and a store that lives as long as the
    /// application would otherwise repeat every line it had ever collected.</para>
    /// </summary>
    public IReadOnlyList<string> DrainRescued()
    {
        // Under the store's own gate, like every other read of shared state in
        // this class. A re-verification noted this was the one piece that was
        // not, and it is reachable from two threads: Rescue runs inside
        // BackupTo, which the startup path calls, and a List<string> written on
        // one thread while another enumerates it can throw or lose an entry.
        // That entry is the only record that a file the user may need has been
        // renamed. Latent today -- the drain happens on the UI thread right
        // after the backup -- and a lock is cheaper than depending on that
        // staying true.
        //
        // Lock is re-entrant, so taking it here is safe even though Rescue's
        // own callers already hold it.
        lock (_gate)
        {
            var drained = _rescued.ToArray();
            _rescued.Clear();
            return drained;
        }
    }

    /// <summary>
    /// Moves a file out of the backup rotation's reach and records that it
    /// happened. Null when the move failed, exactly as
    /// <see cref="KeptCopies.MoveAside"/> reports it.
    /// </summary>
    private string? Rescue(string path)
    {
        var kept = KeptCopies.MoveAside(path);
        if (kept is not null) _rescued.Add(kept);
        return kept;
    }

    /// <summary>
    /// Where the backup made before <see cref="StartAgainOnThisMachine"/> goes.
    /// The uninstaller deletes this name when the user asks for it, so a change
    /// here needs one in installer/SAV_Setup.nsi; a test compares them.
    /// </summary>
    public static string BeforeRekeyPath(string databasePath, DateTimeOffset now) => Path.Combine(
        Path.GetDirectoryName(databasePath) is { Length: > 0 } folder ? folder : ".",
        $"accounts.before-rekey-{now:yyyyMMdd-HHmmss}.db");

    public void BackupTo(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var staging = full + ".tmp";

        lock (_gate)
        {
            // A staging file left behind can be a COMPLETE database. The
            // connection below is closed before the File.Move, so a process
            // that dies in that window leaves a finished backup sitting at
            // .tmp -- and KeptCopies.Beside filters .tmp out by name, so the
            // startup path neither names it nor sets it aside. This delete was
            // the only thing that ever touched it, and it was unguarded.
            //
            // Low severity, because losing it needs the primary and the live
            // backup to be gone as well. Cheap to close, so it is closed: the
            // check costs one header read on a file that is almost never
            // there.
            if (File.Exists(staging) && IsIntactDatabase(staging))
                Rescue(staging);

            File.Delete(staging);
            // Pooling MUST be off. Microsoft.Data.Sqlite pools connections, so
            // disposing one does not necessarily close the file handle, and the
            // File.Move below then fails with a sharing violation. Nothing here
            // is hot enough to want a pool.
            using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = staging,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString()))
            {
                destination.Open();
                _connection.BackupDatabase(destination);
            }

            File.Move(staging, full, overwrite: true);

            // Any -wal or -shm beside the backup belonged to the file just
            // overwritten, and SQLite would try to replay it into this one --
            // frames are matched by checksum and page number, not by any
            // identifier tying them to a database. Nothing of value can be in
            // them: BackupDatabase wrote a complete database, and the staging
            // connection was closed before the move.
            ClearSidecars(full);
        }
    }

    /// <summary>
    /// Backs up only when doing so cannot destroy data, and keeps one previous
    /// generation. Returns false, with a reason, when it refused.
    ///
    /// <para>An audit found the reason this exists. <see cref="BackupTo"/>
    /// overwrites unconditionally, and the application called it on every
    /// healthy start. So if the database went missing, the user declined the
    /// offered restore, and the store then created a fresh empty database, the
    /// very next step replaced their good backup with the empty one -- while
    /// the dialog they had just dismissed promised the backup would be left
    /// untouched. Guaranteed, irreversible, and on the one path built to
    /// prevent exactly that.</para>
    ///
    /// <para>The guard lives here rather than at the call site because the two
    /// halves of that bug were each reasonable alone; what failed was nobody
    /// considering them together. A caller cannot now get this wrong by
    /// forgetting.</para>
    /// </summary>
    public bool BackupToIfSafe(string path, out string? refusedBecause)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        refusedBecause = null;

        var full = Path.GetFullPath(path);
        var rotated = full + ".1";

        // Never let a database holding no records overwrite a copy that holds
        // some -- and that means every copy this method writes to, not just the
        // live backup.
        //
        // The first version of this guard looked only at the live backup, which
        // a re-audit showed was the same defect one file along. Lose the
        // database and the live backup together, leaving only the rotated
        // generation: the guard finds no live backup to protect and lets the
        // empty database write a new one, and the next start rotates that empty
        // backup straight onto the records in the rotated generation. Two
        // startups, both guarded, data gone -- and the startup dialog had
        // already told the user those copies would not be touched.
        //
        // So the check is over both files, and before either branch below,
        // because the write happens through two different paths and guarding
        // one of them is precisely what went wrong.
        // The staging file counts too. A third audit found why: this method's
        // own staging name, full + ".new", can be left holding a COMPLETE
        // database -- the newest one there is -- when the process dies between
        // writing it and installing it. Leaving it out of the comparison meant
        // an empty database could write over the newest copy of the user's
        // records while the guard reported it had checked.
        var candidate = full + ".new";
        var best = Math.Max(CountIfIntact(full), Math.Max(CountIfIntact(rotated), CountIfIntact(candidate)));
        if (best > 0 && Count() == 0)
        {
            refusedBecause =
                $"a copy beside the backup holds {best} record(s) and this database holds none";
            return false;
        }

        // Keep one previous generation. A single backup refreshed on every
        // start only ever protects against the file being lost or damaged: it
        // tracks deletions faithfully, so a user who removes records by mistake
        // and restarts has nothing to go back to.
        //
        // Rotation does age the previous generation out, by design, and the
        // guard above does not try to prevent that. What it prevents is the one
        // case where SAV is demonstrably not holding the user's data.
        //
        // Write the new backup first, then rotate and install in one step. The
        // obvious order -- rotate, then write -- leaves no file at the backup
        // path if the write then fails, and the recovery engine reads a missing
        // backup as a fresh installation: it would start the user empty and
        // silently, with their data sitting in a .1 nothing looks at.
        if (!File.Exists(full))
        {
            BackupTo(full);
            return true;
        }

        // Never stage over a complete backup without getting it out of the way
        // first. The heading here read "Never stage over a complete backup",
        // flat, which is not what the code does and not what it should do: a
        // finished backup stranded at .bak.new is moved to safety and then
        // staged over, because refusing forever would mean never taking
        // another backup while that file sat there. The refusal below is for
        // the case where it cannot be moved. A re-verification caught the
        // heading; the code was right.
        //
        // BackupTo ends in File.Move(staging, candidate, overwrite: true), and
        // that overwrite was unguarded. An audit traced the loss in a single
        // startup, with a success dialog on screen the whole time: .bak.new
        // holding four records (written, then the process died before the
        // install), .bak holding one, the primary gone. Startup 1 offers the
        // restore, it succeeds from the one-record .bak, SAV says "Your
        // accounts were restored from the backup" -- and the refresh that
        // follows in the same startup stages straight over the four. Three
        // records destroyed between two sentences of reassurance.
        //
        // Refusing when it cannot be moved is the lesser harm. It recurs until
        // whatever holds the file lets go, but it only ever costs the user
        // backups they can see a logged reason for, and never the records.
        var strandedRecords = CountIfIntact(candidate);
        if (strandedRecords > 0 && Rescue(candidate) is null)
        {
            refusedBecause =
                $"a complete backup left at {Path.GetFileName(candidate)} holds "
                + $"{strandedRecords} record(s) and could not be moved to safety";
            return false;
        }

        BackupTo(candidate);

        // Never rotate a file that is not a database onto one that is.
        //
        // The third audit of this area found the same loss again, one path
        // further in, and the probe that confirmed it is worth writing down.
        // Start with accounts.db gone, accounts.db.bak CORRUPT, and
        // accounts.db.bak.1 holding three real records:
        //
        //   startup 1  restore offered, accepted, fails -- the backup is not a
        //              database. Recovery keeps a copy of the corrupt .bak and
        //              calls it "a copy of your accounts". An empty .db is made.
        //   startup 2  the empty database is healthy, so the refresh is allowed.
        //              The user adds one account, which takes Count() off zero
        //              and past the guard above. The rotation then installs the
        //              CORRUPT .bak onto the three-record .bak.1.
        //
        // Two startups. Every protection in the recovery code keys on .bak, and
        // .bak was the bad one.
        //
        // So the guard goes where the data is actually destroyed. Replacing an
        // intact database with a file that is not one is never the ageing the
        // rotation is for -- it is only ever loss -- so skipping it costs
        // nothing and cannot ratchet. The new backup is still installed; only
        // the rotation step is dropped.
        var rotationWouldDestroyTheBetterCopy =
            File.Exists(full) && !IsIntactDatabase(full) && IsIntactDatabase(rotated);

        // Where the fallback below parks the outgoing generation until the
        // install has succeeded. Declared out here so the finally clears it
        // however this leaves.
        var rotationStaging = rotated + ".tmp";

        try
        {
            if (rotationWouldDestroyTheBetterCopy)
            {
                // Install only. The rotated generation is the best copy there
                // is, and nothing on this path is allowed to touch it.
                try
                {
                    File.Move(candidate, full, overwrite: true);
                }
                catch (Exception install) when (install is IOException or UnauthorizedAccessException)
                {
                    refusedBecause =
                        $"the new backup could not be installed ({install.GetType().Name})";
                    return false;
                }
            }
            else
            {
                try
                {
                    // File.Replace does the rotation and the install as a
                    // single operation, so there is no instant where the backup
                    // path is empty.
                    File.Replace(candidate, full, rotated);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    // Fall back, COPYING the current backup into the rotation
                    // rather than moving it.
                    //
                    // Moving was wrong, and an audit showed why. A move empties
                    // the backup path for an instant; the install that follows
                    // can fail; and the undo that put the backup back then left
                    // the rotated generation deleted -- while the method
                    // returned false and the caller logged "startup backup
                    // skipped". A generation destroyed on a path that reports
                    // having done nothing is the worst kind of silence.
                    //
                    // A copy cannot leave a file ABSENT. But the first version
                    // of this copied straight onto `rotated`, and a third audit
                    // showed that merely moved the harm: the copy lands, the
                    // install then fails, the method returns false and the
                    // caller logs "startup backup skipped" -- and the previous
                    // generation has been overwritten by the live backup. The
                    // very outcome the move was replaced to prevent, reported
                    // as having done nothing, which is the part that matters.
                    //
                    // So the copy goes to a staging name of its own and is put
                    // into place only AFTER the install has actually succeeded.
                    // Every failure now leaves both generations as they were:
                    // if the copy fails the rotation is merely stale; if the
                    // install fails nothing has moved; and if the final rename
                    // fails the rotation is stale again. No ordering of
                    // failures loses a record.
                    try { File.Copy(full, rotationStaging, overwrite: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }

                    try
                    {
                        File.Move(candidate, full, overwrite: true);
                    }
                    catch (Exception install) when (install is IOException or UnauthorizedAccessException)
                    {
                        // This move used to be the one unguarded call in the
                        // method. The backup at `full` is untouched, so
                        // refusing here leaves the user with their previous
                        // backup and a logged reason, which is right.
                        refusedBecause =
                            $"the new backup could not be installed ({install.GetType().Name})";
                        return false;
                    }

                    // The install is done, so ageing the previous generation
                    // out is now the ordinary rotation rather than a loss.
                    if (File.Exists(rotationStaging))
                    {
                        try { File.Move(rotationStaging, rotated, overwrite: true); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }
        finally
        {
            // A half-finished rotation must not leave the staging file behind.
            // KeptCopies.Beside has to tell a staging file from a copy of the
            // user's data by its name alone, and the less weight that
            // distinction has to carry the better.
            try { File.Delete(candidate); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            // Same for the rotation's own staging file. It only ever holds a
            // copy of the live backup, which is still at `full` on every path
            // that leaves this without renaming it, so deleting it loses
            // nothing.
            try { File.Delete(rotationStaging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Whatever this method wrote to now holds content that arrived from
        // somewhere else, so any -wal or -shm beside it is stale and would be
        // replayed into the wrong database. See the note in BackupTo: frames
        // are matched by checksum and page number, with nothing tying them to
        // a file.
        //
        // Only what was written to. When the rotation was skipped, the rotated
        // generation is a file this call deliberately did not touch, and
        // clearing sidecars beside it would be reaching into a database that
        // is none of this call's business.
        ClearSidecars(full);
        if (!rotationWouldDestroyTheBetterCopy) ClearSidecars(rotated);

        return true;
    }

    /// <summary>
    /// Records in a copy of the database, or 0 when the file is absent, not an
    /// intact database, or unreadable.
    ///
    /// <para>Zero, not -1, because the caller is asking whether there is data
    /// here worth refusing to overwrite. A file SAV cannot read is not protected
    /// by that refusal -- it is protected at startup instead, where
    /// <c>KeptCopies</c> moves copies out of the rotation namespace by name,
    /// without reading them at all.</para>
    /// </summary>
    private static int CountIfIntact(string path)
    {
        if (!File.Exists(path) || !IsIntactDatabase(path)) return 0;
        return Math.Max(TryCountRecords(path), 0);
    }

    /// <summary>
    /// Deletes the -wal and -shm sidecars beside a database file. Best effort:
    /// a sidecar that cannot be deleted is not worth failing a backup over.
    /// </summary>
    private static void ClearSidecars(string databasePath)
    {
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            try { File.Delete(databasePath + suffix); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Record count of another database file, or -1 if it cannot be read.</summary>
    private static int TryCountRecords(string path)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(path),
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            connection.Open();

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM accounts";
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        catch (SqliteException) { return -1; }
        catch (IOException) { return -1; }
        catch (UnauthorizedAccessException) { return -1; }
    }

    /// <summary>
    /// True when the file is a SQLite database that passes
    /// <c>integrity_check</c>. Used as the recovery engine's validator: the
    /// engine's default only asks whether a file is non-empty, and a corrupt
    /// database is very much non-empty.
    /// </summary>
    public static bool IsIntactDatabase(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length == 0) return false;

            // Pooling off for the same reason as BackupTo: a pooled handle
            // would keep this file locked after the check, and the very next
            // thing a caller does with a damaged file is move it aside.
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(path),
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            connection.Open();

            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check";
            return string.Equals(cmd.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase);
        }
        catch (SqliteException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private void InTransaction(Action work) => InTransaction(() => { work(); return 0; });

    private T InTransaction<T>(Func<T> work)
    {
        using var tx = _connection.BeginTransaction(deferred: false);
        try
        {
            var result = work();
            tx.Commit();
            return result;
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private void Execute(string sql, int? timeoutSeconds = null)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        if (timeoutSeconds is { } t) cmd.CommandTimeout = t;
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Disposes the connection, then clears the pool.
    ///
    /// <para>This order is deliberate, and an audit flagged it as a suspected
    /// mistake. It is not one: Microsoft.Data.Sqlite pools connections, so
    /// Dispose returns this one to the pool rather than closing its file
    /// handle, and ClearPool is what then closes the pooled handles. Clearing
    /// first would empty the pool while this connection is still checked out,
    /// and Dispose would hand the handle back to a pool nobody clears again --
    /// the exact leak this is here to avoid.</para>
    ///
    /// <para>Verified rather than argued: several tests delete or move the
    /// database file immediately after disposing the store, which fails with a
    /// sharing violation on Windows if the handle is still open. That is also
    /// how the pooling behaviour was discovered in the first place.</para>
    /// </summary>
    public void Dispose()
    {
        // Last chance to record an owed scrub. The usual reason a scrub
        // fails is that another process holds the database -- and that same
        // lock stops the note being written at the moment of failure, so
        // recording it only there lost it in exactly the case it is for.
        // By now the lock has normally gone.
        if (_oldTextMayRemain) RememberScrubOwed();

        _connection.Dispose();
        SqliteConnection.ClearPool(_connection);
    }
}
