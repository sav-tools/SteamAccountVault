using System.Diagnostics;
using System.IO;
using System.Text;
using SAV.Updates;

namespace SAV.Desktop.Services;

/// <summary>
/// <c>--mock --demo-update=&lt;state&gt;</c> only: a scripted updater so every
/// state of the update card can be rendered for review from synthetic data.
/// It contacts no server, writes no file, and can never start an installer:
/// <see cref="PrepareInstall"/> always throws, which the card reports as
/// "the installer could not be started".
/// </summary>
internal sealed class DemoUpdateEngine : IUpdateEngine
{
    private readonly string _state;
    private readonly ReleaseManifest _manifest;
    private readonly ReleaseCandidate _release;

    private DemoUpdateEngine(string state)
    {
        _state = state;
        _manifest = ReleaseManifest.Parse(Encoding.UTF8.GetBytes(DemoManifest));
        _release = new ReleaseCandidate("v9.9.9", _manifest.Version,
            new Uri("https://github.com/example-owner/example-repo/releases/tag/v9.9.9"));
    }

    /// <summary>The demo state named on the command line, or null when there is none.</summary>
    public static string? StateFrom(IEnumerable<string> args) =>
        args.FirstOrDefault(a => a.StartsWith("--demo-update=", StringComparison.OrdinalIgnoreCase))?
            ["--demo-update=".Length..].ToLowerInvariant();

    public static DemoUpdateEngine For(string state) => new(state);

    public bool HasRepository => _state != "notconfigured";
    public DateTimeOffset? LastCheckUtc { get; private set; } = DateTimeOffset.UtcNow.AddHours(-3);
    public string StagingDirectory => Path.Combine(Path.GetTempPath(), "sav-demo-update-does-not-exist");

    public InstallKind Kind => _state == "portable" ? InstallKind.Portable : InstallKind.Installed;

    public StartupOutcome Startup => _state switch
    {
        "outcome-ok" => new StartupOutcome(UpdateOutcome.Succeeded, "1.0.2", "1.0.3"),
        "outcome-failed" => new StartupOutcome(UpdateOutcome.NotApplied, "1.0.3", "9.9.9"),
        _ => new StartupOutcome(UpdateOutcome.None, null, null),
    };

    /// <summary>How far the card should be driven after the check, for the render.</summary>
    public bool DriveToDownload => _state is "downloading" or "downloaded" or "confirm" or "portable" or "download-failed";
    public bool DriveToConfirm => _state == "confirm";

    public Task<UpdateCheckResult> CheckAsync(ReleaseVersion installed, CancellationToken ct)
    {
        LastCheckUtc = DateTimeOffset.UtcNow;
        var r = _state switch
        {
            "uptodate" or "outcome-ok" => new UpdateCheckResult(UpdateCheckState.UpToDate),
            "linkonly" => new UpdateCheckResult(UpdateCheckState.LinkOnly, _release),
            "offline" => new UpdateCheckResult(UpdateCheckState.Offline),
            "invalid" => new UpdateCheckResult(UpdateCheckState.Invalid, _release, Rejection: RejectionReason.SignatureInvalid),
            "error" => new UpdateCheckResult(UpdateCheckState.Error),
            "checking" => null,
            _ => new UpdateCheckResult(UpdateCheckState.Available, _release, _manifest),
        };
        return r is null
            ? new TaskCompletionSource<UpdateCheckResult>().Task   // stays "checking" for the render
            : Task.FromResult(r);
    }

    public Task<StagedPackage> DownloadAsync(UpdateCheckResult available, InstallKind kind,
        IProgress<long>? progress, CancellationToken ct)
    {
        var package = _manifest.Package(UpdateService.PackageFor(kind))!;
        if (_state == "downloading")
        {
            progress?.Report(package.Length * 42 / 100);
            return new TaskCompletionSource<StagedPackage>().Task;
        }
        if (_state == "download-failed")
            return Task.FromException<StagedPackage>(new UpdateRejectedException(RejectionReason.HashMismatch));
        return Task.FromResult(new StagedPackage(package, Path.Combine(StagingDirectory, package.FileName)));
    }

    public (HandoffLease Lease, ProcessStartInfo Start) PrepareInstall(StagedPackage staged,
        UpdateCheckResult available, ReleaseVersion running) =>
        throw new InvalidOperationException("The demo never starts an installer.");

    private const string DemoManifest = """
        {"format":"sav-release/1","productId":"SteamAccountVault","releaseId":"v9.9.9","version":"9.9.9",
         "channel":"stable","architecture":"win-x64","published":"2026-12-19T12:00:00Z",
         "notes":{"en":"Demo release notes (synthetic).\n- Update checks from Settings\n- Signed release descriptions",
                  "ar":"ملاحظات إصدار تجريبية (اصطناعية).\n- التحقق من التحديثات من الإعدادات\n- أوصاف إصدارات موقّعة"},
         "packages":[
          {"type":"installer","fileName":"SAV_v9.9.9_Setup.exe","length":49957867,
           "sha256":"0000000000000000000000000000000000000000000000000000000000000000"},
          {"type":"portable","fileName":"SAV_v9.9.9_Portable_win-x64.zip","length":71234567,
           "sha256":"1111111111111111111111111111111111111111111111111111111111111111"}]}
        """;
}
