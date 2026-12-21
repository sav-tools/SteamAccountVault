using System.Text.Json;

namespace SAV.Updates;

/// <summary>The newest stable release a source knows of, before any verification.</summary>
public sealed record ReleaseCandidate(string Tag, ReleaseVersion Version, Uri Page);

/// <summary>
/// Where releases come from. Replaceable so tests (and a future mirror) can
/// supply releases without GitHub; every implementation's output is still
/// verified against the pinned key by <see cref="UpdateService"/>.
/// </summary>
public interface IReleaseSource
{
    /// <summary>The newest stable, non-draft, non-pre-release, or null if none.</summary>
    Task<ReleaseCandidate?> FindLatestStableAsync(CancellationToken ct);

    /// <summary>Raw bytes of a release asset, capped at <paramref name="maxBytes"/>.</summary>
    Task<byte[]> GetAssetAsync(ReleaseCandidate release, string fileName, int maxBytes, CancellationToken ct);

    /// <summary>Streams a package asset into <paramref name="sink"/>.</summary>
    Task DownloadAssetAsync(ReleaseCandidate release, ReleasePackage package, Stream sink,
        IProgress<long>? progress, CancellationToken ct);
}

/// <summary>
/// GitHub Releases for the ONE repository in <see cref="UpdateTrust"/>.
///
/// <para>Only two things are read from the API response: each release's tag
/// and its draft/pre-release flags. Every URL is built here from the pinned
/// owner, repository and tag; the response's own <c>html_url</c> and
/// <c>browser_download_url</c> are ignored, so a response cannot send SAV or
/// the user anywhere else.</para>
/// </summary>
public sealed class GitHubReleaseSource(UpdateTrust trust, SafeHttp http) : IReleaseSource
{
    public const string ManifestFile = "sav-release.json";
    public const string SignatureFile = "sav-release.json.sig";
    private const int MaxApiBytes = 1024 * 1024;

    public async Task<ReleaseCandidate?> FindLatestStableAsync(CancellationToken ct)
    {
        if (!trust.HasRepository) return null;

        var bytes = await http.GetBytesAsync(trust.ReleasesApi(), MaxApiBytes,
            "application/vnd.github+json", ct).ConfigureAwait(false);

        ReleaseCandidate? best = null;
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new UpdateRejectedException(RejectionReason.ManifestMalformed);

            foreach (var r in doc.RootElement.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object) continue;
                if (!Flag(r, "draft", out var draft) || draft) continue;
                if (!Flag(r, "prerelease", out var pre) || pre) continue;
                if (!r.TryGetProperty("tag_name", out var t) || t.ValueKind != JsonValueKind.String) continue;

                var tag = t.GetString()!;
                // Exactly "v" + MAJOR.MINOR.PATCH. A tag like "v1.0.3-beta" or
                // "1.0.3+x" is not a stable release, whatever its flags say.
                if (tag.Length < 6 || tag[0] != 'v' ||
                    !ReleaseVersion.TryParse(tag[1..], out var v) || tag != "v" + v) continue;

                if (best is null || v > best.Version)
                    best = new ReleaseCandidate(tag, v, trust.ReleasePage(tag));
            }
        }
        catch (JsonException)
        {
            throw new UpdateRejectedException(RejectionReason.ManifestMalformed);
        }

        return best;
    }

    public Task<byte[]> GetAssetAsync(ReleaseCandidate release, string fileName, int maxBytes, CancellationToken ct)
    {
        if (!ReleaseManifest.IsSafeFileName(fileName)) throw new UpdateRejectedException(RejectionReason.UnsafeFileName);
        return http.GetBytesAsync(trust.AssetDownload(release.Tag, fileName), maxBytes, "application/octet-stream", ct);
    }

    public Task DownloadAssetAsync(ReleaseCandidate release, ReleasePackage package, Stream sink,
        IProgress<long>? progress, CancellationToken ct)
    {
        if (!ReleaseManifest.IsSafeFileName(package.FileName))
            throw new UpdateRejectedException(RejectionReason.UnsafeFileName);
        return http.DownloadAsync(trust.AssetDownload(release.Tag, package.FileName), package.Length, sink, progress, ct);
    }

    private static bool Flag(JsonElement r, string name, out bool value)
    {
        value = false;
        if (!r.TryGetProperty(name, out var e)) return false;
        if (e.ValueKind == JsonValueKind.True) { value = true; return true; }
        return e.ValueKind == JsonValueKind.False;
    }
}
