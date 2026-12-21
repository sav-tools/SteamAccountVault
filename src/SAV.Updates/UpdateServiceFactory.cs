namespace SAV.Updates;

/// <summary>Builds the updater the application ships with.</summary>
public static class UpdateServiceFactory
{
    public static UpdateService CreateShipped(string dataRoot)
    {
        var trust = ShippedTrust.Current;
        var staging = new UpdateStaging(dataRoot);
#if SAV_TEST_IDENTITY
        IReleaseSource source = new DirectoryReleaseSource(TestIdentityTrust.ReleaseFolder);
#else
        IReleaseSource source = new GitHubReleaseSource(trust, new SafeHttp(trust));
#endif
        return new UpdateService(trust, source, staging);
    }
}

#if SAV_TEST_IDENTITY
/// <summary>
/// Isolated end-to-end tests only: releases served from a local folder laid
/// out like GitHub (<c>&lt;folder&gt;\v1.0.4\&lt;asset&gt;</c>). Only the TRANSPORT
/// differs from production; the signature, manifest, length, hash, staging,
/// handoff and outcome checks are the same code. Never compiled into a release.
/// </summary>
internal sealed class DirectoryReleaseSource(string folder) : IReleaseSource
{
    public Task<ReleaseCandidate?> FindLatestStableAsync(CancellationToken ct)
    {
        ReleaseCandidate? best = null;
        foreach (var d in Directory.EnumerateDirectories(folder))
        {
            var tag = Path.GetFileName(d);
            if (tag.Length < 6 || tag[0] != 'v' || !ReleaseVersion.TryParse(tag[1..], out var v) || tag != "v" + v) continue;
            if (best is null || v > best.Version) best = new ReleaseCandidate(tag, v, new Uri("https://example.invalid/releases/" + tag));
        }
        return Task.FromResult(best);
    }

    public async Task<byte[]> GetAssetAsync(ReleaseCandidate release, string fileName, int maxBytes, CancellationToken ct)
    {
        if (!ReleaseManifest.IsSafeFileName(fileName)) throw new UpdateRejectedException(RejectionReason.UnsafeFileName);
        var path = Path.Combine(folder, release.Tag, fileName);
        if (!File.Exists(path)) return [];
        if (new FileInfo(path).Length > maxBytes) throw new UpdateRejectedException(RejectionReason.ResponseTooLarge);
        return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
    }

    public async Task DownloadAssetAsync(ReleaseCandidate release, ReleasePackage package, Stream sink,
        IProgress<long>? progress, CancellationToken ct)
    {
        if (!ReleaseManifest.IsSafeFileName(package.FileName)) throw new UpdateRejectedException(RejectionReason.UnsafeFileName);
        await using var source = File.OpenRead(Path.Combine(folder, release.Tag, package.FileName));
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > package.Length) throw new UpdateRejectedException(RejectionReason.LengthMismatch);
            await sink.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            progress?.Report(total);
        }
        if (total != package.Length) throw new UpdateRejectedException(RejectionReason.LengthMismatch);
    }
}
#endif
