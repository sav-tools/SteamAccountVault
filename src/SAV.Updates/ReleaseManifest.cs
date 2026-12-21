using System.Globalization;
using System.Text.Json;

namespace SAV.Updates;

public enum PackageType { Installer, Portable }

/// <summary>One downloadable file, exactly as the signed manifest names it.</summary>
public sealed record ReleasePackage(PackageType Type, string FileName, long Length, string Sha256);

/// <summary>
/// A release manifest whose signature has ALREADY been verified, parsed and
/// checked field by field. There is no public constructor: the only way to
/// get one is <see cref="Parse"/>, after <see cref="ManifestSignature.Verify"/>.
///
/// <para>Format <c>sav-release/1</c>:</para>
/// <code>
/// {
///   "format": "sav-release/1",
///   "productId": "SteamAccountVault",
///   "releaseId": "v1.0.3",
///   "version": "1.0.3",
///   "channel": "stable",
///   "architecture": "win-x64",
///   "published": "2026-12-19T12:00:00Z",
///   "notes": { "en": "...", "ar": "..." },
///   "packages": [
///     { "type": "installer", "fileName": "SAV_v1.0.3_Setup.exe",
///       "length": 49912345, "sha256": "64 lower-case hex digits" },
///     { "type": "portable", "fileName": "SAV_v1.0.3_Portable_win-x64.zip", ... }
///   ]
/// }
/// </code>
/// <para>Unknown properties, duplicate properties and duplicate package
/// types are refused, not ignored: a field this version does not understand
/// may be one a later version relies on for safety.</para>
/// </summary>
public sealed class ReleaseManifest
{
    public const int MaxBytes = 64 * 1024;
    public const long MaxPackageBytes = 256L * 1024 * 1024;
    public const int MaxNotesChars = 8000;

    public required ReleaseVersion Version { get; init; }
    public required string ReleaseId { get; init; }
    public required DateTimeOffset Published { get; init; }
    public required string NotesEnglish { get; init; }
    public required string NotesArabic { get; init; }
    public required IReadOnlyList<ReleasePackage> Packages { get; init; }

    private ReleaseManifest() { }

    public ReleasePackage? Package(PackageType type) => Packages.FirstOrDefault(p => p.Type == type);

    /// <summary>The only file name a package of this type and version may have.</summary>
    public static string ExpectedFileName(PackageType type, ReleaseVersion version) => type switch
    {
        PackageType.Installer => $"SAV_v{version}_Setup.exe",
        PackageType.Portable => $"SAV_v{version}_Portable_win-x64.zip",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>
    /// Parses verified manifest bytes. Throws <see cref="UpdateRejectedException"/>
    /// for anything that is not exactly a stable win-x64 SAV release.
    /// </summary>
    public static ReleaseManifest Parse(ReadOnlySpan<byte> verifiedBytes)
    {
        if (verifiedBytes.Length > MaxBytes) throw Reject(RejectionReason.ManifestTooLarge);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(verifiedBytes.ToArray(), new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 8,
            });
        }
        catch (JsonException) { throw Reject(RejectionReason.ManifestMalformed); }

        using (doc)
        {
            var root = doc.RootElement;
            var fields = Fields(root, "format", "productId", "releaseId", "version", "channel",
                "architecture", "published", "notes", "packages");

            if (Str(fields, "format") != "sav-release/1") throw Reject(RejectionReason.ManifestMalformed);
            if (Str(fields, "productId") != UpdateTrust.ProductId) throw Reject(RejectionReason.WrongProduct);
            if (Str(fields, "channel") != UpdateTrust.Channel) throw Reject(RejectionReason.WrongChannel);
            if (Str(fields, "architecture") != UpdateTrust.Architecture) throw Reject(RejectionReason.WrongArchitecture);

            var versionText = Str(fields, "version");
            // Strict: exactly MAJOR.MINOR.PATCH, nothing ReleaseVersion would
            // tolerate for a file version (a fourth part, build metadata).
            if (!ReleaseVersion.TryParse(versionText, out var version) || version.ToString() != versionText)
                throw Reject(RejectionReason.VersionInvalid);

            var releaseId = Str(fields, "releaseId");
            if (releaseId != "v" + version) throw Reject(RejectionReason.ReleaseMismatch);

            if (!DateTimeOffset.TryParseExact(Str(fields, "published"), "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var published))
                throw Reject(RejectionReason.ManifestMalformed);

            var notes = Fields(fields["notes"], "en", "ar");
            var en = Str(notes, "en");
            var ar = Str(notes, "ar");
            if (en.Length > MaxNotesChars || ar.Length > MaxNotesChars) throw Reject(RejectionReason.ManifestMalformed);

            var packagesElement = fields["packages"];
            if (packagesElement.ValueKind != JsonValueKind.Array || packagesElement.GetArrayLength() is 0 or > 4)
                throw Reject(RejectionReason.ManifestMalformed);

            var packages = new List<ReleasePackage>();
            foreach (var p in packagesElement.EnumerateArray())
            {
                var pf = Fields(p, "type", "fileName", "length", "sha256");
                var type = Str(pf, "type") switch
                {
                    "installer" => PackageType.Installer,
                    "portable" => PackageType.Portable,
                    _ => throw Reject(RejectionReason.UnexpectedPackage),
                };
                if (packages.Any(x => x.Type == type)) throw Reject(RejectionReason.UnexpectedPackage);

                var name = Str(pf, "fileName");
                if (!IsSafeFileName(name) || name != ExpectedFileName(type, version))
                    throw Reject(RejectionReason.UnsafeFileName);

                if (pf["length"].ValueKind != JsonValueKind.Number || !pf["length"].TryGetInt64(out var length))
                    throw Reject(RejectionReason.ManifestMalformed);
                if (length is <= 0 or > MaxPackageBytes) throw Reject(RejectionReason.PackageTooLarge);

                var sha = Str(pf, "sha256");
                if (sha.Length != 64 || !sha.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
                    throw Reject(RejectionReason.HashMalformed);

                packages.Add(new ReleasePackage(type, name, length, sha));
            }

            return new ReleaseManifest
            {
                Version = version,
                ReleaseId = releaseId,
                Published = published,
                NotesEnglish = en,
                NotesArabic = ar,
                Packages = packages,
            };
        }
    }

    /// <summary>
    /// A bare file name SAV may create: no separators, no drive, no '..', no
    /// reserved device name, ASCII letters, digits, '.', '_' and '-' only.
    /// </summary>
    public static bool IsSafeFileName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 100) return false;
        if (name is "." or ".." || name.StartsWith('.') || name.EndsWith('.')) return false;
        if (!name.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-'))
            return false;
        var stem = name.Split('.')[0].ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "COM1" or "COM2" or "COM3" or "COM4"
            or "COM5" or "COM6" or "COM7" or "COM8" or "COM9" or "LPT1" or "LPT2" or "LPT3"
            or "LPT4" or "LPT5" or "LPT6" or "LPT7" or "LPT8" or "LPT9");
    }

    private static Dictionary<string, JsonElement> Fields(JsonElement obj, params string[] required)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw Reject(RejectionReason.ManifestMalformed);
        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
        {
            if (!required.Contains(p.Name, StringComparer.Ordinal)) throw Reject(RejectionReason.ManifestMalformed);
            if (!map.TryAdd(p.Name, p.Value)) throw Reject(RejectionReason.ManifestMalformed);   // duplicate
        }
        if (map.Count != required.Length) throw Reject(RejectionReason.ManifestMalformed);
        return map;
    }

    private static string Str(Dictionary<string, JsonElement> fields, string name) =>
        fields[name].ValueKind == JsonValueKind.String
            ? fields[name].GetString()!
            : throw Reject(RejectionReason.ManifestMalformed);

    private static UpdateRejectedException Reject(RejectionReason r) => new(r);
}
