using System.Security.AccessControl;
using System.Security.Principal;
using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

/// <summary>
/// H2 of the independent follow-up review: <c>Exists</c> answers false both
/// for "not there" and for "could not ask". The first is an ordinary first
/// run; the second must never be taken for one.
///
/// <para>Real NTFS permissions on temporary files. A file's attributes can be
/// read by whoever may list its folder, so both have to be denied.</para>
/// </summary>
public class HiddenMetadataTests
{
    private static readonly ReleaseVersion Running = ReleaseVersion.Parse("1.0.3");

    /// <summary>Denies this user the metadata of one file or folder, until disposed.</summary>
    private sealed class Hidden : IDisposable
    {
        private readonly FileSystemInfo _item;
        private readonly DirectoryInfo _parent;
        private readonly FileSystemAccessRule _onItem, _onParent;

        public Hidden(FileSystemInfo item)
        {
            _item = item;
            _parent = new DirectoryInfo(Path.GetDirectoryName(item.FullName)!);
            var me = WindowsIdentity.GetCurrent().User!;
            _onItem = new(me, FileSystemRights.ReadAttributes | FileSystemRights.ReadData, AccessControlType.Deny);
            _onParent = new(me, FileSystemRights.ListDirectory, AccessControlType.Deny);
            Change(_item, s => s.AddAccessRule(_onItem));
            Change(_parent, s => s.AddAccessRule(_onParent));

            // The control: there, and .NET says it is not.
            Assert.False(item is DirectoryInfo ? Directory.Exists(item.FullName) : File.Exists(item.FullName),
                "The permissions had no effect, so this proves nothing. A packaged app's shell sees a private copy "
                + "of AppData that ignores them: set TMP and TEMP to a folder outside AppData.");
            Assert.Throws<UnauthorizedAccessException>(() => File.GetAttributes(item.FullName));
        }

        private static void Change(FileSystemInfo item, Action<FileSystemSecurity> change)
        {
            if (item is DirectoryInfo d) { var s = d.GetAccessControl(); change(s); d.SetAccessControl(s); }
            else { var f = (FileInfo)item; var s = f.GetAccessControl(); change(s); f.SetAccessControl(s); }
        }

        public void Dispose()
        {
            Change(_parent, s => s.RemoveAccessRule(_onParent));
            _item.Refresh();
            if (_item.Exists) Change(_item, s => s.RemoveAccessRule(_onItem));   // SAV may have deleted it
        }
    }

    [Fact]
    public void A_history_file_that_cannot_be_asked_about_is_not_a_first_run()
    {
        using var root = new TempRoot();
        Assert.True(new UpdateState(DateTimeOffset.UtcNow, "1.0.5").Save(root.Path));
        using (new Hidden(new FileInfo(Path.Combine(root.Path, UpdateState.FileName))))
        {
            UpdateState.Load(root.Path, out var read);
            Assert.Equal(UpdateStateRead.Unavailable, read);
        }
        Assert.Equal("1.0.5", UpdateState.Load(root.Path, out _).HighestSeenVersion);
    }

    [Fact]
    public void A_folder_that_cannot_be_asked_about_is_not_called_ours()
    {
        using var root = new TempRoot();
        var updates = Directory.CreateDirectory(Path.Combine(root.Path, "SteamAccountVault", "updates"));
        Assert.False(StagingFolder.IsRedirected(updates.FullName));
        using (new Hidden(updates))
            Assert.True(StagingFolder.IsRedirected(updates.FullName));
    }

    [Fact]
    public void An_update_note_that_cannot_be_asked_about_is_not_reported_as_no_update()
    {
        using var root = new TempRoot();
        var updates = Directory.CreateDirectory(Path.Combine(root.Path, "updates"));
        Assert.True(new PendingUpdate("1.0.2", "1.0.3", "v1.0.3", "SAV_v1.0.3_Setup.exe", new string('c', 64),
            DateTimeOffset.UtcNow).Save(updates.FullName));
        using (new Hidden(new FileInfo(Path.Combine(updates.FullName, PendingUpdate.FileName))))
            Assert.Equal(UpdateOutcome.Unknown, UpdateStartup.Resolve(root.Path, Running, null).Outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_genuine_first_run_is_still_a_first_run(bool folderExists)
    {
        using var root = new TempRoot();
        var updates = Path.Combine(root.Path, "SteamAccountVault", "updates");
        if (folderExists) Directory.CreateDirectory(updates);

        Assert.False(StagingFolder.IsRedirected(updates));
        UpdateState.Load(updates, out var read);
        Assert.Equal(UpdateStateRead.FirstRun, read);
        Assert.Equal(UpdateOutcome.None,
            UpdateStartup.Resolve(Path.GetDirectoryName(updates)!, Running, null).Outcome);
    }
}
