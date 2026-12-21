namespace SAV.Core;

/// <summary>
/// Works out what a batch of group renames should do, before any of it is
/// applied.
///
/// <para>Why this is a separate pure function rather than a loop in the
/// dialog: applying renames one at a time against live data makes each rename
/// see the results of the last. An independent review proved the consequence
/// with two rows in one dialog session -- rename A to B and B to C, and
/// because the rows are processed in sorted order, A's accounts were moved to
/// B and then picked up again by the second rename and moved on to C. Both
/// saves returned true, the dialog closed reporting success, and which account
/// had been in which group was gone. A straight swap of two names did the same
/// thing, collapsing both groups into one.</para>
///
/// <para>So every rename is resolved against the groups as they were when the
/// user pressed Save, never against a group another rename in the same batch
/// has just produced.</para>
/// </summary>
public static class GroupRenamePlan
{
    /// <summary>One rename the user asked for. A null or blank <paramref
    /// name="To"/> means "take this group away", which keeps the accounts and
    /// clears their group.</summary>
    public readonly record struct Rename(string From, string? To);

    /// <summary>An account that has to be saved, by its index in the list that
    /// was passed in, and the group it must end up with.</summary>
    public readonly record struct Assignment(int Index, string? Group);

    /// <param name="currentGroups">
    /// Each account's group as it is now, in list order. Nulls and blanks are
    /// accounts with no group, which no rename can affect.
    /// </param>
    /// <param name="renames">What the user asked for, in any order.</param>
    /// <returns>
    /// Only the accounts whose group actually changes. An empty result means
    /// the batch is a no-op -- which the caller must be able to tell apart
    /// from success, because "renamed nothing" used to report true.
    /// </returns>
    public static List<Assignment> Build(
        IReadOnlyList<string?> currentGroups, IReadOnlyList<Rename> renames)
    {
        ArgumentNullException.ThrowIfNull(currentGroups);
        ArgumentNullException.ThrowIfNull(renames);

        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in renames)
        {
            if (string.IsNullOrWhiteSpace(from)) continue;

            var target = string.IsNullOrWhiteSpace(to) ? null : to.Trim();

            // First rename for a given source wins. Two rows cannot name the
            // same source group through the dialog -- the rows come from the
            // distinct group names -- but a caller is not required to know
            // that, and silently applying the second would be a lost edit.
            map.TryAdd(from.Trim(), target);
        }

        var work = new List<Assignment>();
        for (var i = 0; i < currentGroups.Count; i++)
        {
            var now = currentGroups[i];
            if (string.IsNullOrWhiteSpace(now)) continue;

            // Looked up by the group the account is in NOW, from a map built
            // entirely from the originals. This is the whole point: nothing in
            // this loop can see another rename's output.
            if (!map.TryGetValue(now.Trim(), out var target)) continue;

            if (string.Equals(now, target, StringComparison.Ordinal)) continue;
            work.Add(new Assignment(i, target));
        }

        return work;
    }
}
