namespace SAV.Core;

/// <summary>
/// Linking and merging records that name no Steam account (see
/// <see cref="AccountRecord.IsLinked"/>) -- the planning half, with no
/// storage in it, so every rule here is tested directly.
///
/// <para>Two different operations, kept apart on purpose:</para>
/// <list type="bullet">
/// <item><b>Link</b>: the chosen Steam account has no record of its own yet.
/// The unlinked record simply gains that account's identity; nothing else
/// about it changes.</item>
/// <item><b>Merge</b>: the chosen Steam account already has a record. Linking
/// there instead would leave two records naming one account, and
/// <see cref="AccountListMerge.Build"/> pairs only the first -- the second
/// would become an identity-bearing orphan shown as "Previously Remembered",
/// recreating the exact misreading this exists to remove. So the two records
/// become one, and every field where they disagree needs the user's own
/// choice.</item>
/// </list>
///
/// <para><b>Nothing here ever runs on its own.</b> <see cref="Suggest"/> only
/// ranks candidates for the user to look at; similar names are a hint, never
/// a decision, and no code path links or merges without the user picking
/// the target and pressing the button.</para>
/// </summary>
public static class LegacyRecordLink
{
    /// <summary>Why an account was suggested. Shown to the user, so they can judge it.</summary>
    public enum MatchReason
    {
        /// <summary>The record's alias is exactly the Steam login name, ignoring case.</summary>
        AliasIsAccountName,

        /// <summary>The record's alias is exactly the Steam profile (persona) name, ignoring case.</summary>
        AliasIsPersonaName,

        /// <summary>The alias appears inside the login name, or the login name inside the alias.</summary>
        AliasOverlapsAccountName,

        /// <summary>The alias appears inside the persona name, or the persona name inside the alias.</summary>
        AliasOverlapsPersonaName,
    }

    public sealed record Suggestion(SteamAccountInfo Steam, MatchReason Reason);

    /// <summary>
    /// Containment shorter than this is noise: a two-letter alias is inside
    /// half of all names.
    /// </summary>
    public const int MinimumOverlap = 3;

    /// <summary>
    /// Steam accounts whose names resemble this record's alias, strongest
    /// match first. Advice only.
    /// </summary>
    public static IReadOnlyList<Suggestion> Suggest(AccountRecord record, IEnumerable<SteamAccountInfo> steam)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(steam);

        var alias = record.Alias.Trim();
        if (alias.Length == 0) return [];

        var found = new List<Suggestion>();
        foreach (var s in steam)
        {
            if (ReasonFor(alias, s) is { } reason) found.Add(new Suggestion(s, reason));
        }

        // Stable: equal reasons keep Steam's own order.
        return found.OrderBy(f => f.Reason).ToList();
    }

    private static MatchReason? ReasonFor(string alias, SteamAccountInfo steam)
    {
        var login = steam.AccountName.Trim();
        var persona = (steam.PersonaName ?? "").Trim();

        if (login.Length > 0 && string.Equals(alias, login, StringComparison.OrdinalIgnoreCase))
            return MatchReason.AliasIsAccountName;
        if (persona.Length > 0 && string.Equals(alias, persona, StringComparison.OrdinalIgnoreCase))
            return MatchReason.AliasIsPersonaName;
        if (Overlaps(alias, login)) return MatchReason.AliasOverlapsAccountName;
        if (Overlaps(alias, persona)) return MatchReason.AliasOverlapsPersonaName;
        return null;
    }

    private static bool Overlaps(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        return shorter.Length >= MinimumOverlap
               && longer.Contains(shorter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The record a link produces: the unlinked record, unchanged except that
    /// it now names <paramref name="steam"/>. Alias, group, notes, colour,
    /// favourite, archived and dates all carry over as they are.
    /// </summary>
    public static AccountRecord Link(AccountRecord unlinked, SteamAccountInfo steam)
    {
        ArgumentNullException.ThrowIfNull(unlinked);
        ArgumentNullException.ThrowIfNull(steam);

        if (unlinked.IsLinked)
            throw new InvalidOperationException("This record already names a Steam account.");
        if (!steam.Identity.IsValid || steam.AccountName.Trim().Length == 0)
            throw new InvalidOperationException("The Steam account has no identity to link to.");

        return unlinked with
        {
            Identity = steam.Identity,
            AccountName = steam.AccountName,
        };
    }
}

/// <summary>A field two records may disagree on when they are merged.</summary>
public enum MergeField
{
    Alias,
    Group,
    Notes,
    Color,
    Favorite,
    Archived,
}

/// <summary>Which side's value the user chose for a field.</summary>
public enum MergeChoice
{
    /// <summary>Keep the value on the record already linked to the Steam account.</summary>
    Linked,

    /// <summary>Keep the value on the unlinked record being merged in.</summary>
    Unlinked,

    /// <summary>Keep both. Notes only: the two texts are joined, linked first.</summary>
    Both,
}

/// <summary>Thrown when a merge is applied without a choice for every conflict.</summary>
public sealed class MergeChoiceMissingException : Exception
{
    public MergeChoiceMissingException(IReadOnlyList<MergeField> missing)
        : base("A choice is needed for every field the two records disagree on.") => Missing = missing;

    public MergeChoiceMissingException() : base("A choice is needed for every conflicting field.") => Missing = [];

    public MergeChoiceMissingException(string message, Exception innerException)
        : base(message, innerException) => Missing = [];

    public IReadOnlyList<MergeField> Missing { get; }
}

/// <summary>
/// Merging an unlinked record into the record already linked to a Steam
/// account, as a plan the user confirms.
///
/// <para>The linked record survives, keeping its id, so the switch history
/// already attached to it stays attached. Its identity is never changed by a
/// merge. Every other field follows one rule: where only one side has a
/// value, that value is kept, so nothing the user typed is dropped; where
/// both sides have a value and they differ, it is a conflict and
/// <see cref="Apply"/> refuses to guess.</para>
///
/// <para>Favourite and archived are conflicts too when they differ. Each has
/// a visible consequence -- archiving hides the account from the list -- and
/// a merge that quietly archived the account the user switches to every day
/// would be the kind of surprise this feature exists to remove.</para>
/// </summary>
public sealed class RecordMergePlan
{
    private RecordMergePlan(AccountRecord linked, AccountRecord unlinked, IReadOnlyList<MergeField> conflicts)
    {
        Linked = linked;
        Unlinked = unlinked;
        Conflicts = conflicts;
    }

    /// <summary>The record that survives: already linked to the Steam account.</summary>
    public AccountRecord Linked { get; }

    /// <summary>The record being merged in and then removed.</summary>
    public AccountRecord Unlinked { get; }

    /// <summary>Fields the user must choose for, in a fixed order.</summary>
    public IReadOnlyList<MergeField> Conflicts { get; }

    public static RecordMergePlan Build(AccountRecord linked, AccountRecord unlinked)
    {
        ArgumentNullException.ThrowIfNull(linked);
        ArgumentNullException.ThrowIfNull(unlinked);

        if (linked.Id == unlinked.Id)
            throw new InvalidOperationException("A record cannot be merged with itself.");
        if (!linked.IsLinked)
            throw new InvalidOperationException("The surviving record must name a Steam account.");
        if (unlinked.IsLinked)
            throw new InvalidOperationException("Only a record that names no Steam account can be merged in.");

        // A placeholder alias and null group and notes stand in for fields
        // that would not decrypt. Planning against them would present the
        // placeholder as the user's value and could drop the real one.
        if (linked.ProtectedFieldsUnreadable || unlinked.ProtectedFieldsUnreadable)
            throw new InvalidOperationException("A record whose details cannot be decrypted here cannot be merged.");

        var conflicts = new List<MergeField>();
        if (!string.Equals(linked.AliasKey(), unlinked.AliasKey(), StringComparison.Ordinal))
            conflicts.Add(MergeField.Alias);
        if (Differ(linked.Group, unlinked.Group, StringComparison.OrdinalIgnoreCase))
            conflicts.Add(MergeField.Group);
        if (Differ(linked.Notes, unlinked.Notes, StringComparison.Ordinal))
            conflicts.Add(MergeField.Notes);
        if (Differ(linked.Color, unlinked.Color, StringComparison.OrdinalIgnoreCase))
            conflicts.Add(MergeField.Color);
        if (linked.Favorite != unlinked.Favorite)
            conflicts.Add(MergeField.Favorite);
        if (linked.Archived != unlinked.Archived)
            conflicts.Add(MergeField.Archived);

        return new RecordMergePlan(linked, unlinked, conflicts);
    }

    /// <summary>Both present and different. A value on one side only is not a conflict.</summary>
    private static bool Differ(string? a, string? b, StringComparison comparison) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && !string.Equals(a.Trim(), b.Trim(), comparison);

    /// <summary>
    /// The merged record. Throws <see cref="MergeChoiceMissingException"/>
    /// unless every conflict has a choice; a choice for a field that is not
    /// in conflict is ignored, because there is nothing to choose between.
    /// </summary>
    public AccountRecord Apply(IReadOnlyDictionary<MergeField, MergeChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);

        var missing = Conflicts.Where(c => !choices.ContainsKey(c)).ToList();
        if (missing.Count > 0) throw new MergeChoiceMissingException(missing);

        foreach (var (field, choice) in choices)
        {
            if (choice == MergeChoice.Both && field != MergeField.Notes && Conflicts.Contains(field))
                throw new ArgumentException($"Only notes can keep both values, not {field}.", nameof(choices));
        }

        MergeChoice ChoiceFor(MergeField f) =>
            Conflicts.Contains(f) ? choices[f] : MergeChoice.Linked;

        string? Pick(MergeField f, string? linked, string? unlinked)
        {
            if (string.IsNullOrWhiteSpace(linked)) return unlinked;
            if (string.IsNullOrWhiteSpace(unlinked)) return linked;
            return ChoiceFor(f) == MergeChoice.Unlinked ? unlinked : linked;
        }

        bool PickFlag(MergeField f, bool linked, bool unlinked) =>
            ChoiceFor(f) == MergeChoice.Unlinked ? unlinked : linked;

        var notes = ChoiceFor(MergeField.Notes) == MergeChoice.Both
            ? Linked.Notes!.TrimEnd() + "\n\n" + Unlinked.Notes!.TrimStart()
            : Pick(MergeField.Notes, Linked.Notes, Unlinked.Notes);

        return Linked with
        {
            Alias = ChoiceFor(MergeField.Alias) == MergeChoice.Unlinked ? Unlinked.Alias : Linked.Alias,
            Group = Pick(MergeField.Group, Linked.Group, Unlinked.Group),
            Notes = notes,
            Color = Pick(MergeField.Color, Linked.Color, Unlinked.Color),
            Favorite = PickFlag(MergeField.Favorite, Linked.Favorite, Unlinked.Favorite),
            Archived = PickFlag(MergeField.Archived, Linked.Archived, Unlinked.Archived),

            // Facts, not preferences, so not the user's to choose: the
            // latest verified sign-in either record knew of, and the earlier
            // creation date.
            LastVerifiedLogin = Latest(Linked.LastVerifiedLogin, Unlinked.LastVerifiedLogin),
            Created = Linked.Created <= Unlinked.Created ? Linked.Created : Unlinked.Created,
        };
    }

    private static DateTimeOffset? Latest(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : (a > b ? a : b);
}
