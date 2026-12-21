using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace SAV.Updates;

/// <summary>A package that was downloaded, measured and hashed, and moved into place.</summary>
public sealed record StagedPackage(ReleasePackage Package, string Path);

/// <summary>
/// The application-owned folder downloads are staged in:
/// <c>%LOCALAPPDATA%\SteamAccountVault\updates</c>.
///
/// <list type="bullet">
/// <item>Created with an explicit, protected ACL: the current user and
/// SYSTEM only, nothing inherited.</item>
/// <item>Refused if it, the data folder above it, or any staged file is a
/// reparse point (a junction or symbolic link could redirect a write or a
/// DELETE, or substitute a file). Every method asks, through
/// <see cref="StagingFolder"/>, including the sweep at startup.</item>
/// <item>Downloads go to <c>name.partial</c>, opened exclusively, hashed as
/// they arrive, and are moved to their final name only after the length and
/// SHA-256 match the signed manifest. A cancelled or failed download deletes
/// its partial file.</item>
/// <item>The installer is hashed AGAIN through the handle that is held while
/// it is launched (<see cref="OpenForHandoff"/>), so a file swapped in after
/// the download check is never the one that runs.</item>
/// </list>
/// </summary>
public sealed class UpdateStaging
{
    public string Directory { get; }

    public UpdateStaging(string dataRoot)
    {
        Directory = System.IO.Path.Combine(System.IO.Path.GetFullPath(dataRoot), "updates");
    }

    /// <summary>Creates the folder if needed and (re)applies its ACL.</summary>
    public void Prepare()
    {
        if (StagingFolder.IsRedirected(Directory)) throw new UpdateRejectedException(RejectionReason.StagingUnsafe);
        var info = new DirectoryInfo(Directory);

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var user = WindowsIdentity.GetCurrent().User
                   ?? throw new UpdateRejectedException(RejectionReason.StagingUnsafe);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, inherit,
            PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.SetOwner(user);

        if (!info.Exists) info.Create(security);
        else info.SetAccessControl(security);
    }

    /// <summary>
    /// Downloads <paramref name="package"/> through <paramref name="source"/>
    /// and returns it only once its length and SHA-256 match the manifest.
    /// </summary>
    public async Task<StagedPackage> DownloadAsync(IReleaseSource source, ReleaseCandidate release,
        ReleasePackage package, IProgress<long>? progress, CancellationToken ct)
    {
        if (!ReleaseManifest.IsSafeFileName(package.FileName))
            throw new UpdateRejectedException(RejectionReason.UnsafeFileName);

        Prepare();
        var final = PathOf(package.FileName);
        var partial = final + ".partial";
        DeleteIfOurs(partial);

        var ok = false;
        try
        {
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write,
                                 FileShare.None, 81920, FileOptions.Asynchronous))
                {
                    await using var hashing = new HashingStream(file, hash);
                    await source.DownloadAssetAsync(release, package, hashing, progress, ct).ConfigureAwait(false);
                    await file.FlushAsync(ct).ConfigureAwait(false);
                    file.Flush(flushToDisk: true);
                    if (file.Length != package.Length) throw new UpdateRejectedException(RejectionReason.LengthMismatch);
                }

                if (Convert.ToHexStringLower(hash.GetHashAndReset()) != package.Sha256)
                    throw new UpdateRejectedException(RejectionReason.HashMismatch);
            }

            DeleteIfOurs(final);
            File.Move(partial, final, overwrite: false);
            ok = true;
            return new StagedPackage(package, final);
        }
        finally
        {
            if (!ok) DeleteIfOurs(partial);
        }
    }

    /// <summary>
    /// Opens a staged package for handoff: verifies it is a plain file in this
    /// folder, opens it denying writes and deletes, and re-checks its length
    /// and SHA-256 through that same handle. Keep the returned lease alive
    /// until the installer process has started; while it is held, the file
    /// cannot be replaced, renamed or written.
    /// </summary>
    public HandoffLease OpenForHandoff(StagedPackage staged)
    {
        var expected = PathOf(staged.Package.FileName);
        if (!string.Equals(System.IO.Path.GetFullPath(staged.Path), expected, StringComparison.OrdinalIgnoreCase))
            throw new UpdateRejectedException(RejectionReason.StagingUnsafe);

        if (!System.IO.Directory.Exists(Directory) || StagingFolder.IsRedirected(Directory))
            throw new UpdateRejectedException(RejectionReason.StagingUnsafe);

        var info = new FileInfo(expected);
        if (!info.Exists) throw new UpdateRejectedException(RejectionReason.PackageMissing);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new UpdateRejectedException(RejectionReason.StagingUnsafe);

        var stream = new FileStream(expected, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length != staged.Package.Length)
                throw new UpdateRejectedException(RejectionReason.LengthMismatch);
            var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (hash != staged.Package.Sha256) throw new UpdateRejectedException(RejectionReason.HashMismatch);
            return new HandoffLease(expected, stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>A previously staged package, if it is still there and still matches.</summary>
    public StagedPackage? FindStaged(ReleasePackage package)
    {
        if (!ReleaseManifest.IsSafeFileName(package.FileName)) return null;
        var path = PathOf(package.FileName);
        try
        {
            using var lease = OpenForHandoff(new StagedPackage(package, path));
            return new StagedPackage(package, path);
        }
        catch (Exception ex) when (ex is UpdateRejectedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Removes leftover partial downloads, and staged packages other than
    /// <paramref name="keep"/>. Only names SAV itself creates are touched.
    /// </summary>
    public void Clean(string? keep = null)
    {
        foreach (var f in Leftovers())
        {
            var name = System.IO.Path.GetFileName(f);
            if (keep is not null && name == keep) continue;
            if (name.EndsWith(".partial", StringComparison.Ordinal) ||
                name.EndsWith("_Setup.exe", StringComparison.Ordinal) ||
                name.EndsWith("_Portable_win-x64.zip", StringComparison.Ordinal))
                DeleteIfOurs(f);
        }
    }

    /// <summary>
    /// The start-of-session sweep. Installers and partial downloads have no
    /// use in a new session, which always downloads afresh; a portable zip is
    /// kept for <paramref name="keepZipsFor"/> because SAV showed it to the
    /// user to extract by hand.
    /// </summary>
    public void CleanAtStartup(DateTime nowUtc, TimeSpan keepZipsFor)
    {
        foreach (var f in Leftovers())
        {
            var name = System.IO.Path.GetFileName(f);
            if (name.EndsWith(".partial", StringComparison.Ordinal) ||
                name.EndsWith("_Setup.exe", StringComparison.Ordinal))
                DeleteIfOurs(f);
            else if (name.EndsWith("_Portable_win-x64.zip", StringComparison.Ordinal) &&
                     nowUtc - File.GetLastWriteTimeUtc(f) > keepZipsFor)
                DeleteIfOurs(f);
        }
    }

    /// <summary>
    /// Files that may be SAV's own leftovers. None when the folder is not
    /// SAV's or cannot be listed: tidying up can wait, and must not take the
    /// verdict on the last update down with it.
    /// </summary>
    private string[] Leftovers()
    {
        if (!System.IO.Directory.Exists(Directory) || StagingFolder.IsRedirected(Directory)) return [];
        try { return System.IO.Directory.GetFiles(Directory, "SAV_v*"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    internal string PathOf(string fileName) => System.IO.Path.Combine(Directory, fileName);

    private void DeleteIfOurs(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            if (!string.Equals(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)), Directory,
                    StringComparison.OrdinalIgnoreCase)) return;
            if (StagingFolder.IsRedirected(Directory)) return;
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class HashingStream(Stream inner, IncrementalHash hash) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            hash.AppendData(buffer, offset, count);
            inner.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            hash.AppendData(buffer.Span);
            await inner.WriteAsync(buffer, ct).ConfigureAwait(false);
        }
    }
}

/// <summary>An open, verified, write-and-delete-denied handle on a staged package.</summary>
public sealed class HandoffLease(string path, FileStream handle) : IDisposable
{
    public string Path { get; } = path;
    public void Dispose() => handle.Dispose();
}
