namespace SAV.Core;

/// <summary>
/// Decides when the five-second poll must rebuild the account list instead of
/// only re-colouring the rows it already has.
///
/// <para>Why this exists: the poll re-applies Steam's live signals to existing
/// rows, and a newly remembered account is not a row until a full refresh. On
/// the real machine (round 13, 2026-12-18) an account added in Steam's own
/// sign-in window was still missing three minutes later, and because the
/// active account had no row, SAV showed nobody as active while Steam was
/// signed in. Nothing was claimed falsely, but the screen was stale with
/// nothing on it saying so.</para>
///
/// <para>Only additions count. A failed or half-written read of
/// <c>loginusers.vdf</c> can drop identifiers but can never invent one, so
/// reacting to removals would let a torn read rebuild the list with accounts
/// missing; reacting to additions cannot. A read that reports an error is
/// ignored outright -- an unreadable list is not an empty one.</para>
/// </summary>
public static class AccountDiscovery
{
    /// <param name="listed">
    /// The AccountIDs Steam reported when the list was last rebuilt.
    /// </param>
    /// <param name="rememberedNow">What Steam reports now.</param>
    /// <param name="readError">
    /// The adapter's <see cref="ISteamAdapter.AccountListError"/> for the read
    /// that produced <paramref name="rememberedNow"/>; non-null means it failed.
    /// </param>
    /// <returns>True when Steam now remembers an account the list was not built from.</returns>
    public static bool HasUnlistedAccount(
        IReadOnlySet<uint> listed,
        IReadOnlyList<SteamAccountInfo> rememberedNow,
        string? readError)
    {
        ArgumentNullException.ThrowIfNull(listed);
        ArgumentNullException.ThrowIfNull(rememberedNow);

        if (readError is not null) return false;

        foreach (var account in rememberedNow)
        {
            if (account.Identity.IsValid && !listed.Contains(account.Identity.AccountId)) return true;
        }
        return false;
    }
}
