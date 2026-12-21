using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using SAV.Core;

namespace SAV.Infrastructure;

/// <summary>
/// Encrypts the metadata SAV owns -- the alias, group and notes the user typed
/// -- and derives the unique index key for an alias without storing the alias
/// in a readable form.
///
/// <para><b>What is deliberately NOT encrypted.</b> The Steam account name and
/// the SteamID64. Steam keeps both in the clear in <c>loginusers.vdf</c>, in a
/// folder next to SAV's database, so encrypting SAV's copy would protect
/// nothing while looking thorough. Favourite, archived and colour are not
/// sensitive. This is the same reasoning as the footer rule in CLAUDE.md: do
/// not claim protection you are not providing.</para>
///
/// <para><b>The alias index is the part that is easy to get wrong.</b>
/// <c>alias_key</c> carries a UNIQUE index and used to be the alias
/// uppercased. Encrypting the alias while leaving that key in place would
/// have protected nothing -- the key IS the alias. It is now an HMAC of the
/// normalised alias under a random per-database key. A plain hash would not
/// do: aliases are short and guessable ("Main account"), so an unkeyed digest
/// falls to a dictionary in seconds.</para>
/// </summary>
public sealed class MetadataProtection
{
    /// <summary>
    /// Marks a stored value as protected. Present on every ciphertext so that
    /// a row can be recognised without consulting the schema version -- which
    /// matters if a database is ever half-migrated, and makes a plaintext
    /// value that survived a migration impossible to mistake for ciphertext.
    /// </summary>
    private const string Marker = "dpapi1:";

    /// <summary>
    /// Escapes a stored value that is NOT encrypted but happens to begin
    /// with something that looks like a marker.
    ///
    /// <para>Without it, a user who typed an alias or note starting with
    /// "dpapi1:" on a machine with no working DPAPI had it stored in the
    /// clear and then read back as ciphertext: the text vanished from the
    /// row immediately, the migration skipped the row as already protected,
    /// and the record became permanently uneditable because saving it was
    /// refused as unreadable. The marker's own doc comment claimed it made
    /// plaintext impossible to mistake for ciphertext; the converse was what
    /// actually happened.</para>
    /// </summary>
    private const string PlainMarker = "plain1:";

    private const string KeyName = "alias-index-key-v1";

    private readonly IDataProtector _protector;
    private readonly byte[]? _indexKey;

    private MetadataProtection(IDataProtector protector, byte[]? indexKey)
    {
        _protector = protector;
        _indexKey = indexKey;
    }

    /// <summary>
    /// True when this database's key is available, so values can be written
    /// and read. False means the key exists but will not open: the database
    /// belongs to a different Windows user, or has been restored on another
    /// machine.
    /// </summary>
    public bool Usable => _indexKey is not null;

    /// <summary>
    /// Why the key would not open, for the interface to show. Null when it
    /// opened.
    /// </summary>
    public string? UnusableBecause { get; private init; }

    /// <summary>
    /// Which KIND of failure, which the interface must distinguish. "The key
    /// is another user's" and "Windows cannot protect anything here" lead to
    /// opposite statements about whether the data on disk is encrypted, and
    /// to opposite advice.
    /// </summary>
    public MetadataProtectionState State { get; private init; } = MetadataProtectionState.Protected;

    /// <summary>
    /// Loads this database's index key, creating it on first use.
    ///
    /// <para>The key lives in the database file, not beside it. Backups are
    /// taken with SQLite's backup API, which copies the database and nothing
    /// else -- a key in its own file would not travel with a backup, so every
    /// restored backup would arrive unable to reproduce its own alias keys,
    /// and duplicate detection would be silently broken on exactly the path
    /// that exists to rescue the user.</para>
    /// </summary>
    public static MetadataProtection Open(
        SqliteConnection connection, IDataProtector protector, Func<string, object?> scalar,
        Action<byte[]> storeKey)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(scalar);
        ArgumentNullException.ThrowIfNull(storeKey);

        var stored = scalar($"SELECT value FROM secrets WHERE name = '{KeyName}'") as byte[];

        if (stored is null)
        {
            // First open of this database. Mint a key and protect it.
            byte[] fresh;
            try
            {
                fresh = RandomNumberGenerator.GetBytes(32);
                storeKey(protector.Protect(fresh));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                // Protection is unavailable on this machine. Say so; do NOT
                // fall back to writing the metadata in the clear while the
                // interface goes on saying it is protected.
                return new MetadataProtection(protector, null)
                {
                    UnusableBecause = "Windows could not protect this database's key: " + ex.GetType().Name,
                    State = MetadataProtectionState.Unavailable,
                };
            }

            return new MetadataProtection(protector, fresh);
        }

        try
        {
            return new MetadataProtection(protector, protector.Unprotect(stored));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // The stored key will not open. Before blaming another Windows
            // account, find out whether protection works here AT ALL -- a
            // reset profile or a lost master key fails both ways, and the
            // two need opposite answers. Saying "another account" there
            // offered a re-key that could never run: every press took a
            // full copy of the database and reported failure, which is the
            // shape of a trap this project has already paid for once.
            if (!CanProtect(protector))
            {
                return new MetadataProtection(protector, null)
                {
                    UnusableBecause =
                        "Windows protection is not working on this computer, so this database's "
                        + "private details cannot be read here.",
                    State = MetadataProtectionState.Unavailable,
                };
            }

            return new MetadataProtection(protector, null)
            {
                UnusableBecause =
                    "This database's private details cannot be decrypted by this Windows "
                    + "account. They are intact, not lost.",
                State = MetadataProtectionState.KeyBelongsToAnotherUser,
            };
        }
    }

    /// <summary>
    /// A protector for a database that has not been migrated, or whose
    /// migration failed.
    ///
    /// <para><b><c>State</c> is set explicitly and must stay that way.</b>
    /// Leaving it off let it keep the enum's default, which is
    /// <see cref="MetadataProtectionState.Protected"/> -- and since
    /// <c>ProtectionState</c> returns this object's state verbatim when the
    /// key is unusable, a migration that failed part-way reported "High
    /// protection" over a database that was still entirely plain text, and
    /// went on writing new records in the clear underneath it. That is the
    /// exact claim CLAUDE.md's footer rule exists to prevent, in the
    /// direction the project calls worse than not encrypting at all.</para>
    /// </summary>
    public static MetadataProtection None(IDataProtector protector) => new(protector, null)
    {
        UnusableBecause = null,
        State = MetadataProtectionState.Unavailable,
    };

    /// <summary>
    /// Protects one value. Returns null for null, so an absent group stays
    /// absent rather than becoming an encrypted empty string that every row
    /// would then share.
    /// </summary>
    public string? Protect(string? value)
    {
        if (value is null) return null;
        if (!Usable) throw new InvalidOperationException("No usable key for this database.");

        var bytes = _protector.Protect(Encoding.UTF8.GetBytes(value));
        return Marker + Convert.ToBase64String(bytes);
    }

    /// <summary>
    /// Reads one stored value back.
    ///
    /// <para>Returns <see cref="UnreadableValue"/> when the value is protected
    /// and cannot be opened. <b>It never returns null or empty for a value
    /// that is present</b>: that is how "we could not read your alias" turns
    /// into "you have no alias", and from there into a blank record written
    /// over the only copy.</para>
    ///
    /// <para>A value with no marker is plaintext from before the migration and
    /// is returned as it is, so a half-migrated database is readable.</para>
    /// </summary>
    public string? Unprotect(string? stored, out bool unreadable)
    {
        unreadable = false;
        if (stored is null) return null;

        // Checked before the ciphertext marker: this is plaintext that had
        // to be escaped because it looked like ciphertext.
        if (stored.StartsWith(PlainMarker, StringComparison.Ordinal))
            return stored[PlainMarker.Length..];

        if (!stored.StartsWith(Marker, StringComparison.Ordinal)) return stored;

        // Deliberately NOT guarded on Usable, and this is load-bearing.
        //
        // Usable means "the alias index key opened". That key feeds the
        // alias_key HMAC and NOTHING else -- field values are protected with
        // DPAPI directly, through _protector, which is always present. So an
        // early return here answered a question nobody asked: it declared
        // every field unreadable because the INDEX key was damaged, while the
        // fields themselves decrypted perfectly.
        //
        // The consequence was not cosmetic. The UI then said "your names and
        // notes cannot be read by this Windows account" (false) and offered
        // "Start again on this machine", which replaces every unreadable
        // value with a placeholder -- so accepting the remedy DESTROYED data
        // that was readable the whole time, and the before-rekey backup
        // carried the same damaged index key, so restoring it reproduced the
        // state. A transient DPAPI failure on that single blob was enough to
        // put the destructive button on screen.
        //
        // Letting the try/catch below decide costs one decryption attempt and
        // is the only thing that can tell the two cases apart: if the value
        // comes back, it was never unreadable.
        try
        {
            var raw = Convert.FromBase64String(stored[Marker.Length..]);
            return Encoding.UTF8.GetString(_protector.Unprotect(raw));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            unreadable = true;
            return null;
        }
    }

    /// <summary>
    /// The value stored in <c>alias_key</c>: an HMAC of the normalised alias.
    /// Deterministic, so the UNIQUE index still prevents two accounts sharing
    /// a name; one-way, so the index does not give the aliases back.
    /// </summary>
    public string AliasIndex(string alias)
    {
        ArgumentNullException.ThrowIfNull(alias);
        if (!Usable) throw new InvalidOperationException("No usable key for this database.");

        var normalised = AccountRecord.AliasKeyFor(alias);
        var mac = HMACSHA256.HashData(_indexKey!, Encoding.UTF8.GetBytes(normalised));
        return Convert.ToHexString(mac);
    }

    /// <summary>
    /// Whether this machine can protect anything at all, which is a separate
    /// question from whether it can open what is already stored.
    /// </summary>
    private static bool CanProtect(IDataProtector protector)
    {
        try
        {
            protector.Protect("probe"u8.ToArray());
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return false;
        }
    }

    /// <summary>True when this stored value is protected rather than plaintext.</summary>
    public static bool IsProtected(string? stored) =>
        stored is not null && stored.StartsWith(Marker, StringComparison.Ordinal);

    /// <summary>
    /// How a value is written when protection is off: unchanged, unless it
    /// would be mistaken for a marked value when it is read back.
    /// </summary>
    public static string? AsPlaintext(string? value) =>
        value is not null
        && (value.StartsWith(Marker, StringComparison.Ordinal)
            || value.StartsWith(PlainMarker, StringComparison.Ordinal))
            ? PlainMarker + value
            : value;

    /// <summary>
    /// The value a plaintext column really holds, with any escape removed.
    /// The migration needs this: encrypting the escaped form would store the
    /// escape as part of the user's text for ever.
    /// </summary>
    public static string? FromPlaintext(string? stored) =>
        stored is not null && stored.StartsWith(PlainMarker, StringComparison.Ordinal)
            ? stored[PlainMarker.Length..]
            : stored;
}
