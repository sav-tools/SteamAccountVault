using System.IO;
using System.Reflection;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SAV.Core;
using SAV.Diagnostics;
using SAV.Infrastructure;
using SAV.Localization;

namespace SAV.Desktop.ViewModels;

public enum Page { AllAccounts, Favorites, Groups, Switching, Activity, Diagnostics, Settings, About }

public sealed partial class ShellViewModel : ObservableObject
{
    private readonly ISteamAdapter _adapter;
    private readonly SwitchCoordinator _coordinator;
    private readonly AccountStore _store;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _poll;

    // The AccountIDs Steam reported when the list was last rebuilt. The poll
    // compares Steam's current list against this, not against the rows, so a
    // remembered account that for any reason never becomes a row cannot make
    // every poll rebuild the list.
    private IReadOnlySet<uint> _listedSteamIds = new HashSet<uint>();
    private readonly string _databasePath;

    /// <summary>
    /// Set once the constructor has finished, so applying stored preferences
    /// does not immediately write them back.
    /// </summary>
    private bool _settled;

    public ShellViewModel(
        ISteamAdapter adapter,
        SwitchCoordinator coordinator,
        AccountStore store,
        Dispatcher dispatcher,
        string databasePath = "",
        UserPreferences? preferences = null)
    {
        _adapter = adapter;
        _coordinator = coordinator;
        _store = store;
        _dispatcher = dispatcher;
        _databasePath = databasePath;

        // Read the CURRENT state rather than assuming the default. IsArabic
        // was left at false here while App applied Arabic before this type
        // existed, so the language buttons showed English selected on an
        // Arabic window. It went unnoticed because FlowDirectionConverter
        // ignores the value it is handed and reads Strings directly, so the
        // window itself laid out correctly and only the buttons lied.
        IsArabic = Strings.IsRightToLeft;
        IsLightTheme = Services.ThemeManager.Current == Services.AppTheme.Light;

        Switching = new SwitchViewModel(adapter, coordinator, dispatcher);
        Switching.Finished += (_, _) => { Refresh(); };
        Switching.AttemptCompleted += PersistAttempt;

        AccountsView = CollectionViewSource.GetDefaultView(Accounts);
        AccountsView.Filter = FilterAccount;

        Strings.LanguageChanged += (_, _) => RefreshLanguage();

        HelloAvailable = SAV.Security.WindowsHello.IsAvailable();

        // Language and theme are applied by App before this type exists, so
        // that the recovery dialogs -- which run first -- are in the user's
        // language. These two have no earlier owner and are applied here.
        //
        // Both or neither. Restoring UseWindowsHello without IsLocked would
        // show a lock switched on over an already-open account list, which
        // tells the user they are protected when they are not.
        //
        // Safe even if Hello has become unavailable since: Unlock treats
        // NotAvailable by explaining and letting the user in, so a machine
        // that loses Hello cannot leave them shut out of their own records.
        if (preferences is not null)
        {
            ViewMode = preferences.ViewMode;
            UseWindowsHello = preferences.UseWindowsHello;
            _checkForUpdatesDaily = preferences.CheckForUpdatesDaily;
            IsLocked = preferences.UseWindowsHello;
        }

        Refresh();
        SeedStoredHistory();

        // Steam's active account can change without SAV: the user may switch in
        // Steam directly. Poll gently so the UI stays truthful.
        _poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(5),
        };
        _poll.Tick += (_, _) => { if (!Switching.IsRunning) RefreshActiveOnly(); };
        _poll.Start();

        _settled = true;
    }

    /// <summary>
    /// Stores the four choices SAV remembers. Called from the generated
    /// change hooks below rather than from each command, so a preference set
    /// by any route is kept -- a toggle that saves only when clicked in one
    /// particular place is the kind of half-wired control this project has
    /// been told not to ship.
    /// </summary>
    private void Remember()
    {
        if (!_settled || _databasePath.Length == 0) return;

        new UserPreferences
        {
            Language = IsArabic ? "ar" : "en",
            Theme = IsLightTheme ? "light" : "dark",
            UseWindowsHello = UseWindowsHello,
            ViewMode = ViewMode,
            CheckForUpdatesDaily = _checkForUpdatesDaily,
        }.Save(_databasePath);

        // Deliberately not surfaced. Save reports failure so a caller CAN
        // act, and here the right action is none: losing a view preference is
        // not worth a dialog during ordinary use, and the user finds out by
        // the setting not sticking. Nothing is at risk -- unlike the backup
        // note, whose ignored return cost a repeating full-database copy.
    }

    partial void OnIsArabicChanged(bool value) => Remember();
    partial void OnIsLightThemeChanged(bool value) => Remember();
    partial void OnUseWindowsHelloChanged(bool value) => Remember();
    partial void OnViewModeChanged(int value) => Remember();

    /// <summary>The update card and sidebar marker. Null until App attaches the updater.</summary>
    [ObservableProperty] private UpdateViewModel? _updates;

    private bool _checkForUpdatesDaily;

    /// <summary>
    /// Builds the update card with the two things only the shell knows: whether
    /// a switch is running right now, and how to stop switches once SAV has
    /// handed over. Both are evaluated at the moment of the final press.
    /// </summary>
    public UpdateViewModel AttachUpdates(
        SAV.Updates.IUpdateEngine engine,
        SAV.Updates.ReleaseVersion installed,
        SAV.Updates.InstallKind kind,
        Func<SAV.Updates.HandoffLease, System.Diagnostics.ProcessStartInfo, bool> startInstaller,
        SAV.Updates.StartupOutcome? startup = null,
        Action<Uri>? openPage = null,
        Action<string>? revealFile = null,
        Func<DateTimeOffset>? clock = null)
    {
        Updates = new UpdateViewModel(
            engine, installed, kind,
            gate: () => SAV.Updates.HandoffGate.Check(kind,
                switchRunning: Switching.IsRunning || _coordinator.IsBusy,
                // Every storage operation SAV runs after start-up (edits, the
                // re-key, history writes) runs synchronously on this thread,
                // so none can be in progress while a button handler runs.
                // Start-up recovery and migration finish before this view
                // model exists. A future background operation must report here.
                storageBusy: false),
            handoff: (lease, start) =>
            {
                // Stop switches BEFORE the installer exists: from here on SAV
                // is closing, and a switch it started could not be finished.
                Switching.Suspended = true;
                if (startInstaller(lease, start)) return true;
                Switching.Suspended = false;
                return false;
            },
            startup: startup,
            checkDaily: _checkForUpdatesDaily,
            saveDaily: value => { _checkForUpdatesDaily = value; Remember(); },
            openPage: openPage,
            revealFile: revealFile,
            clock: clock);

        // The result of the previous run's update is news: open where it is said.
        if (startup is { Outcome: not SAV.Updates.UpdateOutcome.None }) Page = Page.Settings;
        return Updates;
    }

    public SwitchViewModel Switching { get; }
    public ObservableCollection<AccountItemViewModel> Accounts { get; } = [];
    public ICollectionView AccountsView { get; }
    public ObservableCollection<string> Groups { get; } = [];

    [ObservableProperty] private Page _page = Page.AllAccounts;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _selectedGroup = "";
    [ObservableProperty] private AccountItemViewModel? _activeAccount;
    [ObservableProperty] private string _steamStateText = "";
    [ObservableProperty] private bool _steamRunning;
    [ObservableProperty] private string _clientBuild = "";
    [ObservableProperty] private string _steamPath = "";
    [ObservableProperty] private string _storageHealth = "";

    /// <summary>
    /// Why the list is short -- Steam's remembered-account list or rows in
    /// SAV's own database could not be read -- or empty when all is well. Drives the warning banner: an empty account list used to
    /// render identically whether the user had no accounts or the file was
    /// unreadable, and only one of those is good news.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccountListError))]
    private string _accountListError = "";

    public bool HasAccountListError => !string.IsNullOrEmpty(AccountListError);

    /// <summary>The banner's headline, which names whose data is at fault.</summary>
    [ObservableProperty] private string _accountListErrorTitle = "";

    [ObservableProperty] private string _lastCheck = "";
    [ObservableProperty] private string? _diagnosticReport;
    [ObservableProperty] private bool _isArabic;

    /// <summary>
    /// How many records name a Steam account that Steam no longer lists.
    /// Since 1.0.1, records that never named an account are counted in
    /// <see cref="UnlinkedCount"/> instead.
    /// </summary>
    [ObservableProperty] private int _forgottenCount;

    /// <summary>Records that name no Steam account. See <see cref="AccountItemViewModel.IsUnlinked"/>.</summary>
    [ObservableProperty] private int _unlinkedCount;

    /// <summary>
    /// Accounts Steam lists right now -- the number of sessions there are to
    /// switch between. The "Total Accounts" tile used to show every ROW, so
    /// three imported labels with no account behind them made 9 Steam
    /// accounts read as 12.
    /// </summary>
    [ObservableProperty] private int _steamAccountCount;

    /// <summary>
    /// The names behind <see cref="SteamAccountCount"/>, for the add-account
    /// window's "Accounts Steam currently remembers" line. Rows with no Steam
    /// session are left out: once the number stopped counting them, listing
    /// them under it made the line contradict itself.
    /// </summary>
    public IReadOnlyList<string> SteamAccountNames() =>
        Accounts.Where(a => a.Steam is not null).Select(a => a.DisplayName).ToList();

    /// <summary>
    /// True when the alias, group and notes are encrypted on disk with
    /// Windows DPAPI.
    ///
    /// <para>The footer reads this rather than asserting protection. The
    /// reference image this interface was drawn from claimed DPAPI protection
    /// at a time when the source contained no such call, and the rule since
    /// has been that the claim follows the code. Now that it does, the claim
    /// still has to follow the <b>outcome</b>: on a machine where
    /// <c>ProtectedData</c> fails, the records are stored as plain text and
    /// the footer says so.</para>
    /// </summary>
    [ObservableProperty] private bool _metadataProtected;

    /// <summary>
    /// True when this database's private details were encrypted by a
    /// different Windows account. Distinct from "not protected": the data IS
    /// encrypted, it simply cannot be opened here, and the way back is a
    /// deliberate re-key rather than retyping everything.
    /// </summary>
    [ObservableProperty] private bool _keyBelongsToAnotherUser;

    /// <summary>The store's own account of what protection is doing.</summary>
    [ObservableProperty] private MetadataProtectionState _protectionState;

    /// <summary>What the footer says about protection, true either way.</summary>
    [ObservableProperty] private string _protectionBadge = "";

    [ObservableProperty] private string _protectionDetail = "";

    /// <summary>Show accounts the user has filed away. Off by default.</summary>
    [ObservableProperty] private bool _showArchived;

    /// <summary>Null means every status.</summary>
    [ObservableProperty] private AccountDisplayStatus? _statusFilter;

    /// <summary>
    /// One entry in the status filter. Carries the status itself rather than
    /// its label, so the filter never has to match on translated text -- the
    /// list is rebuilt when the language changes and a label comparison would
    /// then silently stop matching.
    /// </summary>
    public sealed record StatusChoice(string Label, AccountDisplayStatus? Status)
    {
        public override string ToString() => Label;
    }

    public ObservableCollection<StatusChoice> StatusChoices { get; } = [];

    [ObservableProperty] private StatusChoice? _selectedStatus;

    partial void OnSelectedStatusChanged(StatusChoice? value) => StatusFilter = value?.Status;

    /// <summary>
    /// Builds the status filter. Only the statuses an account can actually
    /// rest in are offered: Switching is momentary and Error is not reachable
    /// from this list, so offering either would give the user a filter that
    /// always comes back empty.
    /// </summary>
    private void RebuildStatusChoices()
    {
        var keep = SelectedStatus?.Status;

        StatusChoices.Clear();
        StatusChoices.Add(new StatusChoice(Strings.Get("Filter.AllStatuses"), null));
        foreach (var status in new[]
                 {
                     AccountDisplayStatus.Active,
                     AccountDisplayStatus.ActiveOffline,
                     AccountDisplayStatus.Remembered,
                     AccountDisplayStatus.AuthenticationRequired,
                     AccountDisplayStatus.StartsOffline,
                     AccountDisplayStatus.Unverified,
                     AccountDisplayStatus.PreviouslyRemembered,
                     AccountDisplayStatus.Unlinked,
                     AccountDisplayStatus.Archived,
                 })
            StatusChoices.Add(new StatusChoice(LabelFor(status), status));

        SelectedStatus = StatusChoices.FirstOrDefault(c => c.Status == keep) ?? StatusChoices[0];
    }

    private static string LabelFor(AccountDisplayStatus status) => status switch
    {
        AccountDisplayStatus.Active => Strings.Get("Status.Active"),
        AccountDisplayStatus.ActiveOffline => Strings.Get("Status.ActiveOffline"),
        AccountDisplayStatus.Unverified => Strings.Get("Status.Unverified"),
        AccountDisplayStatus.Remembered => Strings.Get("Status.Remembered"),
        AccountDisplayStatus.AuthenticationRequired => Strings.Get("Status.AuthRequired"),
        AccountDisplayStatus.StartsOffline => Strings.Get("Status.Offline"),
        AccountDisplayStatus.PreviouslyRemembered => Strings.Get("Status.PreviouslyRemembered"),
        AccountDisplayStatus.Unlinked => Strings.Get("Status.Unlinked"),
        AccountDisplayStatus.Archived => Strings.Get("Status.Archived"),
        _ => Strings.Get("Status.Unknown"),
    };
    [ObservableProperty] private int _viewMode;   // 0 cards, 1 list
    [ObservableProperty] private bool _isLocked;
    [ObservableProperty] private bool _isLightTheme;
    [ObservableProperty] private bool _useWindowsHello;
    [ObservableProperty] private bool _helloAvailable;
    [ObservableProperty] private string _lockMessage = "";
    [ObservableProperty] private string? _storageMessage;

    /// <summary>
    /// True while the background poll is not running, so the account shown as
    /// active may be out of date.
    ///
    /// <para>This exists because of an audit finding. After three handled
    /// failures SAV stops restarting the poll, which is right -- resuming into
    /// a repeating fault would dialog the user every five seconds. But the
    /// window then went on presenting an account as active, indefinitely, with
    /// nothing saying SAV had given up checking, the user's only warning having
    /// been a dialog they may have read minutes earlier. A stale truth
    /// presented as a current one is the same failure as reporting an
    /// unverified switch as a success, which is the thing this project exists
    /// not to do.</para>
    /// </summary>
    [ObservableProperty] private bool _pollingStopped;

    /// <summary>Raised when the shell wants the add-account wizard shown.</summary>
    public event EventHandler? AddAccountRequested;

    /// <summary>Raised when the user asks to edit an account's own details.</summary>
    public event EventHandler<AccountItemViewModel>? EditAccountRequested;

    /// <summary>Raised when the user asks to rename or remove groups.</summary>
    public event EventHandler? ManageGroupsRequested;

    // summary tiles
    [ObservableProperty] private int _totalAccounts;
    [ObservableProperty] private int _rememberedCount;
    [ObservableProperty] private int _offlineCount;
    [ObservableProperty] private int _needsAuthCount;

    public string Title => Strings.Get("App.Name");

    /// <summary>
    /// The assembly's real version. It used to be hardcoded in XAML as v1.0.0
    /// while the build was 0.9.0, so the window lied about which build was
    /// running -- which matters the first time a release carries a fix.
    /// </summary>
    public static string VersionLine
    {
        get
        {
            var v = System.Reflection.Assembly.GetEntryAssembly()?
                .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?
                .InformationalVersion
                ?? System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
                ?? "unknown";
            var plus = v.IndexOf('+');
            if (plus > 0) v = v[..plus];
            return $"v{v} · Steam Account Vault";
        }
    }
    public string FlowDirectionText => Strings.IsRightToLeft ? "RightToLeft" : "LeftToRight";

    partial void OnSearchTextChanged(string value) => AccountsView.Refresh();
    partial void OnSelectedGroupChanged(string value) => AccountsView.Refresh();
    partial void OnPageChanged(Page value) => AccountsView.Refresh();
    partial void OnShowArchivedChanged(bool value) => AccountsView.Refresh();
    partial void OnStatusFilterChanged(AccountDisplayStatus? value) => AccountsView.Refresh();

    private bool FilterAccount(object o)
    {
        if (o is not AccountItemViewModel a) return false;

        if (Page == Page.Favorites && !a.IsFavorite) return false;

        if (!string.IsNullOrWhiteSpace(SelectedGroup) && SelectedGroup != Strings.Get("Accounts.AllGroups")
            && !string.Equals(a.Group, SelectedGroup, StringComparison.OrdinalIgnoreCase))
            return false;

        // Status, archive and search all live in AccountStatusRule so they can
        // be tested together. Applying them separately here is what produced
        // the empty list when the user filtered to Archived: this project has
        // already shipped a user-visible defect that existed only in the WPF
        // layer and so had nothing watching it.
        return AccountStatusRule.Matches(
            a.DisplayName, a.AccountName, a.Group, a.Notes,
            a.StatusIgnoringArchive, StatusFilter, a.IsArchived, ShowArchived, SearchText);
    }

    /// <summary>
    /// Quiesces the UI after an unhandled failure.
    ///
    /// <para><b>It deliberately does not touch the switching guards while a
    /// switch may still be running.</b> An earlier version force-released both
    /// the coordinator's gate and the view model's flag, which let a second
    /// switch start while the first was still shutting Steam down and writing
    /// the registry -- two switches racing on one Steam install, with the first
    /// run's cleanup tearing down the second run's cancellation source and
    /// writing a stale account name back to the registry. Releasing a guard for
    /// work you cannot prove has stopped is worse than leaving it held.</para>
    ///
    /// <para>It also does not re-read Steam or the database: if that read is
    /// what threw, repeating it here throws again inside the crash handler.</para>
    /// </summary>
    public void QuiesceAfterFailure()
    {
        // Stop the background poll first: it is the most likely source of a
        // repeating exception, and it would keep firing behind a modal dialog.
        _poll.Stop();
        // And say so on screen. The dialog the user saw is a moment; the banner
        // this raises stays up for as long as the display is actually stale.
        PollingStopped = true;

        if (_coordinator.IsBusy || Switching.IsRunning)
        {
            // A switch is genuinely still in flight. Leave every guard alone and
            // let it finish or time out on its own.
            return;
        }

        foreach (var account in Accounts) account.IsSwitching = false;
        Switching.AbortAfterFailure();
    }

    /// <summary>Restarts the background poll once the user has acknowledged a failure.</summary>
    public void ResumePolling()
    {
        _poll.Start();
        PollingStopped = false;
    }

    [RelayCommand]
    public void Refresh()
    {
        var install = _adapter.GetInstall();
        var live = ReadLiveSignals();
        var active = live.Active;
        // Through a wrapper like every other external read in this method.
        // Bare, a throw from the VDF reader reached the constructor and SAV
        // refused to start rather than showing an empty, explained list.
        var steam = SafeRememberedAccounts();
        var records = SafeRecords();
        _listedSteamIds = steam.Select(s => s.Identity.AccountId).ToHashSet();

        Accounts.Clear();

        // The pairing itself is AccountListMerge.Build, in SAV.Core, so that
        // it is tested: it is what stops a record disappearing from the
        // interface when Steam forgets the account it belongs to, and in this
        // project nothing watches logic that lives only in the WPF layer.
        foreach (var (session, record) in AccountListMerge.Build(steam, records))
        {
            Accounts.Add(new AccountItemViewModel
            {
                Steam = session,
                Record = record,
                IsFavorite = record?.Favorite ?? false,
            });

            ApplyLiveSignals(Accounts[^1], live);
        }

        // An offline session is an active account too: without IsActiveOffline
        // here, a verified offline switch left NO card showing as active.
        ActiveAccount = Accounts.FirstOrDefault(a => a.IsActive)
                        ?? Accounts.FirstOrDefault(a => a.IsActiveOffline);

        // These three describe what STEAM reports, so they are counted from
        // Steam's own flags rather than from the display status. The display
        // status puts the user's archive choice above Steam's flags -- quite
        // rightly, for a card -- which meant archiving a remembered account
        // dropped it out of "Remembered by Steam", a count about Steam that
        // a filing decision had no business changing. The same applied to the
        // offline and authentication counts.
        TotalAccounts = Accounts.Count;
        SteamAccountCount = Accounts.Count(a => a.Steam is not null);
        RememberedCount = Accounts.Count(a =>
            a.Steam is { RememberPassword: true, WantsOfflineMode: false });
        OfflineCount = Accounts.Count(a => a.Steam?.WantsOfflineMode == true);
        NeedsAuthCount = Accounts.Count(a => a.Steam is { RememberPassword: false });

        // Records with no session behind them. Counted separately because the
        // brief requires the real remembered-session capacity to stay clearly
        // distinct from the number of records SAV holds, and TotalAccounts is
        // now the second of those two numbers.
        ForgottenCount = Accounts.Count(a => a.IsForgottenBySteam);
        UnlinkedCount = Accounts.Count(a => a.IsUnlinked);

        RebuildGroups();
        RebuildStatusChoices();

        SteamRunning = _adapter.IsSteamRunning();
        SteamStateText = SteamRunning ? Strings.Get("Diag.Running") : Strings.Get("Diag.NotRunning");
        ClientBuild = install.ClientBuild ?? Strings.Get("Common.Unknown");
        SteamPath = install.InstallPath ?? Strings.Get("Common.Unknown");
        StorageHealth = SafeHealth();

        // After the list has been read, not before: the store only learns
        // that rows will not decrypt by trying to decrypt them, so asking
        // earlier gets a confident answer drawn from the key alone.
        RefreshProtectionState();
        RefreshAccountListError();
        LastCheck = DateTimeOffset.Now.ToString("T", Strings.Culture);

        AccountsView.Refresh();
    }

    /// <summary>
    /// The cheap half of <see cref="Refresh"/>, run by the five-second poll so
    /// that a switch the user makes in Steam itself shows up here.
    /// </summary>
    /// <remarks>
    /// Internal rather than private so the desktop test project can drive it.
    /// The poll timer needs a message pump, which no test has, so without this
    /// the whole polling path had nothing watching it.
    /// </remarks>
    internal void RefreshActiveOnly()
    {
        // An account added in Steam's own sign-in window is not a row yet, and
        // everything below only re-colours rows. Measured on the real machine
        // (round 13): three minutes after Steam signed the eighth account in,
        // SAV still listed ten and showed nobody active. The rule is in
        // SAV.Core, where it is tested; this is only the caller's if.
        var remembered = SafeRememberedAccounts();
        if (AccountDiscovery.HasUnlistedAccount(_listedSteamIds, remembered, _adapter.AccountListError))
        {
            Refresh();
            return;
        }

        // Exactly what Refresh uses. The two active tests had drifted apart
        // once already and only the full refresh was right, so both paths now
        // call the same two methods.
        var live = ReadLiveSignals();
        var changed = false;
        foreach (var a in Accounts)
        {
            if (ApplyLiveSignals(a, live)) changed = true;
        }

        if (changed)
        {
            ActiveAccount = Accounts.FirstOrDefault(x => x.IsActive)
                            ?? Accounts.FirstOrDefault(x => x.IsActiveOffline);

            // A collection view does not re-filter on a property change, so a
            // status filter went stale here: the account that had just become
            // active stayed listed under "Remembered", and the one that had
            // stopped being active never appeared there.
            AccountsView.Refresh();
        }

        var running = live.Running;
        if (running != SteamRunning)
        {
            SteamRunning = running;
            SteamStateText = running ? Strings.Get("Diag.Running") : Strings.Get("Diag.NotRunning");
        }
    }

    /// <summary>
    /// Reads whether the store actually managed to protect its metadata, and
    /// words the footer accordingly.
    /// </summary>
    private void RefreshProtectionState()
    {
        MetadataProtectionState state;
        var reasonKnown = true;
        try { state = _store.ProtectionState; }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // NOT Unavailable: that state's text says the names and notes
            // are "stored as plain text". Asking the store failed, so what
            // is on disk is exactly what we do not know -- and over a
            // migrated file the answer is ciphertext, making that the
            // wrong-direction claim this whole type exists to prevent. The
            // honest substitute is "we cannot tell", which is what the
            // reasonKnown flag below turns the detail line into.
            state = MetadataProtectionState.EncryptedButProtectionBrokenHere;
            reasonKnown = false;
        }

        ProtectionState = state;

        // Only the first of these four is a clean bill of health, and only
        // the last may say the words "plain text". The middle two are both
        // states an earlier bool reported wrongly: one says encrypted when
        // old plaintext may still be in the file, the other said plaintext
        // about data that is in fact encrypted under another user's key.
        MetadataProtected = state == MetadataProtectionState.Protected;
        KeyBelongsToAnotherUser = state == MetadataProtectionState.KeyBelongsToAnotherUser;

        (ProtectionBadge, ProtectionDetail) = state switch
        {
            MetadataProtectionState.Protected =>
                (Strings.Get("Security.Badge"), Strings.Get("Security.BadgeSub")),
            MetadataProtectionState.ProtectedButOldTextMayRemain =>
                (Strings.Get("Security.Badge"), Strings.Get("Security.BadgeSubStale")),
            MetadataProtectionState.KeyBelongsToAnotherUser =>
                (Strings.Get("Security.BadgeAnotherUser"), Strings.Get("Security.BadgeSubAnotherUser")),
            MetadataProtectionState.EncryptedButProtectionBrokenHere =>
                (Strings.Get("Security.BadgeBrokenHere"), Strings.Get("Security.BadgeSubBrokenHere")),
            MetadataProtectionState.SomeRecordsUnreadable =>
                (Strings.Get("Security.BadgeDamaged"), Strings.Get("Security.BadgeSubDamaged")),
            MetadataProtectionState.SomeRecordsStillPlainText =>
                (Strings.Get("Security.BadgeStillPlain"), Strings.Get("Security.BadgeSubStillPlain")),
            MetadataProtectionState.Unavailable =>
                (Strings.Get("Security.BadgeLimited"), Strings.Get("Security.BadgeSubUnprotected")),

            // A seventh state added later lands here. It must not inherit
            // "stored as plain text" by default, for the same reason the
            // catch arm must not.
            _ => (Strings.Get("Security.BadgeBrokenHere"), Strings.Get("Security.BadgeSubUnknown")),
        };

        if (!reasonKnown)
        {
            (ProtectionBadge, ProtectionDetail) =
                (Strings.Get("Security.BadgeBrokenHere"), Strings.Get("Security.BadgeSubUnknown"));
        }

        // The reason behind the badge, which the footer shows as a tooltip.
        // The store sets this in six places; the view model copied it in
        // none, so the one place that says WHICH thing went wrong reached
        // nobody. MarkupBindingTests proved the binding exists and could not
        // see that the property it binds to had no producer at all.
        ProtectionProblem = reasonKnown ? SafeProtectionProblem() : null;
    }

    /// <summary>
    /// Whether this row is the account Steam currently has signed in.
    ///
    /// <para>One helper because there were two copies and they disagreed. The
    /// full refresh required a live Steam session before calling a row active;
    /// the five-second poll did not, so if the remembered-accounts list became
    /// unreadable -- every row then showing as forgotten -- the next poll
    /// painted one of them green and called it active on a card that also said
    /// Steam does not remember it.</para>
    /// </summary>
    private static bool IsActiveRow(AccountItemViewModel row, SteamActiveState active) =>
        row.Steam is not null
        && active.Kind == ActiveStateKind.SignedIn
        && active.Identity?.AccountId == row.Steam.Identity.AccountId;

    /// <summary>
    /// What the poll and the full refresh both need, in one place. The two
    /// active tests had already drifted apart once in this file and only the
    /// full refresh was right, so all three flags are decided here.
    /// </summary>
    private readonly record struct LiveSignals(
        SteamActiveState Active, OfflineSignIn? Offline, SteamIdentity? Selected, bool Running);

    private LiveSignals ReadLiveSignals() => new(
        _adapter.GetActiveState(),
        // Steam's own login record, which is the only thing that can name the
        // account in an offline session -- ActiveUser stays 0 throughout one.
        SafeOfflineSignIn(),
        SafeSelectedAccount(),
        _adapter.IsSteamRunning());

    private IReadOnlyList<SteamAccountInfo> SafeRememberedAccounts()
    {
        try { return _adapter.GetRememberedAccounts(); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return [];
        }
    }

    private OfflineSignIn? SafeOfflineSignIn()
    {
        try { return OfflineSessionEvidence.Identify(_adapter); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }

    private SteamIdentity? SafeSelectedAccount()
    {
        try { return _adapter.GetSelectedAccount(); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Applies the three live flags to one row. Returns whether anything
    /// changed, so the caller knows to re-filter the view.
    /// </summary>
    private static bool ApplyLiveSignals(AccountItemViewModel row, LiveSignals live)
    {
        var isActive = IsActiveRow(row, live.Active);

        // Two gates the verifier applies before it consults the same
        // predicate, and which this path was missing:
        //
        //  - Nobody may be signed in ONLINE. Checking only !isActive excluded
        //    this row, not the whole machine, so while one account was signed
        //    in online a DIFFERENT row could be painted Active - Offline.
        //  - The account must actually start offline. Without it, an online
        //    account whose stamp passed the floor earlier in the same client
        //    session stayed eligible: sign in online, then sign out to Steam's
        //    account picker, and for the rest of that process the card read
        //    Active - Offline with nobody signed in -- re-asserted every five
        //    seconds, which is what makes it worse here than in the dialog.
        var isActiveOffline = !isActive
            && live.Active.Kind != ActiveStateKind.SignedIn
            && row.Steam is { WantsOfflineMode: true }
            && live.Offline is { } signIn
            && signIn.Identity.AccountId == row.Steam.Identity.AccountId;

        // The honest middle: Steam is up and was pointed here, but neither
        // signal confirms it. Not a failure -- Steam may still be starting.
        var isSelectedButUnconfirmed = !isActive
            && !isActiveOffline
            && live.Running
            && row.Steam is not null
            && live.Selected?.AccountId == row.Steam.Identity.AccountId;

        var changed = row.IsActive != isActive
                      || row.IsActiveOffline != isActiveOffline
                      || row.IsSelectedButUnconfirmed != isSelectedButUnconfirmed;

        row.IsActive = isActive;
        row.IsActiveOffline = isActiveOffline;
        row.IsSelectedButUnconfirmed = isSelectedButUnconfirmed;
        return changed;
    }

    // These exist to be TOTAL. They previously caught only IOException and
    // InvalidDataException, so a SqliteException -- from a corrupt database, a
    // full disk, or a second instance holding the write lock -- escaped into the
    // dispatcher and took the application down.
    private IReadOnlyList<AccountRecord> SafeRecords()
    {
        try { return _store.List(); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException) { return []; }
    }

    /// <summary>
    /// Writes an executed switch attempt to the store. Failures and
    /// cancellations are recorded too: a history that shows only successes
    /// would misrepresent what the tool has been doing.
    /// </summary>
    private void PersistAttempt(object? sender, SwitchReport report)
    {
        try
        {
            var accountId = Switching.Target?.Record?.Id
                            ?? (Switching.Target is null ? null : FindRecordFor(Switching.Target)?.Id);
            // ReachedTarget, not VerifiedActive: an offline-verified switch
            // IS confirmed, and recording it as unverified contradicted the
            // dialog. The Outcome column still says which kind it was.
            _store.RecordSwitch(accountId, report.Outcome, report.ReachedTarget);
            _store.TrimHistory();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Losing a history row must never affect the switch itself, which
            // has already happened by this point.
            StorageMessage = ex is InvalidDataException ? ex.Message : Strings.Get("Storage.SaveFailed");
        }
    }

    /// <summary>
    /// Fills the activity list from the store at startup. Previously the list
    /// began empty on every run, so a verified switch vanished from view as
    /// soon as SAV was closed.
    /// </summary>
    private void SeedStoredHistory()
    {
        try
        {
            var records = SafeRecords();
            var entries = new List<SwitchHistoryEntry>();

            foreach (var row in _store.History(8))
            {
                // "From" is genuinely unknown for a stored row -- the table
                // records what was switched TO. An em dash says so rather than
                // inventing a previous account.
                var name = records.FirstOrDefault(r => r.Id == row.AccountId)?.Alias ?? "—";
                entries.Add(new SwitchHistoryEntry(
                    From: "—",
                    To: name,
                    At: row.At.ToLocalTime(),
                    Verified: row.Verified,
                    Outcome: row.Outcome));
            }

            Switching.SeedHistory(entries);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // An unreadable history is not a reason to refuse to start.
        }
    }

    private void RefreshAccountListError()
    {
        var parts = new List<string>(2);

        try
        {
            if (_adapter.AccountListError is { Length: > 0 } steam) parts.Add(steam);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            parts.Add($"unavailable ({ex.GetType().Name})");
        }

        var steamFailed = parts.Count > 0;

        // A row SAV's own database could not parse shortens the list just as
        // surely as an unreadable Steam file does, and the user needs telling
        // for the same reason: a silently short list invites them to start
        // adding accounts again over the top of ones that are still there.
        // CheckHealth cannot see this -- integrity_check passes on a sound
        // database holding one nonsense value.
        try
        {
            if (_store.UnreadableRows > 0)
                parts.Add(string.Format(Strings.Culture,
                    Strings.Get("Accounts.UnreadableRows"), _store.UnreadableRows));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            parts.Add($"unavailable ({ex.GetType().Name})");
        }

        var ownFailed = parts.Count > (steamFailed ? 1 : 0);
        AccountListErrorTitle = Strings.Get(
            steamFailed && ownFailed ? "Accounts.BothUnreadableTitle"
            : ownFailed ? "Accounts.OwnRecordsUnreadableTitle"
            : "Accounts.ListUnavailableTitle");
        AccountListError = string.Join(" ", parts);
    }

    /// <summary>
    /// Every AccountID this session knows about -- Steam's remembered list,
    /// SAV's own records, and whatever is signed in now. Used to seed the
    /// error-log redaction, which otherwise only recognises full SteamID64s.
    /// </summary>
    private IReadOnlyList<uint> KnownAccountIds()
    {
        var ids = new List<uint>();
        try
        {
            foreach (var a in _adapter.GetRememberedAccounts()) ids.Add(a.Identity.AccountId);
            if (_adapter.GetActiveState().Identity is { } active) ids.Add(active.AccountId);
            foreach (var r in SafeRecords())
                if (r.Identity is { } id) ids.Add(id.AccountId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // A partial list still redacts what it covers. Failing to build it
            // must not be what stops the report being produced.
        }
        return ids;
    }

    /// <summary>
    /// Reads the store's explanation without letting a second failure take
    /// down the refresh that is already reporting a failure.
    /// </summary>
    private string? SafeProtectionProblem()
    {
        try { return _store.ProtectionProblem; }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }

    private string SafeHealth()
    {
        try { return _store.CheckHealth(); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            return $"unavailable ({ex.GetType().Name})";
        }
    }

    [RelayCommand]
    private async Task SwitchTo(AccountItemViewModel? account)
    {
        if (account is null || Switching.IsRunning) return;

        // Asked here rather than left to the buttons' IsEnabled. Once records
        // Steam has forgotten began appearing in the list, every path that
        // reaches this command inherited them -- including the tray menu,
        // which builds its items straight from Accounts and never consults a
        // button. Switching to an account with no remembered session would
        // shut down the user's Steam and write AutoLoginUser for something
        // that cannot sign in, leaving them at a login prompt with their
        // previous session gone. A disabled button is a courtesy; this is the
        // guard.
        if (!account.CanSwitch) return;

        Page = Page.Switching;
        account.IsSwitching = true;
        try
        {
            await Switching.RunAsync(account, ActiveAccount).ConfigureAwait(true);
        }
        finally
        {
            account.IsSwitching = false;
        }
    }

    [RelayCommand]
    private void OpenSteam()
    {
        try { _adapter.StartSteam(); } catch (InvalidOperationException) { /* diagnostics shows why */ }
    }

    [RelayCommand]
    private void Navigate(string page)
    {
        if (Enum.TryParse<Page>(page, out var p)) Page = p;
    }

    [RelayCommand]
    private void ToggleFavorite(AccountItemViewModel? account)
    {
        if (account is null) return;

        var wanted = !account.IsFavorite;

        // Goes through Mutate like every other stored change. It used to carry
        // its own copy of the get-or-create-and-save logic, which is how the
        // two drifted: the fix for minting a fresh GUID on every click had to
        // be made here and nowhere else, and the next edit command would have
        // needed the same fix again. Mutate also keeps the rule that the view
        // only changes once the change has reached storage, so the star can
        // never disagree with the database.
        if (Mutate(account, r => r with { Favorite = wanted }))
        {
            StorageMessage = null;
            AccountsView.Refresh();
        }
    }

    /// <summary>
    /// The one path by which an account's stored details change. Every edit
    /// command goes through here so that saving, reporting a failure and
    /// refreshing the card can never drift apart between them.
    ///
    /// <para>Returns false when nothing reached storage, and says so in
    /// <see cref="StorageMessage"/>. The caller must not update the display
    /// on false: the view showing an alias the database does not have is the
    /// failure mode this project has already paid for once, with the
    /// favourite star.</para>
    /// </summary>
    private bool Mutate(AccountItemViewModel account, Func<AccountRecord, AccountRecord> change) =>
        TryStore(() =>
        {
            var existing = account.Record ?? FindRecordFor(account);
            var basis = existing ?? new AccountRecord
            {
                Id = Guid.NewGuid(),
                Alias = StartingAliasFor(account),
                Identity = account.Identity.AccountId == 0 ? null : account.Identity,
                AccountName = account.AccountName,
            };

            var updated = change(basis) with { Updated = DateTimeOffset.UtcNow };
            _store.Save(updated);

            account.Record = updated;
            account.IsFavorite = updated.Favorite;
            account.RaiseRecordChanged();
        });

    /// <summary>
    /// Runs one write to the store and turns every refusal into a message the
    /// user can read, in their language. Returns false when nothing reached
    /// storage. Shared by <see cref="Mutate"/> and the 1.0.1 link, merge and
    /// delete paths so the list of refusals cannot drift between them -- the
    /// lesson of the locked-row exception that one catch list knew about and
    /// another did not.
    /// </summary>
    private bool TryStore(Action write)
    {
        try
        {
            write();
            return true;
        }
        catch (NewerDatabaseVersionException)
        {
            StorageMessage = Strings.Get("Edit.NewerVersion");
            return false;
        }
        catch (ProtectionUnavailableException)
        {
            // The whole database is protected and its key will not open
            // here, so there is nowhere safe to put this. Writing it in the
            // clear beside encrypted records, under a footer that says they
            // are encrypted, is the one outcome that must not happen.
            StorageMessage = Strings.Get("Edit.CannotProtect");
            return false;
        }
        catch (ProtectedDataUnreadableException)
        {
            // Must come before the general catches: this is a refusal that
            // PROTECTS the record, not a failure. The alias in memory is a
            // placeholder the store handed the interface so a row had
            // something to show; the real one is still on disk, encrypted
            // under another Windows account's key. Without this catch the
            // exception escapes into WPF and takes the app down, because
            // ProtectedDataUnreadableException derives from Exception and
            // neither catch below covers it.
            StorageMessage = Strings.Get("Edit.Locked");
            return false;
        }
        catch (RecordLinkRefusedException ex)
        {
            // The database no longer matches what the dialog showed. The
            // check ran inside the write's own transaction, so nothing moved.
            StorageMessage = Strings.Get(ex.Reason == RecordLinkRefusal.AccountAlreadyHasRecord
                ? "Unlinked.AccountHasRecord"
                : "Unlinked.Refused");
            return false;
        }
        catch (MergeChoiceMissingException)
        {
            StorageMessage = Strings.Get("Link.ChooseAll");
            return false;
        }
        catch (DuplicateAliasException)
        {
            // Said in the user's own language. The store's message is English
            // prose written for a developer reading a log, and passing it
            // through put an English sentence in the middle of an Arabic
            // window -- while the translated string for exactly this case sat
            // in the table with nothing reading it.
            StorageMessage = Strings.Get("Edit.AliasTaken");
            return false;
        }
        catch (InvalidDataException ex)
        {
            // Validation refusals name the field, never the value, so the
            // message is safe to show. Still English for now; these are the
            // cases a user can only reach by typing a control character.
            StorageMessage = ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            StorageMessage = Strings.Get("Edit.SaveFailed");
            return false;
        }
    }

    /// <summary>
    /// A starting alias for an account that has no record yet, chosen so it
    /// cannot collide.
    ///
    /// <para><see cref="AccountItemViewModel.DisplayName"/> falls back to
    /// Steam's persona name, which is <b>not</b> unique -- two of the user's
    /// accounts can carry the same one. The store's alias index is unique, so
    /// the second such account to need a record would be refused with
    /// "another account already uses that name" for an edit the user never
    /// made to the name at all: they changed a group, or clicked the
    /// favourite star.</para>
    ///
    /// <para>The handle is appended to disambiguate, because it is already
    /// what the interface shows beside the name, so the result is recognisable
    /// rather than arbitrary.</para>
    /// </summary>
    private string StartingAliasFor(AccountItemViewModel account)
    {
        var wanted = account.DisplayName.Trim();
        if (wanted.Length == 0) wanted = account.AccountName.Trim();
        if (wanted.Length == 0) wanted = "account";

        var taken = SafeRecords()
            .Select(r => r.AliasKey())
            .ToHashSet(StringComparer.Ordinal);

        if (!taken.Contains(AccountRecord.AliasKeyFor(wanted))) return wanted;

        var handle = account.Handle;
        var candidate = handle.Length > 0 ? $"{wanted} ({handle})" : wanted;
        if (!taken.Contains(AccountRecord.AliasKeyFor(candidate))) return candidate;

        // Still taken, which needs two accounts sharing a persona name and a
        // handle. Fall back to something that cannot collide rather than
        // letting the save fail.
        for (var n = 2; n < 1000; n++)
        {
            var numbered = $"{candidate} {n}";
            if (!taken.Contains(AccountRecord.AliasKeyFor(numbered))) return numbered;
        }

        return $"{candidate} {Guid.NewGuid():N}";
    }

    /// <summary>
    /// Applies the user's edits from the edit dialog.
    ///
    /// <para><b>Null means "the user did not touch this field"; an empty
    /// string means "the user cleared it".</b> The distinction is the whole
    /// point. Before it existed the dialog sent back everything it was
    /// displaying, so an edit that only changed the group also re-sent the
    /// alias -- and for a row with no stored record that alias was Steam's
    /// persona name, which is not unique. Two accounts sharing a persona name
    /// meant the second one's group edit was refused with "the alias is
    /// already in use", for a name the user never typed, and the account ended
    /// up with no record and no group at all. The same shape cleared a stored
    /// colour that the dialog's palette could not display.</para>
    ///
    /// <para>An all-blank alias still means "keep", because the store requires
    /// one and there is no sense in which an account has no name.</para>
    /// </summary>
    public bool EditAccount(
        AccountItemViewModel account,
        string? alias,
        string? group,
        string? notes,
        string? color,
        bool? archived = null)
    {
        StorageMessage = null;

        var ok = Mutate(account, r => r with
        {
            Alias = string.IsNullOrWhiteSpace(alias) ? r.Alias : alias.Trim(),
            Group = group is null ? r.Group : (group.Trim().Length == 0 ? null : group.Trim()),
            Notes = notes is null ? r.Notes : (notes.Trim().Length == 0 ? null : notes),
            Color = color is null ? r.Color : (color.Trim().Length == 0 ? null : color.Trim()),
            Archived = archived ?? r.Archived,
        });

        if (ok)
        {
            RebuildGroups();

            // A collection view does not re-filter when an item's properties
            // change, so without this an account edited out of the group or
            // status currently being filtered on stayed in the list until some
            // unrelated refresh happened to come along.
            AccountsView.Refresh();
        }

        return ok;
    }

    /// <summary>
    /// Clears the storage-failure notice once the user has read it.
    /// </summary>
    /// <remarks>
    /// The notice is dismissed by the user rather than on a timer or on the
    /// next successful save: it reports that something they asked for did not
    /// happen, and a message about lost work that disappears on its own is
    /// barely better than no message, which is what this had before.
    /// </remarks>
    [RelayCommand]
    private void DismissStorageMessage() => StorageMessage = null;

    [RelayCommand]
    private void ToggleArchive(AccountItemViewModel? account)
    {
        if (account is null) return;
        StorageMessage = null;
        var wanted = !account.IsArchived;
        if (Mutate(account, r => r with { Archived = wanted })) AccountsView.Refresh();
    }

    /// <summary>
    /// Applies a whole batch of group renames and removals as one operation.
    ///
    /// <para>The plan comes from <see cref="GroupRenamePlan"/> in SAV.Core,
    /// which resolves every rename against the groups as they were when the
    /// user pressed Save. Working out the members inside this loop instead is
    /// what let one rename pick up the accounts the previous rename had just
    /// moved: renaming A to B and B to C in one dialog session put everything
    /// in C, a swap of two names merged them, both saves returned true and the
    /// dialog reported success.</para>
    ///
    /// <para>Returns the number of accounts saved, or null if any save failed.
    /// Zero is not failure and is not success either -- it means the batch
    /// matched nothing, which used to be reported as a completed rename.</para>
    /// </summary>
    public int? ApplyGroupChanges(IReadOnlyList<GroupRenamePlan.Rename> renames)
    {
        ArgumentNullException.ThrowIfNull(renames);
        StorageMessage = null;

        var rows = Accounts.ToList();
        var work = GroupRenamePlan.Build(rows.Select(a => a.Group).ToList(), renames);

        var saved = 0;
        var failed = false;
        foreach (var (index, group) in work)
        {
            // Not short-circuiting: an account that cannot be saved must not
            // stop the ones after it from being saved.
            if (Mutate(rows[index], r => r with { Group = group })) saved++;
            else failed = true;
        }

        RebuildGroups();
        AccountsView.Refresh();
        return failed ? null : saved;
    }

    /// <summary>Renames one group. Kept for a single rename; batches go
    /// through <see cref="ApplyGroupChanges"/>.</summary>
    public int? RenameGroup(string from, string to) =>
        ApplyGroupChanges([new GroupRenamePlan.Rename(from, to)]);

    /// <summary>
    /// Removes a group. The accounts in it are kept and simply stop being
    /// grouped -- deleting a label must never delete what it labelled.
    /// </summary>
    public int? DeleteGroup(string name) =>
        ApplyGroupChanges([new GroupRenamePlan.Rename(name, null)]);

    /// <summary>
    /// Rebuilds the group filter from what the accounts actually carry,
    /// keeping the user's current choice if it still exists. Until editing
    /// existed this list could only ever hold "All Groups", because nothing
    /// could set a group in the first place.
    /// </summary>
    private void RebuildGroups()
    {
        var chosen = SelectedGroup;

        Groups.Clear();
        Groups.Add(Strings.Get("Accounts.AllGroups"));
        foreach (var g in Accounts.Select(a => a.Group)
                                  .Where(g => !string.IsNullOrWhiteSpace(g))
                                  .Distinct(StringComparer.OrdinalIgnoreCase)
                                  .Order(StringComparer.CurrentCulture))
            Groups.Add(g!);

        SelectedGroup = Groups.Contains(chosen) ? chosen : Groups[0];
    }

    /// <summary>
    /// The stored record for a list row that is not already holding one.
    ///
    /// <para>Uses <see cref="AccountListMerge.IsSameAccount"/> -- the same
    /// matcher that built the list -- rather than its own copy of the rule.
    /// The copy it used to have was missing the merge's empty-name guard and
    /// its already-claimed exclusion, so it could hand a row the record that
    /// another row was already showing: the user's own name for one account
    /// appearing on two rows, and the next edit from either one silently
    /// overwriting the other.</para>
    ///
    /// <para>The exclusion is the half that cannot be moved into the matcher,
    /// because it is about this list rather than about the record.</para>
    /// </summary>
    private AccountRecord? FindRecordFor(AccountItemViewModel account)
    {
        var claimed = Accounts
            .Where(a => !ReferenceEquals(a, account) && a.Record is not null)
            .Select(a => a.Record!.Id)
            .ToHashSet();

        return SafeRecords().FirstOrDefault(r =>
            !claimed.Contains(r.Id)
            && AccountListMerge.IsSameAccount(r, account.Identity.AccountId, account.AccountName));
    }

    [RelayCommand]
    private void RunDiagnostics()
    {
        Refresh();
        DiagnosticReport = DiagnosticReport_Build();
        Page = Page.Diagnostics;
    }

    private string DiagnosticReport_Build() => SAV.Diagnostics.DiagnosticReport.Build(new SAV.Diagnostics.DiagnosticReport.Input
    {
        Install = _adapter.GetInstall(),
        ActiveState = _adapter.GetActiveState(),
        SteamProcessCount = _adapter.GetSteamProcessIds().Count,
        HelperProcessCount = _adapter.GetHelperProcessCount(),
        RunningAppId = _adapter.GetRunningAppId(),
        Accounts = _adapter.GetRememberedAccounts(),
        DatabaseHealth = SafeHealth(),

        // Previously left empty, so every report claimed count=0 regardless of
        // what had actually gone wrong. Build() redacts the whole report, and
        // Tail() redacts again on the way out of the file.
        // The IDs are passed in because Tail cannot know them: without them
        // Redact catches only full SteamID64s, and a bare 32-bit AccountID in
        // an older log line reached the report untouched.
        RecentErrors = SAV.Diagnostics.ErrorLog.Tail(20, KnownAccountIds()),

        // Also previously left empty, so [last switch] read "none in this
        // session" no matter how many had run. Feeding it in additionally seeds
        // the report's redaction pass with the account IDs that attempt
        // touched, which it was missing.
        LastSwitch = Switching.LastReport,
    });

    /// <summary>
    /// Writes the current diagnostic report to a file the user picks.
    ///
    /// <para>Local file only. SAV has no upload path and this does not add one:
    /// the user decides who, if anyone, ever sees the report. The content is
    /// the same redacted text shown on screen, so there is nothing in the file
    /// they have not already been shown.</para>
    /// </summary>
    [RelayCommand]
    private void ExportDiagnostics()
    {
        try
        {
            if (string.IsNullOrEmpty(DiagnosticReport)) DiagnosticReport = DiagnosticReport_Build();

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = Strings.Get("Diag.ExportTitle"),
                FileName = $"sav-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                DefaultExt = ".txt",
                Filter = "Text file (*.txt)|*.txt",
                InitialDirectory = SAV.Diagnostics.ErrorLog.DirectoryPath,
                AddExtension = true,
                OverwritePrompt = true,
            };

            if (dialog.ShowDialog() != true) return;

            File.WriteAllText(dialog.FileName, DiagnosticReport);
            StorageMessage = Strings.Get("Diag.ExportDone") + " " + dialog.FileName;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            StorageMessage = Strings.Get("Diag.ExportFailed") + $" ({ex.GetType().Name})";
        }
    }

    [RelayCommand]
    private void SetLanguage(string language)
    {
        Strings.SetLanguage(language == "ar" ? AppLanguage.Arabic : AppLanguage.English);
    }

    [RelayCommand]
    private void SetViewMode(string mode) => ViewMode = int.TryParse(mode, out var m) ? m : 0;

    [RelayCommand]
    private void AddAccount() => AddAccountRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ManageGroups()
    {
        StorageMessage = null;
        ManageGroupsRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void EditAccountDetails(AccountItemViewModel? account)
    {
        if (account is null) return;
        StorageMessage = null;
        EditAccountRequested?.Invoke(this, account);
    }

    // ------------------------------------------------ unlinked records (1.0.1)

    /// <summary>Raised when the user asks to link or merge an unlinked record.</summary>
    public event EventHandler<AccountItemViewModel>? LinkAccountRequested;

    /// <summary>Raised when the user asks to delete an unlinked record; the handler confirms first.</summary>
    public event EventHandler<AccountItemViewModel>? DeleteUnlinkedRequested;

    /// <summary>One Steam account offered as a link target, with why it was suggested, if it was.</summary>
    public sealed record LinkTarget(AccountItemViewModel Account, LegacyRecordLink.MatchReason? Suggested);

    [RelayCommand]
    private void LinkUnlinked(AccountItemViewModel? account)
    {
        if (account is null || !account.IsUnlinked) return;
        StorageMessage = null;
        if (account.IsLocked)
        {
            StorageMessage = Strings.Get("Unlinked.Locked");
            return;
        }
        LinkAccountRequested?.Invoke(this, account);
    }

    [RelayCommand]
    private void DeleteUnlinked(AccountItemViewModel? account)
    {
        if (account is null || !account.IsUnlinked) return;
        StorageMessage = null;
        if (account.IsLocked)
        {
            StorageMessage = Strings.Get("Unlinked.Locked");
            return;
        }
        DeleteUnlinkedRequested?.Invoke(this, account);
    }

    /// <summary>
    /// Every account Steam lists, as targets for <paramref name="unlinked"/>,
    /// with name-based suggestions first. A suggestion is a label on a row,
    /// never a selection: the dialog opens with nothing chosen.
    /// </summary>
    public IReadOnlyList<LinkTarget> LinkTargetsFor(AccountItemViewModel unlinked)
    {
        ArgumentNullException.ThrowIfNull(unlinked);

        var rows = Accounts.Where(a => a.Steam is not null).ToList();
        if (unlinked.Record is null) return rows.Select(r => new LinkTarget(r, null)).ToList();

        var reasons = LegacyRecordLink.Suggest(unlinked.Record, rows.Select(r => r.Steam!))
            .GroupBy(s => s.Steam.Identity.AccountId)
            .ToDictionary(g => g.Key, g => g.First().Reason);

        return rows
            .Select(r => new LinkTarget(
                r,
                reasons.TryGetValue(r.Identity.AccountId, out var why) ? why : null))
            .OrderBy(t => t.Suggested is null ? 1 : 0)
            .ThenBy(t => t.Suggested)
            .ToList();
    }

    /// <summary>
    /// What choosing <paramref name="target"/> would do: null for a plain
    /// link (the account has no record yet), otherwise the merge plan with
    /// its conflicts for the user to settle.
    /// </summary>
    public RecordMergePlan? PlanFor(AccountItemViewModel unlinked, AccountItemViewModel target)
    {
        ArgumentNullException.ThrowIfNull(unlinked);
        ArgumentNullException.ThrowIfNull(target);
        if (unlinked.Record is null) throw new InvalidOperationException("Nothing to link.");

        var existing = target.Record ?? FindRecordFor(target);
        return existing is null ? null : RecordMergePlan.Build(existing, unlinked.Record);
    }

    /// <summary>
    /// Links <paramref name="unlinked"/> to <paramref name="target"/>, or
    /// merges it into the record the target already has, with the user's
    /// <paramref name="choices"/> for every conflict. Only ever called from
    /// the dialog's confirm button. Rebuilds the list afterwards, because two
    /// rows have become one.
    /// </summary>
    public bool LinkOrMerge(
        AccountItemViewModel unlinked,
        AccountItemViewModel target,
        IReadOnlyDictionary<MergeField, MergeChoice>? choices)
    {
        ArgumentNullException.ThrowIfNull(unlinked);
        ArgumentNullException.ThrowIfNull(target);
        StorageMessage = null;

        if (!unlinked.IsUnlinked || unlinked.Record is null || target.Steam is null)
        {
            StorageMessage = Strings.Get("Unlinked.Refused");
            return false;
        }
        if (unlinked.IsLocked || target.IsLocked)
        {
            StorageMessage = Strings.Get("Unlinked.Locked");
            return false;
        }

        var record = unlinked.Record;
        var steam = target.Steam;
        var ok = TryStore(() =>
        {
            var existing = target.Record ?? FindRecordFor(target);
            if (existing is null)
            {
                _store.LinkRecord(LegacyRecordLink.Link(record, steam));
            }
            else
            {
                var merged = RecordMergePlan.Build(existing, record)
                    .Apply(choices ?? new Dictionary<MergeField, MergeChoice>());
                _store.MergeRecords(merged, record.Id);
            }
        });

        if (ok) Refresh();
        return ok;
    }

    /// <summary>
    /// Deletes an unlinked record. The caller has already asked the user;
    /// the store re-checks inside its transaction that the record still names
    /// no Steam account, so a stale confirmation cannot delete a linked one.
    /// </summary>
    public bool DeleteUnlinkedRecord(AccountItemViewModel unlinked)
    {
        ArgumentNullException.ThrowIfNull(unlinked);
        StorageMessage = null;

        if (!unlinked.IsUnlinked || unlinked.Record is null)
        {
            StorageMessage = Strings.Get("Unlinked.Refused");
            return false;
        }
        if (unlinked.IsLocked)
        {
            StorageMessage = Strings.Get("Unlinked.Locked");
            return false;
        }

        var id = unlinked.Record.Id;
        var ok = TryStore(() => _store.DeleteUnlinked(id));
        if (ok) Refresh();
        return ok;
    }

    [RelayCommand]
    private void SetTheme(string theme)
    {
        var next = theme.Equals("light", StringComparison.OrdinalIgnoreCase)
            ? Services.AppTheme.Light
            : Services.AppTheme.Dark;
        Services.ThemeManager.Apply(next);
        IsLightTheme = next == Services.AppTheme.Light;
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        Services.ThemeManager.Toggle();
        IsLightTheme = Services.ThemeManager.Current == Services.AppTheme.Light;
    }

    /// <summary>
    /// Hides the account list behind a local lock. This is a privacy screen, not
    /// a security boundary, and the UI says so: SAV holds no credentials, so
    /// there is nothing here for a lock to protect. Windows Hello can gate it,
    /// but it still only hides a window.
    /// </summary>
    [RelayCommand]
    private void Lock()
    {
        LockMessage = string.Empty;
        IsLocked = true;
    }

    [RelayCommand]
    private async Task Unlock()
    {
        if (!UseWindowsHello)
        {
            IsLocked = false;
            return;
        }

        LockMessage = Strings.Get("Lock.Checking");
        var result = await SAV.Security.WindowsHello
            .RequestConsentAsync(Strings.Get("Lock.HelloPrompt")).ConfigureAwait(true);

        switch (result)
        {
            case SAV.Security.HelloResult.Verified:
                LockMessage = string.Empty;
                IsLocked = false;
                break;
            case SAV.Security.HelloResult.NotAvailable:
                // Hello is not set up. Say so and unlock rather than trapping
                // the user behind a check their machine cannot perform.
                LockMessage = Strings.Get("Lock.NoHello");
                UseWindowsHello = false;
                IsLocked = false;
                break;
            case SAV.Security.HelloResult.Refused:
                LockMessage = Strings.Get("Lock.Refused");
                break;
            default:
                LockMessage = Strings.Get("Lock.HelloError");
                UseWindowsHello = false;
                IsLocked = false;
                break;
        }
    }

    /// <summary>
    /// True once the user has pressed "Start again on this machine" once and
    /// has been shown what it costs. The second press performs it.
    ///
    /// <para>Two presses rather than a message box, because a dialog raised
    /// from here would be logic in a layer nothing can test -- the same
    /// reason CLAUDE.md keeps predicates out of <c>App.xaml.cs</c>. This way
    /// the whole confirmation is in the view model and a test can drive it.
    /// </para>
    /// </summary>
    /// <summary>
    /// The store's specific reason, when it has one. Bound as the footer's
    /// tooltip -- AccountStore.ProtectionProblem was set by three paths and
    /// rendered by nothing at all before this.
    /// </summary>
    [ObservableProperty] private string? _protectionProblem;

    [ObservableProperty] private bool _rekeyArmed;

    /// <summary>
    /// Re-keys a database whose private details were encrypted by another
    /// Windows account, clearing the fields that cannot be read and keeping
    /// every account.
    ///
    /// <para>Deliberately not automatic, and deliberately two presses. The
    /// most likely way to arrive in this state is opening the wrong Windows
    /// profile by accident, and doing this silently would wipe the names and
    /// notes of somebody whose data was never in danger.</para>
    /// </summary>
    [RelayCommand]
    private void StartAgainOnThisMachine()
    {
        if (!KeyBelongsToAnotherUser) return;

        if (!RekeyArmed)
        {
            RekeyArmed = true;
            StorageMessage = Strings.Get("Rekey.Confirm");
            return;
        }

        RekeyArmed = false;

        // Computed OUTSIDE the try, so the catch can name it. The store takes
        // this backup before it touches anything, which means a failed re-key
        // still leaves a full copy of the database on disk.
        var backup = Path.Combine(
            Path.GetDirectoryName(_databasePath) is { Length: > 0 } d ? d : ".",
            $"accounts.before-rekey-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.db");

        try
        {
            var replaced = _store.StartAgainOnThisMachine(backup);
            StorageMessage = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Strings.Get("Rekey.Done"), replaced, backup);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Names the backup even on failure. "Nothing was changed" is
            // true of the database and false of the folder: BackupTo runs
            // before the transaction, so a full copy of the database is
            // already sitting beside it, outside the accounts.db.bak*
            // rotation, with nothing to clean it up. Saying "nothing was
            // changed" and stopping there is how fix 9's leak came back on
            // the failure path.
            StorageMessage = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Strings.Get("Rekey.Failed"), backup);
        }

        RefreshProtectionState();
        Refresh();
    }

    [RelayCommand]
    private void ToggleWindowsHello()
    {
        if (!UseWindowsHello && !SAV.Security.WindowsHello.IsAvailable())
        {
            HelloAvailable = false;
            UseWindowsHello = false;
            LockMessage = Strings.Get("Lock.NoHello");
            return;
        }
        UseWindowsHello = !UseWindowsHello;
    }

    internal void RefreshLanguage()   // internal: a test cannot raise the process-wide event
    {
        IsArabic = Strings.IsRightToLeft;
        foreach (var a in Accounts) a.RaiseLanguageChanged();

        // Both of these lists hold translated text, and the group filter
        // compares the user's selection against the translated "All Groups".
        // Without rebuilding them, switching language left the old-language
        // entry selected, the filter read it as the name of a real group that
        // no account belonged to, and the whole account list went empty.
        RebuildGroups();
        RebuildStatusChoices();

        // The footer's two lines and the banner are stored strings, not Loc
        // bindings, so the blanket OnPropertyChanged below does not
        // re-translate them.
        RefreshProtectionState();
        RefreshAccountListError();

        Switching.RefreshLanguage();
        SteamStateText = SteamRunning ? Strings.Get("Diag.Running") : Strings.Get("Diag.NotRunning");
        OnPropertyChanged(string.Empty);   // everything bound through Loc
    }
}
