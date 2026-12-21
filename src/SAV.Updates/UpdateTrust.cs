namespace SAV.Updates;

/// <summary>A public key SAV accepts release manifests from.</summary>
/// <param name="KeyId">Lower-case hex of the first 16 bytes of SHA-256 over
/// <paramref name="SubjectPublicKeyInfo"/>. Derived, never chosen: see
/// <see cref="ManifestSignature.KeyIdOf"/>.</param>
/// <param name="SubjectPublicKeyInfo">DER SubjectPublicKeyInfo of an ECDSA
/// P-256 public key.</param>
public sealed record PinnedKey(string KeyId, byte[] SubjectPublicKeyInfo);

/// <summary>
/// Everything SAV trusts about where releases come from. Compiled into the
/// binary; nothing in a network response can add to it or change it.
///
/// <para>Three levels, decided by what is configured, never by what a
/// response says:</para>
/// <list type="bullet">
/// <item><b>No repository</b>: checking for updates is unavailable and the
/// UI says so.</item>
/// <item><b>Repository, no pinned key</b>: SAV may look for a newer release
/// and offer a link to its release PAGE, but never downloads a package. An
/// installer nobody can verify is never run.</item>
/// <item><b>Repository and at least one pinned key</b>: full verified
/// updates.</item>
/// </list>
/// </summary>
public sealed record UpdateTrust
{
    public const string ProductId = "SteamAccountVault";
    public const string Channel = "stable";
    public const string Architecture = "win-x64";

    /// <summary>GitHub owner, or null when no repository is approved yet.</summary>
    public string? Owner { get; init; }

    /// <summary>GitHub repository name, or null when none is approved yet.</summary>
    public string? Repository { get; init; }

    public IReadOnlyList<PinnedKey> Keys { get; init; } = [];

    /// <summary>
    /// The only hosts a request or a redirect may reach. HTTPS only, port 443.
    /// See UPDATE_SECURITY_DESIGN.md for how this list was measured.
    /// </summary>
    public IReadOnlyList<string> ApprovedHosts { get; init; } =
    [
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
    ];

    public bool HasRepository =>
        IsSafeName(Owner) && IsSafeName(Repository);

    public bool CanVerify => HasRepository && Keys.Count > 0;

    /// <summary>The release page for a tag, built here rather than taken
    /// from a response, so a response cannot point the user elsewhere.</summary>
    public Uri ReleasePage(string? tag = null) => tag is null
        ? new Uri($"https://github.com/{Owner}/{Repository}/releases")
        : new Uri($"https://github.com/{Owner}/{Repository}/releases/tag/{Uri.EscapeDataString(tag)}");

    internal Uri ReleasesApi() =>
        new($"https://api.github.com/repos/{Owner}/{Repository}/releases?per_page=100");

    internal Uri AssetDownload(string tag, string fileName) =>
        new($"https://github.com/{Owner}/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(fileName)}");

    /// <summary>GitHub's rule for owner and repository names, tightened:
    /// letters, digits, '-', '_' and '.', no leading dot.</summary>
    internal static bool IsSafeName(string? s) =>
        !string.IsNullOrEmpty(s) && s.Length <= 100 && s[0] != '.' &&
        s.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_' or '.');
}
