using System.Text;

namespace SAV.Core;

/// <summary>
/// SAV's own record for an account: the organisational metadata the user
/// controls, which is entirely separate from what Steam knows.
///
/// <para>Deliberately contains <b>no</b> credential field of any kind. There is
/// nowhere in this type to put a password, a token or a Steam Guard secret, by
/// design — the type system is the first line of the security contract.</para>
///
/// <para>Removing a record removes it from SAV only. It never affects the actual
/// Steam account.</para>
/// </summary>
public sealed record AccountRecord
{
    public required Guid Id { get; init; }

    /// <summary>The Steam account this record describes, if it has been matched to one.</summary>
    public SteamIdentity? Identity { get; init; }

    /// <summary>
    /// True when this record names a Steam account -- an AccountID or a Steam
    /// login name. Both only ever arrive from Steam's own files: SAV creates a
    /// record from a row Steam listed, and copies the identity across.
    ///
    /// <para>A record with neither is a label with nothing behind it. The
    /// three records imported from the 0.3-0.5 preview's <c>catalog.json</c>
    /// are this shape: that file never stored an account name or a SteamID,
    /// only an alias, a group and two flags. Calling such a record
    /// "Previously Remembered" says Steam once remembered it and then lost
    /// it, which nothing supports, and it is the wording that made a user
    /// believe two sessions had been evicted when Steam had lost nothing.</para>
    /// </summary>
    public bool IsLinked => Identity is { AccountId: > 0 } || AccountName is { Length: > 0 };

    /// <summary>Steam login name, as discovered from Steam. Personal data, never logged in the clear.</summary>
    public string? AccountName { get; init; }

    /// <summary>The user's own label for this account. Required, and what the UI sorts by.</summary>
    public required string Alias { get; init; }

    public string? Group { get; init; }
    public bool Favorite { get; init; }
    public bool Archived { get; init; }

    /// <summary>Hex colour such as <c>#3B82F6</c>, or null for the theme default.</summary>
    public string? Color { get; init; }

    public string? Notes { get; init; }

    /// <summary>When SAV last <i>verified</i> a successful sign-in — not merely attempted one.</summary>
    public DateTimeOffset? LastVerifiedLogin { get; init; }

    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset Updated { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// True when this record's protected fields -- the alias, group and notes
    /// the user typed -- are on disk but could not be decrypted here, because
    /// the database was protected by a different Windows user or on a
    /// different computer.
    ///
    /// <para>The record is still returned, with its id, Steam account name and
    /// flags intact. <b>It is never skipped and never emptied</b>: "we cannot
    /// read your alias" must not become "you have no alias", because the next
    /// save would then write that blank over the only copy.</para>
    ///
    /// <para>The store refuses to save a record carrying this flag for the
    /// same reason. It is not persisted; it describes this read.</para>
    /// </summary>
    public bool ProtectedFieldsUnreadable { get; init; }

    /// <summary>
    /// Validates and normalises a record. Rejects control characters and Unicode
    /// bidirectional overrides, which can be used to make one alias render as
    /// another — a trick worth blocking in a list the user picks accounts from.
    /// This check is carried over from the previous attempt, which got it right.
    /// </summary>
    public AccountRecord Validated()
    {
        if (Id == Guid.Empty) throw new InvalidDataException("Record id is required.");
        if (string.IsNullOrWhiteSpace(Alias)) throw new InvalidDataException("Alias is required.");

        var alias = Alias.Trim();
        var group = Group?.Trim();

        if (alias.Length > 100) throw new InvalidDataException("Alias is too long (max 100).");
        if (group is { Length: > 100 }) throw new InvalidDataException("Group is too long (max 100).");
        if (Notes is { Length: > 4000 }) throw new InvalidDataException("Notes are too long (max 4000).");
        if (AccountName is { Length: > 100 }) throw new InvalidDataException("Account name is too long.");

        foreach (var (value, field) in new[] { (alias, nameof(Alias)), (group, nameof(Group)) })
        {
            if (value is null) continue;
            if (value.Any(IsUnsafe))
                throw new InvalidDataException($"{field} contains a control or text-direction character.");
        }

        // Notes are the one field the user writes prose into, so line breaks
        // and tabs are allowed there and nowhere else. They are not allowed in
        // the alias, which has to render on one line in a card and feeds the
        // unique index, nor in a group name for the same reason.
        //
        // Everything else IsUnsafe rejects still applies to notes: a
        // text-direction override pasted into them would reorder the
        // surrounding interface, which matters more here than elsewhere
        // because SAV renders right-to-left in Arabic.
        if (Notes is not null && Notes.Any(IsUnsafeInProse))
            throw new InvalidDataException(
                $"{nameof(Notes)} contains a control or text-direction character.");

        if (Color is not null && !IsHexColor(Color))
            throw new InvalidDataException("Color must be a hex value such as #3B82F6.");

        return this with { Alias = alias, Group = group };
    }

    /// <summary>As <see cref="IsUnsafe"/>, but line breaks and tabs are text.</summary>
    private static bool IsUnsafeInProse(char c) =>
        c is not ('\n' or '\r' or '\t') && IsUnsafe(c);

    private static bool IsUnsafe(char c) =>
        char.IsControl(c)
        || c is >= '‪' and <= '‮'   // bidi embedding / override
        || c is >= '⁦' and <= '⁩';  // bidi isolates

    private static bool IsHexColor(string value) =>
        (value.Length is 4 or 7)
        && value[0] == '#'
        && value[1..].All(Uri.IsHexDigit);

    /// <summary>
    /// Key for duplicate-alias detection. Unicode-normalised and case-folded so
    /// two aliases that render identically are treated as the same.
    /// </summary>
    public string AliasKey() => AliasKeyFor(Alias);

    /// <summary>
    /// The same key for an alias that is not on a record yet, so a caller
    /// choosing a starting alias can tell whether it is already taken without
    /// re-implementing the normalisation and drifting from it.
    /// </summary>
    public static string AliasKeyFor(string alias) =>
        alias.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
}
