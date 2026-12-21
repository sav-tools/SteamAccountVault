using SAV.Core;

namespace SAV.Steam;

/// <summary>
/// A scriptable in-memory Steam for development and tests. Lets the engine be
/// exercised — including every failure shape — with no real Steam installation,
/// no real account and no authentication.
///
/// <see cref="StateScript"/> replays a sequence of active-state readings so the
/// verifier's hazards can be tested deterministically: stale state after
/// shutdown, the normal startup period with nobody signed in, an offline-mode
/// account that never signs in, torn readings, and Steam failing to start.
/// </summary>
public sealed class MockSteamAdapter : ISteamAdapter
{
    private readonly List<SteamAccountInfo> _accounts = [];
    private int _scriptIndex = -1;

    public bool Installed { get; set; } = true;
    public bool ExecutablePresent { get; set; } = true;
    public string ClientBuild { get; set; } = "mock-build";
    public uint RunningAppId { get; set; }
    public bool SteamRunning { get; set; } = true;
    public int HelperCount { get; set; }
    public List<int> LivePids { get; } = [];
    public SteamIdentity? Selected { get; set; }
    public string? SelectedAccountName { get; set; }
    public string? RestoredTo { get; private set; }
    /// <summary>How many times RestoreSelection was called, so tests can assert it was NOT.</summary>
    public int RestoreCalls { get; private set; }
    public int? RememberPasswordValue { get; set; }
    public bool ShutdownSucceeds { get; set; } = true;
    public TimeSpan ShutdownDuration { get; set; } = TimeSpan.Zero;
    public List<int> PreviousPids { get; } = [];
    public int StartCount { get; private set; }
    public Exception? ThrowOnSelect { get; set; }

    /// <summary>Replaces the whole write, for tests that drive the real <c>SelectionWriter</c>.</summary>
    public Func<string, SteamSelection>? SelectWith { get; set; }
    public Exception? ThrowOnStart { get; set; }

    /// <summary>Runs right after the selection is written, before Steam is started.</summary>
    public Action? AfterSelect { get; set; }

    /// <summary>Runs right after Steam was started.</summary>
    public Action? AfterStart { get; set; }

    /// <summary>Runs when a shutdown is asked for.</summary>
    public Action? OnShutdown { get; set; }

    /// <summary>Makes reading the active state fail once Steam has been started.</summary>
    public Exception? ThrowOnStateAfterStart { get; set; }

    /// <summary>Makes restoring the previous selection fail.</summary>
    public Exception? ThrowOnRestore { get; set; }

    /// <summary>Readings returned by <see cref="GetActiveState"/>, in order; the last repeats.</summary>
    public List<SteamActiveState> StateScript { get; } = [];

    /// <summary>
    /// When set, <see cref="SelectAccount"/> rewrites the script so the selected
    /// account actually signs in after a short not-signed-in gap — the way real
    /// Steam behaves. Without it the mock keeps reporting the old account, which
    /// correctly produces IdentityMismatch but makes for a poor demo.
    /// </summary>
    public bool SimulateRealisticSwitch { get; set; }

    /// <summary>PID the simulated new client reports after a switch.</summary>
    public int NextProcessId { get; set; } = 9100;

    public void AddAccount(SteamAccountInfo account) => _accounts.Add(account);

    public static SteamAccountInfo Account(
        uint accountId, string name, bool offline = false, bool autoLogin = false,
        DateTimeOffset? lastSeen = null) =>
        new()
        {
            Identity = SteamIdentity.FromAccountId(accountId),
            AccountName = name,
            PersonaName = $"Persona {accountId}",
            AutoLogin = autoLogin,
            RememberPassword = true,
            WantsOfflineMode = offline,
            // The default is an epoch-derived value, deliberately ancient, so
            // offline verification declines unless a test sets a real one.
            LastSeen = lastSeen ?? DateTimeOffset.UnixEpoch.AddSeconds(accountId),
        };

    public SteamInstallInfo GetInstall() => new()
    {
        Found = Installed,
        InstallPath = Installed ? @"C:\MockSteam" : null,
        ExecutablePath = Installed ? @"C:\MockSteam\steam.exe" : null,
        ExecutableExists = Installed && ExecutablePresent,
        BootstrapperVersion = "0.0.0.0",
        ClientBuild = Installed ? ClientBuild : null,
    };

    public bool IsSteamRunning() => SteamRunning;
    public IReadOnlyList<int> GetSteamProcessIds() => LivePids;
    public int GetHelperProcessCount() => HelperCount;

    /// <summary>
    /// When the simulated client started. Null by default, which makes
    /// offline verification decline -- the safe direction, so a test must
    /// opt IN to the verified path rather than getting it by accident.
    /// </summary>
    public DateTimeOffset? SteamStartedAt { get; set; }

    public DateTimeOffset? GetSteamStartedAt() => SteamStartedAt;

    /// <summary>Start times of particular clients; the rest started at <see cref="SteamStartedAt"/>.</summary>
    public Dictionary<int, DateTimeOffset> StartedAtByProcess { get; } = [];

    public DateTimeOffset? GetSteamStartedAt(int processId) =>
        StartedAtByProcess.TryGetValue(processId, out var at) ? at : SteamStartedAt;

    public SteamActiveState GetActiveState()
    {
        if (StartCount > 0 && ThrowOnStateAfterStart is not null) throw ThrowOnStateAfterStart;
        if (StateScript.Count == 0) return new SteamActiveState { Kind = ActiveStateKind.Unknown };
        _scriptIndex++;
        var i = Math.Min(_scriptIndex, StateScript.Count - 1);
        return StateScript[i];
    }

    public uint GetRunningAppId() => RunningAppId;
    /// <summary>
    /// Called before each read, with the 1-based read count, so a test can
    /// make Steam's login record appear PART WAY through a verification --
    /// which is what actually happens, and what a fixture built before the
    /// run starts can never reproduce.
    /// </summary>
    public Action<int>? BeforeRememberedAccountsRead { get; set; }

    private int _rememberedReads;

    public IReadOnlyList<SteamAccountInfo> GetRememberedAccounts()
    {
        BeforeRememberedAccountsRead?.Invoke(++_rememberedReads);
        return _accounts;
    }

    /// <summary>Replaces the whole remembered list, for the hook above.</summary>
    public void ReplaceAccounts(params SteamAccountInfo[] accounts)
    {
        _accounts.Clear();
        _accounts.AddRange(accounts);
    }

    /// <summary>
    /// Settable so a test can reproduce "the list could not be read", which is
    /// a different thing from an empty list.
    /// </summary>
    public string? AccountListError { get; set; }
    public SteamIdentity? GetSelectedAccount() => Selected;

    public SteamSelection SelectAccount(string accountName)
    {
        if (ThrowOnSelect is not null) throw ThrowOnSelect;
        if (SelectWith is not null) return SelectWith(accountName);
        var previous = new SteamSelection
        {
            Captured = true,
            AutoLoginUser = SelectedAccountName,
            RememberPassword = RememberPasswordValue,
        };
        SelectedAccountName = accountName;
        RememberPasswordValue = 1;
        var match = _accounts.FirstOrDefault(a =>
            string.Equals(a.AccountName, accountName, StringComparison.OrdinalIgnoreCase));
        if (match is not null) Selected = match.Identity;

        if (SimulateRealisticSwitch && match is not null)
        {
            // A fresh client appears, nobody is signed in for a moment, then the
            // target signs in -- unless the account starts offline, in which case
            // it never signs in at all, exactly as measured on real Steam.
            var newPid = NextProcessId++;
            LivePids.Clear();
            LivePids.Add(newPid);
            SteamRunning = true;
            _scriptIndex = -1;
            StateScript.Clear();
            StateScript.Add(NotSignedIn(newPid));
            StateScript.Add(NotSignedIn(newPid));
            if (!match.WantsOfflineMode)
                StateScript.Add(SignedIn(match.Identity.AccountId, newPid));
        }
        AfterSelect?.Invoke();
        return previous;
    }

    public void RestoreSelection(SteamSelection previous)
    {
        RestoreCalls++;
        if (ThrowOnRestore is not null) throw ThrowOnRestore;
        if (!previous.Captured) return;   // nothing was captured; nothing to undo
        RestoredTo = previous.AutoLoginUser;
        SelectedAccountName = previous.AutoLoginUser;
        RememberPasswordValue = previous.RememberPassword;
    }

    /// <summary>
    /// How many times a shutdown of the user's Steam was asked for.
    ///
    /// <para>Here so that a test can assert <b>zero</b>. Asserting on
    /// <see cref="SelectedAccountName"/> and <see cref="StartCount"/> only
    /// shows that the registry write and the relaunch did not happen; it says
    /// nothing about whether SAV had already closed the client the user was
    /// using. For a switch that must be refused, "Steam was never shut down"
    /// is the claim that matters, and nothing could make it before this
    /// counter existed.</para>
    /// </summary>
    public int ShutdownCount { get; private set; }

    public Task<SteamShutdownResult> ShutdownAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        ShutdownCount++;
        OnShutdown?.Invoke();
        return Task.FromResult(new SteamShutdownResult
        {
            Stopped = ShutdownSucceeds,
            Waited = ShutdownDuration,
            PreviousProcessIds = PreviousPids,
            Detail = ShutdownSucceeds ? "mock -shutdown" : "mock refused to stop",
        });
    }

    public void StartSteam()
    {
        if (ThrowOnStart is not null) throw ThrowOnStart;
        StartCount++;
        AfterStart?.Invoke();
    }

    // ---- helpers for building scripts -------------------------------------

    public static SteamActiveState SignedIn(uint accountId, int procId) => new()
    {
        Kind = ActiveStateKind.SignedIn,
        Identity = SteamIdentity.FromAccountId(accountId),
        ProcessId = procId,
    };

    public static SteamActiveState NotSignedIn(int procId) => new()
    {
        Kind = ActiveStateKind.NotSignedIn,
        ProcessId = procId,
    };

    public static SteamActiveState NoClient() => new() { Kind = ActiveStateKind.SignedOut, ProcessId = 0 };
}
