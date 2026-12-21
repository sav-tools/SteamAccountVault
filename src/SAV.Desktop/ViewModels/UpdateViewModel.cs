using System.Diagnostics;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SAV.Localization;
using SAV.Updates;

namespace SAV.Desktop.ViewModels;

/// <summary>Where the update card is. One value, so the card cannot show two states at once.</summary>
public enum UpdatePhase
{
    Idle,
    Checking,
    UpToDate,
    NotConfigured,
    LinkOnly,
    Available,
    Offline,
    Invalid,
    Error,
    Downloading,
    DownloadFailed,
    Cancelled,
    Downloaded,
    ConfirmingInstall,
    Blocked,
    PortableReady,
    HandingOff,
    HandoffFailed,
}

/// <summary>
/// The Settings update card and the sidebar indicator.
///
/// <para>Nothing here downloads or installs on its own. A check (manual, or the
/// daily one the user switched on) only ever ends in a state on screen. A
/// download starts on "Download and install"; the installer starts only after
/// a second, explicit "Close SAV and install", and only if no switch is
/// running at that moment -- checked again at the moment of the press, not
/// when the button was drawn.</para>
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private readonly IUpdateEngine _engine;
    private readonly ReleaseVersion _installed;
    private readonly InstallKind _kind;
    private readonly Func<HandoffBlock> _gate;
    private readonly Func<HandoffLease, ProcessStartInfo, bool> _handoff;
    private readonly Action<Uri> _openPage;
    private readonly Action<string> _revealFile;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<bool> _saveDaily;

    private CancellationTokenSource? _cts;
    private UpdateCheckResult? _result;
    private StagedPackage? _staged;
    private UpdatePhase _retryFrom;
    private bool _loaded;

    public UpdateViewModel(
        IUpdateEngine engine,
        ReleaseVersion installed,
        InstallKind kind,
        Func<HandoffBlock> gate,
        Func<HandoffLease, ProcessStartInfo, bool> handoff,
        StartupOutcome? startup = null,
        bool checkDaily = false,
        Action<bool>? saveDaily = null,
        Action<Uri>? openPage = null,
        Action<string>? revealFile = null,
        Func<DateTimeOffset>? clock = null)
    {
        _engine = engine;
        _installed = installed;
        _kind = kind;
        _gate = gate;
        _handoff = handoff;
        _openPage = openPage ?? (_ => { });
        _revealFile = revealFile ?? (_ => { });
        _now = clock ?? (() => DateTimeOffset.UtcNow);
        _saveDaily = saveDaily ?? (_ => { });
        _lastCheckUtc = engine.LastCheckUtc;
        _checkDaily = checkDaily;
        _outcome = startup ?? new StartupOutcome(UpdateOutcome.None, null, null);
        Phase = engine.HasRepository ? UpdatePhase.Idle : UpdatePhase.NotConfigured;
        _loaded = true;
        Strings.LanguageChanged += (_, _) => RaiseTexts();
    }

    [ObservableProperty] private UpdatePhase _phase;
    [ObservableProperty] private DateTimeOffset? _lastCheckUtc;
    [ObservableProperty] private long _downloadedBytes;
    [ObservableProperty] private bool _indicatorDismissed;
    [ObservableProperty] private bool _checkDaily;
    [ObservableProperty] private StartupOutcome _outcome;

    public InstallKind Kind => _kind;
    public bool IsPortable => _kind == InstallKind.Portable;

    partial void OnPhaseChanged(UpdatePhase value) => RaiseTexts();
    partial void OnLastCheckUtcChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(LastCheckText));
    partial void OnDownloadedBytesChanged(long value)
    {
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(ProgressText));
    }
    partial void OnIndicatorDismissedChanged(bool value) => OnPropertyChanged(nameof(ShowIndicator));
    partial void OnCheckDailyChanged(bool value)
    {
        if (_loaded) _saveDaily(value);
    }

    // ------------------------------------------------------------------ texts

    public string InstalledText => Strings.Format("Update.Installed", _installed.ToString());

    public string LastCheckText => Strings.Format("Update.LastCheck",
        LastCheckUtc is { } t ? t.ToLocalTime().ToString("g", Strings.Culture) : Strings.Get("Common.Never"));

    private string? AvailableVersion =>
        _result?.Manifest?.Version.ToString() ?? _result?.Release?.Version.ToString();

    public string StatusText => Phase switch
    {
        UpdatePhase.Idle => Strings.Get("Update.State.Never"),
        UpdatePhase.Checking => Strings.Get("Update.State.Checking"),
        UpdatePhase.UpToDate => Strings.Get("Update.State.UpToDate"),
        UpdatePhase.NotConfigured => Strings.Get("Update.State.NotConfigured"),
        UpdatePhase.LinkOnly => Strings.Format("Update.State.LinkOnly", AvailableVersion ?? ""),
        UpdatePhase.Available => Strings.Format("Update.State.Available", AvailableVersion ?? ""),
        UpdatePhase.Offline => Strings.Get("Update.State.Offline"),
        UpdatePhase.Invalid => Strings.Get("Update.State.Invalid"),
        UpdatePhase.Error => Strings.Get("Update.State.Error"),
        UpdatePhase.Downloading => Strings.Format("Update.State.Downloading", AvailableVersion ?? ""),
        UpdatePhase.DownloadFailed => Strings.Get("Update.State.DownloadFailed"),
        UpdatePhase.Cancelled => Strings.Get("Update.State.Cancelled"),
        UpdatePhase.Downloaded => Strings.Format("Update.State.Downloaded", AvailableVersion ?? ""),
        UpdatePhase.ConfirmingInstall => Strings.Format("Update.State.Confirm", AvailableVersion ?? ""),
        UpdatePhase.Blocked => Strings.Get(_lastBlock == HandoffBlock.StorageBusy
            ? "Update.State.BlockedStorage" : "Update.State.BlockedSwitch"),
        UpdatePhase.PortableReady => Strings.Format("Update.State.Portable", AvailableVersion ?? ""),
        UpdatePhase.HandingOff => Strings.Get("Update.State.HandingOff"),
        UpdatePhase.HandoffFailed => Strings.Get("Update.State.HandoffFailed"),
        _ => "",
    };

    /// <summary>The previous run's update, said once, then gone.</summary>
    public string? OutcomeText => Outcome.Outcome switch
    {
        UpdateOutcome.Succeeded => Strings.Format("Update.Outcome.Succeeded", _installed.ToString()),
        UpdateOutcome.NotApplied => Strings.Format("Update.Outcome.NotApplied", Outcome.TargetVersion ?? "", _installed.ToString()),
        UpdateOutcome.Unknown => Strings.Format("Update.Outcome.Unknown", _installed.ToString()),
        _ => null,
    };

    public bool OutcomeIsGood => Outcome.Outcome == UpdateOutcome.Succeeded;

    /// <summary>A technical code for a refused release, so a report can name it.</summary>
    public string? RejectionText =>
        Phase is UpdatePhase.Invalid or UpdatePhase.DownloadFailed && _rejection is { } r
            ? Strings.Format("Update.Code", r.ToString())
            : null;

    /// <summary>Said while the result it belongs to is on screen, whatever that result is.</summary>
    public string? HistoryText => _result?.HistoryLost == true ? Strings.Get("Update.HistoryLost") : null;

    private RejectionReason? _rejection;
    private HandoffBlock _lastBlock;

    private ReleasePackage? Package => _result?.Manifest?.Package(UpdateService.PackageFor(_kind));

    public string? SizeText => Package is { } p && Phase is UpdatePhase.Available or UpdatePhase.Downloading
        or UpdatePhase.Downloaded or UpdatePhase.ConfirmingInstall or UpdatePhase.DownloadFailed or UpdatePhase.Cancelled
        ? Strings.Format("Update.Size", Megabytes(p.Length))
        : null;

    /// <summary>Signed text from the manifest, in the interface language. Shown as plain text only.</summary>
    public string? NotesText => _result?.Manifest is { } m && ShowsRelease
        ? (Strings.IsRightToLeft && m.NotesArabic.Length > 0 ? m.NotesArabic : m.NotesEnglish)
        : null;

    private bool ShowsRelease => Phase is UpdatePhase.Available or UpdatePhase.Downloading or UpdatePhase.Downloaded
        or UpdatePhase.ConfirmingInstall or UpdatePhase.Blocked or UpdatePhase.PortableReady
        or UpdatePhase.DownloadFailed or UpdatePhase.Cancelled;

    public double ProgressPercent => Package is { Length: > 0 } p ? Math.Min(100.0, DownloadedBytes * 100.0 / p.Length) : 0;

    public string ProgressText => Package is { } p
        ? Strings.Format("Update.State.Progress", Megabytes(DownloadedBytes), Megabytes(p.Length))
        : "";

    private static string Megabytes(long bytes) => Strings.Format("Update.Megabytes", bytes / (1024.0 * 1024.0));

    // ------------------------------------------------------------ visibility

    public bool IsBusy => Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.HandingOff;
    public bool ShowProgress => Phase == UpdatePhase.Downloading;
    public bool ShowConfirm => Phase == UpdatePhase.ConfirmingInstall;
    public bool CanCheckNow => _engine.HasRepository && !IsBusy && Phase is not (UpdatePhase.ConfirmingInstall);
    public bool CanDownload => Phase is UpdatePhase.Available;
    public bool CanInstall => Phase is UpdatePhase.Downloaded or UpdatePhase.Blocked && !IsPortable;
    public bool CanCancel => Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.ConfirmingInstall;
    public bool CanLater => Phase is UpdatePhase.Available or UpdatePhase.Downloaded or UpdatePhase.LinkOnly
        or UpdatePhase.PortableReady or UpdatePhase.Blocked;
    public bool CanRetry => Phase is UpdatePhase.Offline or UpdatePhase.Error or UpdatePhase.Invalid
        or UpdatePhase.DownloadFailed or UpdatePhase.Cancelled or UpdatePhase.HandoffFailed;
    public bool CanOpenPage => _result?.Release?.Page is not null && Phase is UpdatePhase.LinkOnly
        or UpdatePhase.Available or UpdatePhase.Invalid or UpdatePhase.PortableReady or UpdatePhase.DownloadFailed;
    public bool CanShowFile => Phase == UpdatePhase.PortableReady && _staged is not null;
    public string DownloadLabel => Strings.Get(IsPortable ? "Update.DownloadPortable" : "Update.Download");

    /// <summary>The sidebar marker: a newer release exists and the user has not said "later".</summary>
    public bool ShowIndicator => !IndicatorDismissed && Phase is UpdatePhase.Available or UpdatePhase.LinkOnly
        or UpdatePhase.Downloaded or UpdatePhase.ConfirmingInstall or UpdatePhase.PortableReady or UpdatePhase.Blocked;

    private void RaiseTexts()
    {
        foreach (var name in new[]
                 {
                     nameof(StatusText), nameof(InstalledText), nameof(LastCheckText), nameof(OutcomeText),
                     nameof(RejectionText), nameof(HistoryText), nameof(SizeText), nameof(NotesText), nameof(ProgressPercent),
                     nameof(ProgressText), nameof(IsBusy), nameof(ShowProgress), nameof(ShowConfirm),
                     nameof(CanCheckNow), nameof(CanDownload), nameof(CanInstall), nameof(CanCancel),
                     nameof(CanLater), nameof(CanRetry), nameof(CanOpenPage), nameof(CanShowFile),
                     nameof(DownloadLabel), nameof(ShowIndicator),
                 })
            OnPropertyChanged(name);
    }

    // --------------------------------------------------------------- actions

    [RelayCommand]
    public async Task CheckAsync()
    {
        if (!_engine.HasRepository) { Phase = UpdatePhase.NotConfigured; return; }
        if (IsBusy || Phase == UpdatePhase.ConfirmingInstall) return;

        _retryFrom = UpdatePhase.Checking;
        _rejection = null;
        _staged = null;
        IndicatorDismissed = false;
        _cts = new CancellationTokenSource();
        Phase = UpdatePhase.Checking;
        try
        {
            var r = await _engine.CheckAsync(_installed, _cts.Token).ConfigureAwait(true);
            _result = r;
            _rejection = r.Rejection;
            LastCheckUtc = _engine.LastCheckUtc ?? _now();
            Phase = r.State switch
            {
                UpdateCheckState.NotConfigured => UpdatePhase.NotConfigured,
                UpdateCheckState.UpToDate => UpdatePhase.UpToDate,
                UpdateCheckState.LinkOnly => UpdatePhase.LinkOnly,
                UpdateCheckState.Available => UpdatePhase.Available,
                UpdateCheckState.Offline => UpdatePhase.Offline,
                UpdateCheckState.Invalid => UpdatePhase.Invalid,
                _ => UpdatePhase.Error,
            };
        }
        catch (OperationCanceledException)
        {
            Phase = UpdatePhase.Cancelled;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Phase = UpdatePhase.Error;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    public async Task DownloadAsync()
    {
        if (Phase != UpdatePhase.Available || _result is null) return;

        _retryFrom = UpdatePhase.Downloading;
        _rejection = null;
        DownloadedBytes = 0;
        _cts = new CancellationTokenSource();
        Phase = UpdatePhase.Downloading;
        try
        {
            // The download reports from a pool thread; bring each report back
            // to the thread this card lives on.
            var ui = SynchronizationContext.Current;
            var progress = new InlineProgress(b =>
            {
                if (ui is null) DownloadedBytes = b;
                else ui.Post(_ => { if (Phase == UpdatePhase.Downloading) DownloadedBytes = b; }, null);
            });
            _staged = await _engine.DownloadAsync(_result, _kind, progress, _cts.Token).ConfigureAwait(true);
            DownloadedBytes = _staged.Package.Length;
            Phase = IsPortable ? UpdatePhase.PortableReady : UpdatePhase.Downloaded;
        }
        catch (OperationCanceledException)
        {
            _staged = null;
            Phase = UpdatePhase.Cancelled;
        }
        catch (UpdateRejectedException ex)
        {
            _staged = null;
            _rejection = ex.Reason;
            Phase = UpdatePhase.DownloadFailed;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _staged = null;
            Phase = IsOfflineFailure(ex) ? UpdatePhase.Offline : UpdatePhase.DownloadFailed;
            if (Phase == UpdatePhase.Offline) _retryFrom = UpdatePhase.Downloading;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    private static bool IsOfflineFailure(Exception ex) =>
        ex is HttpRequestException { StatusCode: null } or TimeoutException;

    /// <summary>First press of Install: shows what will happen, starts nothing.</summary>
    [RelayCommand]
    public void Install()
    {
        if (IsPortable || _staged is null || Phase is not (UpdatePhase.Downloaded or UpdatePhase.Blocked)) return;
        Phase = UpdatePhase.ConfirmingInstall;
    }

    /// <summary>
    /// The final confirmation. Re-checks the gate at THIS moment, re-verifies
    /// the staged file through a held handle, writes the note the next start
    /// judges the result by, and only then hands over.
    /// </summary>
    [RelayCommand]
    public void ConfirmInstall()
    {
        if (Phase != UpdatePhase.ConfirmingInstall || _staged is null || _result is null) return;

        var block = _gate();
        if (block != HandoffBlock.None)
        {
            _lastBlock = block;
            Phase = block == HandoffBlock.Portable ? UpdatePhase.PortableReady : UpdatePhase.Blocked;
            return;
        }

        HandoffLease? lease = null;
        try
        {
            (lease, var start) = _engine.PrepareInstall(_staged, _result, _installed);
            Phase = UpdatePhase.HandingOff;
            if (_handoff(lease, start)) return;   // the lease now belongs to the closing app
        }
        catch (UpdateRejectedException ex)
        {
            _rejection = ex.Reason;
            lease?.Dispose();
            PendingUpdate.Clear(_engine.StagingDirectory);
            _staged = null;
            _retryFrom = UpdatePhase.Downloading;
            Phase = UpdatePhase.DownloadFailed;
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall through to the failure below.
        }

        lease?.Dispose();
        PendingUpdate.Clear(_engine.StagingDirectory);
        _retryFrom = UpdatePhase.ConfirmingInstall;
        Phase = UpdatePhase.HandoffFailed;
    }

    [RelayCommand]
    public void Cancel()
    {
        if (Phase == UpdatePhase.ConfirmingInstall) { Phase = UpdatePhase.Downloaded; return; }
        _cts?.Cancel();
    }

    /// <summary>Hides the sidebar marker for this release. Keeps whatever was downloaded.</summary>
    [RelayCommand]
    public void Later() => IndicatorDismissed = true;

    [RelayCommand]
    public async Task RetryAsync()
    {
        if (!CanRetry) return;
        switch (_retryFrom)
        {
            case UpdatePhase.Downloading when _result?.State == UpdateCheckState.Available:
                Phase = UpdatePhase.Available;
                await DownloadAsync().ConfigureAwait(true);
                break;
            case UpdatePhase.ConfirmingInstall when _staged is not null:
                Phase = UpdatePhase.ConfirmingInstall;
                break;
            default:
                Phase = UpdatePhase.Idle;
                await CheckAsync().ConfigureAwait(true);
                break;
        }
    }

    /// <summary>
    /// Opens the release page -- a URL SAV built itself from the approved
    /// repository, never one taken from a server response.
    /// </summary>
    [RelayCommand]
    public void OpenReleasePage()
    {
        if (_result?.Release?.Page is not { } page) return;
        if (page.Scheme != Uri.UriSchemeHttps || page.Host != "github.com") return;
        _openPage(page);
    }

    [RelayCommand]
    public void ShowFile()
    {
        if (_staged is not null && File.Exists(_staged.Path)) _revealFile(_staged.Path);
    }

    [RelayCommand]
    public void DismissOutcome() => Outcome = new StartupOutcome(UpdateOutcome.None, null, null);

    partial void OnOutcomeChanged(StartupOutcome value)
    {
        OnPropertyChanged(nameof(OutcomeText));
        OnPropertyChanged(nameof(OutcomeIsGood));
    }

    /// <summary>
    /// The daily check, when the user turned it on. Runs only from a resting
    /// state, so it can never interrupt a download or a confirmation, and its
    /// result is only ever shown -- never acted on.
    /// </summary>
    public async Task MaybeCheckDailyAsync()
    {
        if (!CheckDaily || !_engine.HasRepository) return;
        if (Phase is not (UpdatePhase.Idle or UpdatePhase.UpToDate or UpdatePhase.Offline or UpdatePhase.Error
            or UpdatePhase.Invalid or UpdatePhase.LinkOnly or UpdatePhase.Cancelled)) return;
        if (!UpdateSchedule.IsDue(true, LastCheckUtc, _now())) return;
        await CheckAsync().ConfigureAwait(true);
    }

    /// <summary>Hands each report to the callback as it comes, with no batching.</summary>
    private sealed class InlineProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
