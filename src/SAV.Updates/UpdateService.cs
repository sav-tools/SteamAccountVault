using System.Diagnostics;
using System.Net.Sockets;

namespace SAV.Updates;

public enum UpdateCheckState
{
    /// <summary>This build has no approved release repository.</summary>
    NotConfigured,
    /// <summary>No stable release newer than the running version.</summary>
    UpToDate,
    /// <summary>A newer release exists, but this build has no pinned signing
    /// key, so it can only offer a link to the release page.</summary>
    LinkOnly,
    /// <summary>A newer release with a valid signed manifest.</summary>
    Available,
    /// <summary>The release server could not be reached.</summary>
    Offline,
    /// <summary>A release was found but failed verification. Nothing from it is used.</summary>
    Invalid,
    /// <summary>The server answered with an error (for example rate limiting).</summary>
    Error,
}

public sealed record UpdateCheckResult(
    UpdateCheckState State,
    ReleaseCandidate? Release = null,
    ReleaseManifest? Manifest = null,
    RejectionReason? Rejection = null)
{
    /// <summary>
    /// The record of the newest release accepted so far was damaged and has
    /// been started again. See <see cref="UpdateState.HistoryLost"/>.
    /// </summary>
    public bool HistoryLost { get; init; }
}

/// <summary>
/// The updater's whole decision path, with no UI in it. Every step that can
/// say no says it here, where a unit test can see it.
/// </summary>
public sealed class UpdateService(UpdateTrust trust, IReleaseSource source, UpdateStaging staging,
    Func<DateTimeOffset>? clock = null) : IUpdateEngine
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);

    public UpdateTrust Trust => trust;
    public UpdateStaging Staging => staging;
    public bool HasRepository => trust.HasRepository;
    public DateTimeOffset? LastCheckUtc => UpdateState.Load(staging.Directory).LastCheckUtc;
    public string StagingDirectory => staging.Directory;

    public async Task<UpdateCheckResult> CheckAsync(ReleaseVersion installed, CancellationToken ct)
    {
        if (!trust.HasRepository) return new UpdateCheckResult(UpdateCheckState.NotConfigured);

        try
        {
            var release = await source.FindLatestStableAsync(ct).ConfigureAwait(false);
            if (release is null || release.Version <= installed)
            {
                return new UpdateCheckResult(UpdateCheckState.UpToDate, release) { HistoryLost = NoteCheck() };
            }

            if (!trust.CanVerify)
            {
                return new UpdateCheckResult(UpdateCheckState.LinkOnly, release) { HistoryLost = NoteCheck() };
            }

            // Signature file first, then the manifest, then VERIFY, then parse.
            var signature = await source.GetAssetAsync(release, GitHubReleaseSource.SignatureFile,
                ManifestSignature.MaxSignatureFileBytes, ct).ConfigureAwait(false);
            var manifestBytes = await source.GetAssetAsync(release, GitHubReleaseSource.ManifestFile,
                ReleaseManifest.MaxBytes, ct).ConfigureAwait(false);

            ManifestSignature.Verify(manifestBytes, signature, trust);
            var manifest = ReleaseManifest.Parse(manifestBytes);

            // The signed manifest must describe the release it was found in.
            if (manifest.ReleaseId != release.Tag || manifest.Version != release.Version)
                throw new UpdateRejectedException(RejectionReason.ReleaseMismatch);

            // Never go backwards from what has already been accepted: a replayed
            // older (validly signed) manifest is stale, not "the latest". A
            // record that cannot be read right now is not an empty one, so
            // nothing is offered until it can be.
            if (StagingFolder.IsRedirected(staging.Directory))
                throw new UpdateRejectedException(RejectionReason.StagingUnsafe);
            var state = UpdateState.Load(staging.Directory, out var read);
            if (read == UpdateStateRead.Unavailable)
                throw new UpdateRejectedException(RejectionReason.HistoryUnavailable);
            if (state.HighestSeen is { } seen && manifest.Version < seen)
                throw new UpdateRejectedException(RejectionReason.StaleRelease);

            // And it has to be ON DISK before the release is offered, or the
            // rule above would forget it at the next start. A failed write is
            // harmless only when this version was recorded before.
            var recorded = state.HighestSeen is { } known && known >= manifest.Version;
            if (!Store(new UpdateState(_now(), manifest.Version.ToString())) && !recorded)
                throw new UpdateRejectedException(RejectionReason.HistoryUnavailable);
            var historyLost = state.HistoryLost || read == UpdateStateRead.Damaged;

            // A signed manifest for this version or older is never an update.
            if (manifest.Version <= installed)
                return new UpdateCheckResult(UpdateCheckState.UpToDate, release) { HistoryLost = historyLost };

            if (manifest.Package(PackageType.Installer) is null && manifest.Package(PackageType.Portable) is null)
                throw new UpdateRejectedException(RejectionReason.PackageMissing);

            return new UpdateCheckResult(UpdateCheckState.Available, release, manifest) { HistoryLost = historyLost };
        }
        catch (UpdateRejectedException ex)
        {
            return new UpdateCheckResult(UpdateCheckState.Invalid, Rejection: ex.Reason);
        }
        catch (Exception ex) when (IsOffline(ex, ct))
        {
            return new UpdateCheckResult(UpdateCheckState.Offline);
        }
        catch (HttpRequestException)
        {
            return new UpdateCheckResult(UpdateCheckState.Error);
        }
    }

    /// <summary>The package a given kind of install updates with.</summary>
    public static PackageType PackageFor(InstallKind kind) =>
        kind == InstallKind.Installed ? PackageType.Installer : PackageType.Portable;

    /// <summary>
    /// Downloads and verifies the package for <paramref name="kind"/>. Only
    /// callable with an <see cref="UpdateCheckState.Available"/> result, which
    /// only exists after the signature checked out.
    /// </summary>
    public Task<StagedPackage> DownloadAsync(UpdateCheckResult available, InstallKind kind,
        IProgress<long>? progress, CancellationToken ct)
    {
        if (available.State != UpdateCheckState.Available || available.Manifest is null || available.Release is null)
            throw new InvalidOperationException("Only a verified release can be downloaded.");

        var package = available.Manifest.Package(PackageFor(kind))
                      ?? throw new UpdateRejectedException(RejectionReason.PackageMissing);

        return staging.DownloadAsync(source, available.Release, package, progress, ct);
    }

    /// <summary>
    /// Re-verifies the staged installer through a held handle, writes the
    /// pending-update note, and returns the lease plus the exact process to
    /// start. Throws rather than hand off without the note: without it the
    /// next start could not tell success from failure.
    /// </summary>
    public (HandoffLease Lease, ProcessStartInfo Start) PrepareInstall(StagedPackage staged, UpdateCheckResult available,
        ReleaseVersion running)
    {
        if (staged.Package.Type != PackageType.Installer || available.Manifest is null)
            throw new UpdateRejectedException(RejectionReason.UnexpectedPackage);
        if (available.Manifest.Package(PackageType.Installer) != staged.Package)
            throw new UpdateRejectedException(RejectionReason.UnexpectedPackage);

        var lease = staging.OpenForHandoff(staged);
        try
        {
            var note = new PendingUpdate(running.ToString(), available.Manifest.Version.ToString(),
                available.Manifest.ReleaseId, staged.Package.FileName, staged.Package.Sha256, _now());
            if (!note.Save(staging.Directory)) throw new IOException("The update note could not be written.");
            return (lease, InstallerStart(lease.Path, staging.Directory));
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The installer command: silent, in update mode (wait for SAV to close,
    /// keep the old program files until the new ones are in, start SAV again
    /// afterwards). Deliberately no /D: the installer reuses the folder it
    /// recorded, which is the folder this copy is running from.
    /// </summary>
    public static ProcessStartInfo InstallerStart(string installerPath, string workingDirectory)
    {
        var start = new ProcessStartInfo
        {
            FileName = installerPath,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
        };
        start.ArgumentList.Add("/S");
        start.ArgumentList.Add("/UPDATE");
        return start;
    }

    /// <summary>
    /// Records that a check ran without accepting anything. Returns whether
    /// the history is known to be lost, and keeps saying so until a release is
    /// accepted: a check that found nothing new must not tidy the damage away.
    /// A record that cannot be read now is left exactly as it is.
    /// </summary>
    private bool NoteCheck()
    {
        var old = UpdateState.Load(staging.Directory, out var read);
        if (read == UpdateStateRead.Unavailable) return false;
        var lost = old.HistoryLost || read == UpdateStateRead.Damaged;
        Store(old with { LastCheckUtc = _now(), HistoryLost = lost });
        return lost;
    }

    private bool Store(UpdateState state)
    {
        try { staging.Prepare(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UpdateRejectedException) { return false; }
        return state.Save(staging.Directory);
    }

    /// <summary>
    /// Offline means no answer at all: DNS, connection, TLS or timeout. An
    /// HTTP status (404, 403 rate limit) is an answer, and is an error.
    /// A cancellation the user asked for is neither, and is rethrown.
    /// </summary>
    internal static bool IsOffline(Exception ex, CancellationToken ct)
    {
        if (ex is OperationCanceledException) return !ct.IsCancellationRequested;
        if (ex is TimeoutException) return true;
        if (ex is HttpRequestException h) return h.StatusCode is null;
        return ex is SocketException or IOException;
    }
}

/// <summary>
/// What the interface needs from the updater. <see cref="UpdateService"/> is
/// the real one; the desktop tests and the <c>--demo-update</c> renders use
/// scripted ones, so every on-screen state can be produced without a network.
/// </summary>
public interface IUpdateEngine
{
    /// <summary>True when this build names a release repository at all.</summary>
    bool HasRepository { get; }

    /// <summary>When a check last completed, from the updater's own state file.</summary>
    DateTimeOffset? LastCheckUtc { get; }

    /// <summary>The app-owned folder downloads are kept in.</summary>
    string StagingDirectory { get; }

    Task<UpdateCheckResult> CheckAsync(ReleaseVersion installed, CancellationToken ct);

    Task<StagedPackage> DownloadAsync(UpdateCheckResult available, InstallKind kind,
        IProgress<long>? progress, CancellationToken ct);

    (HandoffLease Lease, ProcessStartInfo Start) PrepareInstall(StagedPackage staged,
        UpdateCheckResult available, ReleaseVersion running);
}
