using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace SAV.Infrastructure;

/// <summary>
/// Windows DPAPI at <see cref="DataProtectionScope.CurrentUser"/>.
///
/// <para><b>What this protects against:</b> another user on this machine
/// reading SAV's database, and the file turning up somewhere else -- a copied
/// backup, a synced folder, a disk taken out of the machine.</para>
///
/// <para><b>What it does not protect against:</b> anything running as this
/// Windows user. Code running as them can call Unprotect exactly as SAV does.
/// That limit is stated in KNOWN_LIMITATIONS.md in those words, because a
/// security claim that oversells itself is worse than none.</para>
///
/// <para>Nothing here touches a Steam secret. The only bytes that reach this
/// class are strings the user typed into SAV: an alias, a group name, a note.
/// Steam's own files are never read by this path, and Steam's account names
/// and ids are deliberately left in the clear -- Steam keeps the same values
/// unencrypted in loginusers.vdf beside SAV's database, so encrypting SAV's
/// copy would protect nothing and claim something.</para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : IDataProtector
{
    /// <summary>
    /// Extra entropy mixed into every operation, so a blob protected by SAV
    /// cannot be opened by another application running as the same user
    /// simply by passing it to Unprotect. It is not a secret -- it is in the
    /// source -- and it is not doing the protecting; the user's DPAPI master
    /// key is. It raises the bar from "any process as this user" to "any
    /// process as this user that knows it is SAV's".
    /// </summary>
    private static readonly byte[] Entropy =
        "SteamAccountVault.metadata.v1"u8.ToArray();

    public byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        return ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        return ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
    }
}
