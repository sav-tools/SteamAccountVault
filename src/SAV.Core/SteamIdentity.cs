namespace SAV.Core;

/// <summary>
/// A Steam account identity, which exists in two numeric spaces that must never
/// be compared directly:
/// <list type="bullet">
///   <item>the 32-bit <b>AccountID</b>, used by <c>ActiveProcess\ActiveUser</c>
///         and by <c>userdata\&lt;id&gt;</c> folder names;</item>
///   <item>the 64-bit <b>SteamID64</b>, used by <c>loginusers.vdf</c> keys and by
///         <c>config.vdf</c>'s <c>SteamID</c> values.</item>
/// </list>
/// Comparing across the two spaces without converting produces false results —
/// a mistake made and corrected during the Phase 0 investigation.
/// </summary>
public readonly record struct SteamIdentity
{
    /// <summary>Offset between the AccountID and SteamID64 spaces for the public universe.</summary>
    public const ulong SteamId64Base = 76561197960265728UL;

    private SteamIdentity(uint accountId) => AccountId = accountId;

    /// <summary>The 32-bit AccountID. Zero means "no account".</summary>
    public uint AccountId { get; }

    /// <summary>The 64-bit SteamID64.</summary>
    public ulong SteamId64 => SteamId64Base + AccountId;

    public bool IsValid => AccountId != 0;

    public static SteamIdentity FromAccountId(uint accountId) => new(accountId);

    public static SteamIdentity FromSteamId64(ulong steamId64)
    {
        if (steamId64 < SteamId64Base)
            throw new ArgumentOutOfRangeException(nameof(steamId64),
                $"{steamId64} is below the SteamID64 base; it is probably an AccountID.");

        var account = steamId64 - SteamId64Base;
        if (account > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(steamId64), "AccountID overflows 32 bits.");

        return new SteamIdentity((uint)account);
    }

    public static bool TryParseSteamId64(string? text, out SteamIdentity identity)
    {
        identity = default;
        // The base itself is AccountID zero, which means "no account".
        if (!ulong.TryParse(text, out var raw) || raw <= SteamId64Base) return false;
        var account = raw - SteamId64Base;
        if (account > uint.MaxValue) return false;
        identity = new SteamIdentity((uint)account);
        return true;
    }

    /// <summary>
    /// A short, non-identifying handle for logs, diagnostics and documents: the
    /// last four digits of the SteamID64. Full identifiers are never written to
    /// logs or committed files.
    /// </summary>
    public string Handle
    {
        get
        {
            var s = SteamId64.ToString();
            return "..." + s[^4..];
        }
    }

    public override string ToString() => Handle;
}
