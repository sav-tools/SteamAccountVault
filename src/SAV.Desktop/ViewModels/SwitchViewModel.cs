using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SAV.Core;
using SAV.Localization;

namespace SAV.Desktop.ViewModels;

public sealed partial class SwitchStepViewModel(string titleKey, string subtitleKey) : ObservableObject
{
    [ObservableProperty] private StepState _state = StepState.Pending;
    [ObservableProperty] private string _elapsed = "";

    public string Title => Strings.Get(titleKey);
    public string Subtitle => Strings.Get(subtitleKey);

    public string StateText => State switch
    {
        StepState.Running => Strings.Get("Switch.State.Running"),
        StepState.Done => Strings.Get("Switch.State.Done"),
        StepState.Failed => Strings.Get("Switch.State.Failed"),
        _ => Strings.Get("Switch.State.Pending"),
    };

    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(StateText));
    }

    partial void OnStateChanged(StepState value) => OnPropertyChanged(nameof(StateText));
}

/// <summary>
/// <c>Unverified</c> exists because the other four could not say "it happened,
/// and SAV cannot vouch for it". <c>SwitchedNotSignedIn</c> was mapped to
/// <c>Done</c>, which the converters draw as a green checkmark -- the same
/// green as a verified switch -- directly beside a message saying the switch
/// is UNVERIFIED. Failed would be just as wrong: nothing failed.
/// </summary>
public enum StepState { Pending, Running, Done, Failed, Unverified }

/// <summary>
/// Drives the switching screen. Runs the real <see cref="SwitchCoordinator"/> on
/// a background thread and marshals progress to the UI.
///
/// <para>Two rules this screen must not break, both from live findings:</para>
/// <list type="bullet">
///   <item>it never shows "done" until the engine says <c>Completed</c>, and an
///   unverified result is presented as unverified;</item>
///   <item>cancelling says what it actually did. Before Steam is started it
///   undoes the switch; afterwards it can only end the check, and the result
///   is shown as unverified.</item>
/// </list>
/// </summary>
public sealed partial class SwitchViewModel : ObservableObject
{
    private readonly ISteamAdapter _adapter;
    private readonly SwitchCoordinator _coordinator;
    private readonly Dispatcher _dispatcher;
    private CancellationTokenSource? _cts;
    private readonly DispatcherTimer _timer;
    private DateTime _started;

    public SwitchViewModel(ISteamAdapter adapter, SwitchCoordinator coordinator, Dispatcher dispatcher)
    {
        _adapter = adapter;
        _coordinator = coordinator;
        _dispatcher = dispatcher;

        Steps =
        [
            new SwitchStepViewModel("Switch.Step.Checking", "Switch.Step.CheckingSub"),
            new SwitchStepViewModel("Switch.Step.Closing", "Switch.Step.ClosingSub"),
            new SwitchStepViewModel("Switch.Step.Starting", "Switch.Step.StartingSub"),
            new SwitchStepViewModel("Switch.Step.Verifying", "Switch.Step.VerifyingSub"),
        ];

        _timer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        _timer.Tick += (_, _) => ElapsedText = $"{(DateTime.UtcNow - _started).TotalSeconds:F0}s";
    }

    public ObservableCollection<SwitchStepViewModel> Steps { get; }
    public ObservableCollection<SwitchHistoryEntry> History { get; } = [];

    [ObservableProperty] private AccountItemViewModel? _current;
    [ObservableProperty] private AccountItemViewModel? _target;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _elapsedText = "";
    [ObservableProperty] private string? _resultMessage;
    [ObservableProperty] private bool _resultIsVerified;
    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private bool _canCancel;

    public event EventHandler? Finished;

    /// <summary>
    /// Set once SAV has handed over to the update installer and is closing.
    /// Checked HERE, where the tray menu, the cards and the switch page all
    /// arrive, so no route can start a switch that the closing app would
    /// abandon half-way.
    /// </summary>
    public bool Suspended { get; set; }

    public async Task RunAsync(AccountItemViewModel target, AccountItemViewModel? current)
    {
        if (IsRunning || Suspended) return;

        Target = target;
        Current = current;
        HasResult = false;
        ResultMessage = null;
        Progress = 0;
        foreach (var s in Steps) { s.State = StepState.Pending; s.Elapsed = ""; }

        IsRunning = true;
        CanCancel = true;
        _started = DateTime.UtcNow;
        _timer.Start();
        _cts = new CancellationTokenSource();

        try
        {
            Steps[0].State = StepState.Running;
            Progress = 8;

            var report = await Task.Run(() => _coordinator.SwitchAsync(new SwitchRequest
            {
                TargetAccountName = target.AccountName,
                Execute = true,
            }, _cts.Token), _cts.Token).ConfigureAwait(true);

            ApplyReport(report);
        }
        catch (OperationCanceledException)
        {
            // Only a cancel before the engine began reaches here; the engine
            // reports every later one itself.
            MarkRunningStepFailed();
            ResultMessage = Strings.Get("Outcome.CancelledUnchanged");
            ResultIsVerified = false;
            HasResult = true;
        }
        finally
        {
            _timer.Stop();
            IsRunning = false;
            CanCancel = false;
            _cts?.Dispose();
            _cts = null;
            Finished?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The most recent attempt, dry runs included, for the diagnostic report.
    ///
    /// <para>Nothing used to hold this, so the diagnostic's <c>[last switch]</c>
    /// section said "none in this session" however many switches had been run --
    /// the one section a user would look at first when a switch had just gone
    /// wrong. It also left the report's redaction seed short of the account IDs
    /// that attempt had touched.</para>
    /// </summary>
    public SwitchReport? LastReport { get; private set; }

    /// <summary>
    /// internal so <c>SAV.DesktopTests</c> can drive the rendering of an
    /// outcome directly. Three arms here key on the outcome and fall to a
    /// default that draws a verified offline switch as a failure, so they need
    /// a test that can see what the user actually reads.
    /// </summary>
    internal void ApplyReport(SwitchReport report)
    {
        LastReport = report;

        // Walk the stages the engine actually recorded, so the UI reflects what
        // happened rather than an animation.
        var reached = report.Stages.ToHashSet();

        Steps[0].State = reached.Contains(SwitchStage.Preflight) ? StepState.Done : StepState.Pending;
        Steps[1].State = reached.Contains(SwitchStage.WaitingForSteamExit) ? StepState.Done
            : reached.Contains(SwitchStage.ClosingSteam) ? StepState.Failed : StepState.Pending;
        Steps[2].State = reached.Contains(SwitchStage.StartingSteam) ? StepState.Done : StepState.Pending;

        Steps[3].State = report.Outcome switch
        {
            SwitchOutcome.Completed => StepState.Done,
            SwitchOutcome.SwitchedNotSignedIn => StepState.Unverified,
            // Reaching the account offline is a success, not a failure. Left
            // to the `_ =>` arm it would have drawn as Failed.
            SwitchOutcome.OfflineSessionVerified => StepState.Done,
            SwitchOutcome.NoChangeNeeded => StepState.Done,
            SwitchOutcome.DryRunOk => StepState.Pending,
            // Nothing was checked before Steam started; after that, the check
            // was cut short. Neither is a failure.
            SwitchOutcome.Cancelled => report.SteamWasStarted ? StepState.Unverified : StepState.Pending,
            _ => StepState.Failed,
        };

        Progress = 100;
        // ReachedTarget, not VerifiedActive: an offline session is confirmed,
        // so the result must not be drawn as a failure. The message beside it
        // says which of the two it was.
        ResultIsVerified = report.ReachedTarget;
        HasResult = true;
        ResultMessage = report.Outcome switch
        {
            // First, whatever the outcome: the user has to act on this one.
            _ when report.Rollback == SelectionRollback.Failed => Strings.Get("Outcome.RestoreFailed"),
            SwitchOutcome.Cancelled when report.SteamWasStarted => Strings.Get("Outcome.CancelledAfterStart"),
            SwitchOutcome.Cancelled when report.Rollback == SelectionRollback.Restored
                => Strings.Get("Outcome.CancelledRestored"),
            SwitchOutcome.Cancelled => Strings.Get("Outcome.CancelledUnchanged"),
            SwitchOutcome.Completed => Strings.Get("Outcome.Completed"),
            SwitchOutcome.SwitchedNotSignedIn => Strings.Get("Outcome.NotSignedIn"),
            // Without this it fell to `_ =>` and read "could not be verified",
            // which is the opposite of what happened.
            SwitchOutcome.OfflineSessionVerified => Strings.Get("Outcome.OfflineVerified"),
            SwitchOutcome.AuthenticationRequired => Strings.Get("Outcome.AuthRequired"),
            SwitchOutcome.IdentityMismatch => Strings.Get("Outcome.Mismatch"),
            SwitchOutcome.SteamDidNotStart => Strings.Get("Outcome.DidNotStart"),
            SwitchOutcome.NoChangeNeeded => Strings.Get("Outcome.Completed"),
            SwitchOutcome.Failed when report.Reason.Contains("game is running", StringComparison.OrdinalIgnoreCase)
                => Strings.Get("Outcome.GameRunning"),
            SwitchOutcome.Failed => report.Reason,
            SwitchOutcome.AdapterError when !report.SteamWasStarted => Strings.Get(
                report.Rollback == SelectionRollback.Restored ? "Outcome.StoppedRestored" : "Outcome.StoppedUnchanged"),
            _ => Strings.Get("Outcome.Unverified"),
        };

        History.Insert(0, new SwitchHistoryEntry(
            From: Current?.DisplayName ?? "—",
            To: Target?.DisplayName ?? "—",
            At: DateTimeOffset.Now,
            Verified: report.ReachedTarget,
            Outcome: report.Outcome.ToString()));
        while (History.Count > 8) History.RemoveAt(History.Count - 1);

        // This list is in-memory and capped, so it was gone on the next start.
        // The shell listens here and writes the attempt to the account store,
        // which is what makes "Account Activity" survive a restart. Dry runs
        // are excluded: nothing happened, and recording one as history would
        // imply Steam was actually touched.
        if (!report.DryRun) AttemptCompleted?.Invoke(this, report);
    }

    /// <summary>
    /// Raised once per EXECUTED switch attempt, successful or not, after the
    /// screen has been updated. Not raised for dry runs.
    /// </summary>
    public event EventHandler<SwitchReport>? AttemptCompleted;

    /// <summary>
    /// Seeds the visible list from previously stored attempts, oldest last.
    /// Called once at startup; appends rather than inserting so the stored
    /// order is preserved.
    /// </summary>
    public void SeedHistory(IEnumerable<SwitchHistoryEntry> stored)
    {
        foreach (var entry in stored)
        {
            if (History.Count >= 8) break;
            History.Add(entry);
        }
    }

    private void MarkRunningStepFailed()
    {
        foreach (var s in Steps)
            if (s.State == StepState.Running) s.State = StepState.Failed;
    }

    /// <summary>
    /// Clears the screen after an unhandled failure so it does not sit forever
    /// showing a progress bar for work that is no longer running.
    /// </summary>
    public void AbortAfterFailure()
    {
        _timer.Stop();
        IsRunning = false;
        CanCancel = false;
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        foreach (var step in Steps)
            if (step.State == StepState.Running) step.State = StepState.Failed;
        ResultIsVerified = false;
        HasResult = true;
        ResultMessage = Strings.Get("Outcome.Unverified");
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void OpenSteam()
    {
        try { _adapter.StartSteam(); } catch (InvalidOperationException) { /* surfaced by diagnostics */ }
    }

    public void RefreshLanguage()
    {
        foreach (var s in Steps) s.Refresh();
        OnPropertyChanged(nameof(Steps));
    }
}

public sealed record SwitchHistoryEntry(string From, string To, DateTimeOffset At, bool Verified, string Outcome)
{
    public string When => At.ToLocalTime().ToString("t", Strings.Culture);
}
