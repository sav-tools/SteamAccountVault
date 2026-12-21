namespace SAV.Core;

/// <summary>
/// Pairs what Steam remembers with what SAV has stored, so that neither side
/// can hide an account the other knows about.
///
/// <para>The account list used to be built from Steam's remembered sessions
/// alone. When Steam dropped a session -- a token rejected or revoked, which
/// its own logs show happening without warning -- the stored record went with
/// it from the interface: the user's own name for the account, its group,
/// their notes and their favourite all became unreachable. Nothing had been
/// deleted, but nothing could reach it either.</para>
///
/// <para>This lives in <c>SAV.Core</c> because the merge is the whole of that
/// behaviour, and in the WPF project nothing could test it.</para>
/// </summary>
public static class AccountListMerge
{
    /// <summary>One row of the account list: a Steam session, a record, or both.</summary>
    /// <param name="Steam">Null when Steam no longer remembers the account.</param>
    /// <param name="Record">Null when SAV has nothing stored for it yet.</param>
    public readonly record struct Pairing(SteamAccountInfo? Steam, AccountRecord? Record);

    /// <summary>
    /// Every account the user should see, Steam's first in the order Steam
    /// gave them, then the records Steam no longer remembers.
    ///
    /// <para>The forgotten ones come last deliberately: the accounts that can
    /// actually be switched to stay at the top, where the user is looking.</para>
    ///
    /// <para>Matching is by AccountID where both sides have one, and by
    /// account name otherwise, because a record saved before it was ever
    /// matched to a session has no identity. Matching on name as well is what
    /// stops one account appearing as two rows.</para>
    /// </summary>
    public static List<Pairing> Build(
        IEnumerable<SteamAccountInfo> steam,
        IEnumerable<AccountRecord> records)
    {
        ArgumentNullException.ThrowIfNull(steam);
        ArgumentNullException.ThrowIfNull(records);

        var stored = records.ToList();
        var paired = new List<Pairing>();
        var matched = new HashSet<Guid>();

        foreach (var s in steam)
        {
            // Skipping records already paired is load-bearing, not tidiness.
            // A record can match one session by AccountID and another by
            // account name, and without this it would be attached to both --
            // the user's own name for an account showing on two different
            // rows, each offering to switch somewhere else. Found by
            // One_record_is_never_claimed_by_two_sessions.
            var record = stored.FirstOrDefault(
                r => !matched.Contains(r.Id) && IsSameAccount(r, s));

            if (record is not null) matched.Add(record.Id);
            paired.Add(new Pairing(s, record));
        }

        foreach (var orphan in stored.Where(r => !matched.Contains(r.Id)))
            paired.Add(new Pairing(null, orphan));

        return paired;
    }

    private static bool IsSameAccount(AccountRecord record, SteamAccountInfo steam) =>
        IsSameAccount(record, steam.Identity.AccountId, steam.AccountName);

    /// <summary>
    /// Whether a stored record describes the account with this AccountID and
    /// account name.
    ///
    /// <para>Public because it was quietly duplicated. <c>ShellViewModel</c>
    /// had its own copy for the case where a list row has no record yet, and
    /// the copy was missing the empty-name guard below -- so a record with a
    /// blank <c>AccountName</c> matched every row whose name was also blank,
    /// which is every row for an account Steam has forgotten. One matcher,
    /// one set of rules.</para>
    ///
    /// <para>The name guard is not defensive tidiness: without it, two
    /// different accounts both reporting an empty name compare equal, and the
    /// user's own name for one of them lands on the other.</para>
    /// </summary>
    public static bool IsSameAccount(AccountRecord record, uint accountId, string? accountName)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (accountId != 0 && record.Identity?.AccountId == accountId) return true;

        return record.AccountName is { Length: > 0 }
               && accountName is { Length: > 0 }
               && string.Equals(record.AccountName, accountName, StringComparison.OrdinalIgnoreCase);
    }
}
