using System.Diagnostics;
using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

public class UpdateStagingTests
{
    private static readonly ReleaseVersion Installed = ReleaseVersion.Parse("1.0.2");

    private static async Task<(Rig Rig, UpdateCheckResult Available, ManifestSpec Spec)> Ready(ManifestSpec? spec = null)
    {
        var rig = new Rig();
        var s = rig.Publish(spec);
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.Available, r.State);
        return (rig, r, s);
    }

    [Fact]
    public async Task A_verified_download_lands_under_its_final_name_and_leaves_no_partial()
    {
        var (rig, available, spec) = await Ready();
        using (rig)
        {
            long last = 0;
            var staged = await rig.Service.DownloadAsync(available, InstallKind.Installed, new Progress<long>(b => last = b), default);
            Assert.Equal(Path.Combine(rig.Staging.Directory, "SAV_v1.0.3_Setup.exe"), staged.Path);
            Assert.Equal(spec.Installer, await File.ReadAllBytesAsync(staged.Path));
            Assert.Empty(Directory.GetFiles(rig.Staging.Directory, "*.partial"));
        }
    }

    [Fact]
    public async Task A_package_whose_bytes_do_not_match_the_signed_hash_is_never_staged()
    {
        // The manifest is valid and signed; the file served is not the one it describes.
        var (rig, available, spec) = await Ready();
        using (rig)
        {
            var tampered = (byte[])spec.Installer.Clone();
            tampered[^1] ^= 0xFF;
            rig.GitHub.Routes[FakeGitHub.Asset("v1.0.3", "SAV_v1.0.3_Setup.exe")] = _ => FakeGitHub.Bytes(tampered);
            var ex = await Assert.ThrowsAsync<UpdateRejectedException>(() => rig.Service.DownloadAsync(available, InstallKind.Installed, null, default));
            Assert.Equal(RejectionReason.HashMismatch, ex.Reason);
            Assert.Empty(Directory.GetFiles(rig.Staging.Directory, "SAV_v*"));
        }
    }

    [Fact]
    public async Task A_cancelled_download_removes_its_partial_file()
    {
        var (rig, available, spec) = await Ready();
        using (rig)
        using (var cts = new CancellationTokenSource())
        {
            rig.GitHub.Routes[FakeGitHub.Asset("v1.0.3", "SAV_v1.0.3_Setup.exe")] = _ =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CancelAfterFirstRead(spec.Installer, cts)) };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Service.DownloadAsync(available, InstallKind.Installed, null, cts.Token));
            Assert.Empty(Directory.GetFiles(rig.Staging.Directory, "SAV_v*"));
        }
    }

    [Fact]
    public async Task An_interrupted_download_removes_its_partial_file()
    {
        var (rig, available, spec) = await Ready();
        using (rig)
        {
            rig.GitHub.Routes[FakeGitHub.Asset("v1.0.3", "SAV_v1.0.3_Setup.exe")] = _ =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(spec.Installer[..1000])) };
            var ex = await Assert.ThrowsAsync<UpdateRejectedException>(() => rig.Service.DownloadAsync(available, InstallKind.Installed, null, default));
            Assert.Equal(RejectionReason.LengthMismatch, ex.Reason);
            Assert.Empty(Directory.GetFiles(rig.Staging.Directory, "SAV_v*"));
        }
    }

    [Fact]
    public async Task A_staged_installer_replaced_after_download_is_refused_at_handoff()
    {
        var (rig, available, _) = await Ready();
        using (rig)
        {
            var staged = await rig.Service.DownloadAsync(available, InstallKind.Installed, null, default);
            await File.WriteAllBytesAsync(staged.Path, ManifestSpec.Payload(99));   // same length, other bytes
            var ex = Assert.Throws<UpdateRejectedException>(() => rig.Service.PrepareInstall(staged, available, Installed));
            Assert.Equal(RejectionReason.HashMismatch, ex.Reason);
            Assert.Null(PendingUpdate.Load(rig.Staging.Directory));   // no note: no handoff
        }
    }

    [Fact]
    public async Task While_the_handoff_lease_is_held_the_installer_cannot_be_written_renamed_or_deleted()
    {
        var (rig, available, _) = await Ready();
        using (rig)
        {
            var staged = await rig.Service.DownloadAsync(available, InstallKind.Installed, null, default);
            var (lease, _) = rig.Service.PrepareInstall(staged, available, Installed);
            using (lease)
            {
                Assert.ThrowsAny<IOException>(() => File.WriteAllBytes(staged.Path, [1, 2, 3]));
                Assert.ThrowsAny<IOException>(() => File.Move(staged.Path, staged.Path + ".moved"));
                Assert.ThrowsAny<IOException>(() => File.Delete(staged.Path));
                // ...but it can still be read, which is what the installer does.
                using var reader = new FileStream(staged.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                Assert.Equal(staged.Package.Length, reader.Length);
            }
        }
    }

    [Fact]
    public async Task An_executable_held_by_the_lease_can_still_be_started()
    {
        // The handoff starts the installer WHILE holding the lease. Prove that a
        // process can be created from a file held that way.
        using var root = new TempRoot();
        var staging = new UpdateStaging(root.Path);
        staging.Prepare();
        var exe = Path.Combine(staging.Directory, "SAV_v1.0.3_Setup.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), exe);
        var bytes = await File.ReadAllBytesAsync(exe);
        var pkg = new ReleasePackage(PackageType.Installer, "SAV_v1.0.3_Setup.exe", bytes.Length, ManifestSpec.Sha(bytes));
        using var lease = staging.OpenForHandoff(new StagedPackage(pkg, exe));
        var start = new ProcessStartInfo(lease.Path, "/?") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        using var p = Process.Start(start)!;
        await p.WaitForExitAsync();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public async Task The_installer_is_started_silently_in_update_mode_and_never_with_a_folder()
    {
        var (rig, available, _) = await Ready();
        using (rig)
        {
            var staged = await rig.Service.DownloadAsync(available, InstallKind.Installed, null, default);
            var (lease, start) = rig.Service.PrepareInstall(staged, available, Installed);
            using (lease)
            {
                Assert.Equal(staged.Path, start.FileName);
                Assert.Equal(["/S", "/UPDATE"], start.ArgumentList);
                Assert.DoesNotContain(start.ArgumentList, a => a.StartsWith("/D", StringComparison.OrdinalIgnoreCase));
                Assert.False(start.UseShellExecute);
            }
            var note = PendingUpdate.Load(rig.Staging.Directory)!;
            Assert.Equal("1.0.2", note.FromVersion);
            Assert.Equal("1.0.3", note.TargetVersion);
            Assert.Equal(staged.Package.Sha256, note.InstallerSha256);
        }
    }

    [Fact]
    public async Task A_portable_copy_gets_the_portable_package_and_can_never_hand_it_to_the_installer_path()
    {
        var (rig, available, spec) = await Ready();
        using (rig)
        {
            var staged = await rig.Service.DownloadAsync(available, InstallKind.Portable, null, default);
            Assert.EndsWith("_Portable_win-x64.zip", staged.Path, StringComparison.Ordinal);
            Assert.Equal(spec.Portable, await File.ReadAllBytesAsync(staged.Path));
            Assert.Equal(RejectionReason.UnexpectedPackage,
                Assert.Throws<UpdateRejectedException>(() => rig.Service.PrepareInstall(staged, available, Installed)).Reason);
        }
    }

    [Fact]
    public void The_staging_folder_is_restricted_to_the_user_and_system_with_nothing_inherited()
    {
        using var root = new TempRoot();
        var staging = new UpdateStaging(root.Path);
        staging.Prepare();
        var acl = new DirectoryInfo(staging.Directory).GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        var sids = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(r => ((SecurityIdentifier)r.IdentityReference).Value).Distinct().OrderBy(s => s).ToList();
        var expected = new[] { WindowsIdentity.GetCurrent().User!.Value, "S-1-5-18" }.OrderBy(s => s).ToList();
        Assert.Equal(expected, sids);
    }

    [Fact]
    public void A_staging_folder_that_is_a_junction_is_refused()
    {
        using var root = new TempRoot();
        var target = Path.Combine(root.Path, "elsewhere");
        Directory.CreateDirectory(target);
        var link = Path.Combine(root.Path, "updates");
        var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        mk.WaitForExit();
        Assert.True(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint), "fixture: junction not created");
        Assert.Equal(RejectionReason.StagingUnsafe,
            Assert.Throws<UpdateRejectedException>(() => new UpdateStaging(root.Path).Prepare()).Reason);
        Directory.Delete(link);
    }

    [Fact]
    public async Task Updating_never_touches_anything_outside_its_own_folder()
    {
        // Stand-ins for the database, its log, backups and settings, byte-compared afterwards.
        var (rig, available, _) = await Ready();
        using (rig)
        {
            var mine = new Dictionary<string, byte[]>
            {
                ["accounts.db"] = ManifestSpec.Payload(11), ["accounts.db-wal"] = ManifestSpec.Payload(12),
                ["accounts.db.bak.1"] = ManifestSpec.Payload(13), ["accounts.settings.json"] = "{\"Language\":\"ar\"}"u8.ToArray(),
                ["errors.log"] = "x"u8.ToArray(),
            };
            foreach (var (n, b) in mine) await File.WriteAllBytesAsync(Path.Combine(rig.Root.Path, n), b);

            var staged = await rig.Service.DownloadAsync(available, InstallKind.Installed, null, default);
            using (rig.Service.PrepareInstall(staged, available, Installed).Lease) { }
            rig.Staging.Clean();
            PendingUpdate.Clear(rig.Staging.Directory);

            foreach (var (n, b) in mine) Assert.Equal(b, await File.ReadAllBytesAsync(Path.Combine(rig.Root.Path, n)));
            Assert.Equal(mine.Keys.Order(), Directory.GetFiles(rig.Root.Path).Select(Path.GetFileName).Order()!);
        }
    }

    private sealed class CancelAfterFirstRead(byte[] data, CancellationTokenSource cts) : Stream
    {
        private int _reads;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_reads++ > 0) { cts.Cancel(); ct.ThrowIfCancellationRequested(); }
            var n = Math.Min(1000, buffer.Length);
            data.AsSpan(0, n).CopyTo(buffer.Span);
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
