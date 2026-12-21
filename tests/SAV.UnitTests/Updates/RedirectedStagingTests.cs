using System.Diagnostics;
using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

/// <summary>
/// F5 of the independent pre-release review. Downloading refused a staging
/// folder that is a junction; the sweep at every start did not, so it read,
/// judged and DELETED files in whatever folder the junction pointed at.
///
/// <para>Real junctions (no administrator rights needed) between temporary
/// folders, with harmless files standing in for somebody else's.</para>
/// </summary>
public class RedirectedStagingTests
{
    private static readonly ReleaseVersion Running = ReleaseVersion.Parse("1.0.3");

    private static readonly string[] Names =
    [
        "SAV_v1.0.4_Setup.exe", "SAV_v1.0.4_Setup.exe.partial", "SAV_v1.0.4_Portable_win-x64.zip",
        PendingUpdate.FileName, UpdateState.FileName,
    ];

    private static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe")
        {
            ArgumentList = { "/c", "mklink", "/J", link, target },
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        p.WaitForExit();
        Assert.True(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint), "no junction was made");
    }

    private static void Sentinels(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var n in Names)
        {
            File.WriteAllText(Path.Combine(folder, n), "not SAV's");
            File.SetLastWriteTimeUtc(Path.Combine(folder, n), DateTime.UtcNow.AddDays(-60));
        }
        Assert.True(new PendingUpdate("1.0.2", "1.0.3", "v1.0.3", "SAV_v1.0.3_Setup.exe", new string('c', 64),
            DateTimeOffset.UtcNow).Save(folder));
    }

    private static string[] Listing(string folder) =>
        [.. Directory.GetFiles(folder).Select(f => $"{Path.GetFileName(f)}|{File.ReadAllText(f)}").Order()];

    /// <summary>A data root whose staging folder, or which itself, is a junction to <c>elsewhere</c>.</summary>
    private static (string DataRoot, string Victim) Redirect(TempRoot root, bool wholeDataRoot)
    {
        var elsewhere = Path.Combine(root.Path, "elsewhere");
        var dataRoot = Path.Combine(root.Path, "SteamAccountVault");
        if (wholeDataRoot)
        {
            var victim = Path.Combine(elsewhere, "updates");
            Sentinels(victim);
            Junction(dataRoot, elsewhere);
            return (dataRoot, victim);
        }

        Sentinels(elsewhere);
        Directory.CreateDirectory(dataRoot);
        Junction(Path.Combine(dataRoot, "updates"), elsewhere);
        return (dataRoot, elsewhere);
    }

    /// <summary>Junctions first: a recursive delete must never be able to follow one.</summary>
    private static void Unlink(string dataRoot)
    {
        foreach (var d in new[] { Path.Combine(dataRoot, "updates"), dataRoot })
        {
            var i = new DirectoryInfo(d);
            if (i.Exists && i.Attributes.HasFlag(FileAttributes.ReparsePoint)) i.Delete();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_start_up_sweep_touches_nothing_through_a_junction(bool wholeDataRoot)
    {
        using var root = new TempRoot();
        var (dataRoot, victim) = Redirect(root, wholeDataRoot);
        try
        {
            var before = Listing(victim);
            var r = UpdateStartup.Resolve(dataRoot, Running, "installed:1.0.3");

            Assert.Equal(before, Listing(victim));
            // Nor is a note read from there believed: an update WAS attempted
            // (the installer left a record), and SAV cannot say how it ended.
            Assert.Equal(UpdateOutcome.Unknown, r.Outcome);
        }
        finally { Unlink(dataRoot); }
    }

    [Fact]
    public void With_no_installer_record_a_redirected_folder_reports_no_update()
    {
        using var root = new TempRoot();
        var (dataRoot, victim) = Redirect(root, wholeDataRoot: false);
        try
        {
            var before = Listing(victim);
            Assert.Equal(UpdateOutcome.None, UpdateStartup.Resolve(dataRoot, Running, null).Outcome);
            Assert.Equal(before, Listing(victim));
        }
        finally { Unlink(dataRoot); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_other_updater_path_reads_or_writes_through_a_junction(bool wholeDataRoot)
    {
        using var root = new TempRoot();
        var (dataRoot, victim) = Redirect(root, wholeDataRoot);
        try
        {
            var before = Listing(victim);
            var staging = new UpdateStaging(dataRoot);

            Assert.Equal(RejectionReason.StagingUnsafe, Assert.Throws<UpdateRejectedException>(staging.Prepare).Reason);
            staging.Clean();
            staging.CleanAtStartup(DateTime.UtcNow, TimeSpan.Zero);
            PendingUpdate.Clear(staging.Directory);
            Assert.Null(PendingUpdate.Load(staging.Directory));
            Assert.False(new PendingUpdate("1", "2", "v2", "f", "h", DateTimeOffset.UtcNow).Save(staging.Directory));
            Assert.False(new UpdateState(DateTimeOffset.UtcNow, "9.9.9").Save(staging.Directory));

            Assert.Equal(before, Listing(victim));
        }
        finally { Unlink(dataRoot); }
    }

    [Fact]
    public async Task A_check_against_a_redirected_folder_offers_nothing()
    {
        using var rig = new Rig();
        rig.Publish();
        var elsewhere = Path.Combine(rig.Root.Path, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Junction(rig.Staging.Directory, elsewhere);
        try
        {
            var r = await rig.Service.CheckAsync(ReleaseVersion.Parse("1.0.2"), default);
            Assert.Equal(UpdateCheckState.Invalid, r.State);
            Assert.Null(r.Manifest);
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        }
        finally { Unlink(rig.Root.Path); }
    }
}
