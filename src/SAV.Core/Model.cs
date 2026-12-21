namespace SAV.Core;

/// <summary>
/// What SAV knows about an account that Steam remembers. Non-sensitive metadata
/// only: no password, no token, no Steam Guard material, ever.
/// </summary>
public sealed record SteamAccountInfo
{
    public required SteamIdentity Identity { get; init; }

    /// <summary>Steam login name. Not a secret, but still personal data: never logged in the clear.</summary>
    public required string AccountName { get; init; }

    public string? PersonaName { get; init; }

    /// <summary>Steam's own active-session marker from loginusers.vdf.</summary>
    public bool AutoLogin { get; init; }

    public bool RememberPassword { get; init; }

    /// <summary>
    /// Steam's <c>WantsOfflineMode</c> flag. Critical: such accounts never sign
    /// in to a CM and therefore <b>never populate ActiveUser</b>, so a switch to
    /// one cannot be verified the usual way. Measured on real accounts.
    /// </summary>
    public bool WantsOfflineMode { get; init; }

    public DateTimeOffset? LastSeen { get; init; }
}

/// <summary>Account status as shown in the UI. Deliberately conservative.</summary>
public enum AccountStatus
{
    /// <summary>Not determined.</summary>
    Unknown = 0,
    /// <summary>Verified as the currently signed-in account.</summary>
    Active,
    /// <summary>Steam lists it as remembered. This is <b>not</b> a promise of a valid session.</summary>
    PreviouslyRemembered,
    /// <summary>Reserved for when a valid session can actually be confirmed in advance. Not currently assignable.</summary>
    Ready,
    /// <summary>Steam asked for authentication.</summary>
    AuthenticationRequired,
    Switching,
    Error,
    Archived,
}

/// <summary>
/// The result of a switch attempt. There is deliberately no bare "Success":
/// callers must look at <see cref="SwitchReport.VerifiedActive"/>.
/// </summary>
public enum SwitchOutcome
{
    Unknown = 0,
    /// <summary>Preflight refused; nothing was changed.</summary>
    Failed,
    /// <summary>The target was already active.</summary>
    NoChangeNeeded,
    /// <summary>Computed but not executed.</summary>
    DryRunOk,
    /// <summary>Verified: the requested account is signed in and active.</summary>
    Completed,
    /// <summary>
    /// Steam selected the target but no signed-in session exists, so the switch is
    /// UNVERIFIED. Normal for an account that starts in offline mode.
    /// </summary>
    SwitchedNotSignedIn,
    /// <summary>Steam is asking for authentication. SAV never handles credentials.</summary>
    AuthenticationRequired,
    /// <summary>
    /// Intermediate: the target starts offline and no session appeared. The
    /// coordinator consults the selection marker and usually resolves this to
    /// <see cref="SwitchedNotSignedIn"/>.
    /// </summary>
    OfflineNoSession,
    /// <summary>
    /// The target starts in offline mode and Steam signed it in offline:
    /// verified, by evidence Steam wrote itself, but NOT an online session.
    ///
    /// <para><b>Why this is verified while the selection marker is not.</b>
    /// <c>AutoLoginUser</c> is what SAV itself wrote moments earlier, so
    /// reading it back proves only that SAV can read its own write --
    /// circular, which is why the coordinator refuses to promote it. The
    /// evidence here is the account's <c>Timestamp</c> in
    /// <c>loginusers.vdf</c>, which STEAM writes on completing a login, and
    /// it counts only when newer than the start time of the Steam process
    /// now running. A leftover value from an earlier session is therefore
    /// rejected rather than mistaken for a fresh sign-in.</para>
    ///
    /// <para>Deliberately distinct from <see cref="Completed"/>: there is no
    /// online session, so anything needing the network is unavailable. Also
    /// distinct from <see cref="AuthenticationRequired"/> -- nothing is
    /// wrong, the user chose offline mode -- and from
    /// <see cref="SwitchedNotSignedIn"/>, which means SAV could not tell who
    /// is active at all.</para>
    /// </summary>
    OfflineSessionVerified,

    /// <summary>A different account became active.</summary>
    IdentityMismatch,
    /// <summary>Could not determine the active account within the timeout.</summary>
    Unverified,
    /// <summary>Steam never came back up — the TcNo issue #539 shape.</summary>
    SteamDidNotStart,
    Cancelled,
    TimedOut,
    AdapterError,
}

/// <summary>States of the switching state machine, in order.</summary>
public enum SwitchStage
{
    Idle = 0,
    Preflight,
    CheckingActiveGames,
    PreparingSwitch,
    ClosingSteam,
    WaitingForSteamExit,
    SelectingAccount,
    StartingSteam,
    VerifyingActiveAccount,
    AuthenticationRequired,
    Completed,
    Failed,
    Recovering,
    Cancelled,
}

/// <summary>One polled observation during verification, kept for diagnostics.</summary>
public sealed record VerificationObservation(
    TimeSpan Elapsed,
    uint ActiveAccountId,
    int ProcessId,
    bool SteamRunning,
    bool TrustedReading);

/// <summary>What became of the previous account selection when a switch did not finish.</summary>
public enum SelectionRollback
{
    /// <summary>The selection still is what it was, or Steam was already running with the new one.</summary>
    NotNeeded = 0,
    /// <summary>The previous selection was written back.</summary>
    Restored,
    /// <summary>It could not be written back, or that could not be confirmed: Steam may point at the target.</summary>
    Failed,
}

public sealed record SwitchReport
{
    public required SwitchOutcome Outcome { get; init; }
    public required SwitchStage Stage { get; init; }
    public required string Reason { get; init; }

    /// <summary>
    /// True only when the requested account was positively identified as active.
    /// Never inferred from the absence of an error.
    /// </summary>
    /// <summary>
    /// When Steam recorded the offline sign-in this report rests on, for
    /// <see cref="SwitchOutcome.OfflineSessionVerified"/> only.
    ///
    /// <para>The verifier produced this from the start, with a comment saying
    /// it was "kept so the report can say what the verdict rests on rather
    /// than asking the user to take it on faith" -- and then nothing carried
    /// it anywhere. It is on the report and in the diagnostic now, so the
    /// comment is true.</para>
    /// </summary>
    public DateTimeOffset? OfflineSignInAt { get; init; }

    public bool VerifiedActive => Outcome == SwitchOutcome.Completed;

    /// <summary>
    /// Steam signed the requested account in, offline, and SAV has Steam's own
    /// evidence of it.
    ///
    /// <para><b>Deliberately NOT folded into
    /// <see cref="VerifiedActive"/>.</b> That property means "verified signed
    /// in and active online" and is checked in that sense throughout; widening
    /// it would make an offline session indistinguishable from an online one
    /// for every caller at once, which is the "one value answering two
    /// questions" trap. An offline session is a real, confirmed switch, and it
    /// is also a session with no network -- both facts matter, so they get a
    /// property each.</para>
    /// </summary>
    public bool VerifiedOfflineSession => Outcome == SwitchOutcome.OfflineSessionVerified;

    /// <summary>
    /// The switch reached the account the user asked for, online or offline.
    /// What the interface should use to decide between "this worked" and "we
    /// could not tell".
    /// </summary>
    public bool ReachedTarget => VerifiedActive || VerifiedOfflineSession;

    /// <summary>
    /// Whether Steam was started during this attempt. After that point SAV no
    /// longer writes the selection back, whatever happens.
    /// </summary>
    public bool SteamWasStarted { get; init; }

    public SelectionRollback Rollback { get; init; }

    public SteamIdentity? Target { get; init; }
    public bool TargetWantsOfflineMode { get; init; }
    public IReadOnlyList<SwitchStage> Stages { get; init; } = [];
    public IReadOnlyList<string> Log { get; init; } = [];
    public IReadOnlyList<VerificationObservation> Observations { get; init; } = [];
    public string? BackupPath { get; init; }
    public bool DryRun { get; init; }
}

public sealed record PreflightResult
{
    public required bool CanSwitch { get; init; }
    public IReadOnlyList<string> Blockers { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public SteamIdentity? Resolved { get; init; }

    /// <summary>
    /// The account name exactly as Steam spells it. Preflight matches
    /// case-insensitively, so writing the caller's casing would mean the
    /// verified identity and the written registry value came from different
    /// sources.
    /// </summary>
    public string? ResolvedAccountName { get; init; }
    public bool TargetAlreadyActive { get; init; }
    public bool TargetWantsOfflineMode { get; init; }
}

public sealed record SteamInstallInfo
{
    public required bool Found { get; init; }
    public string? InstallPath { get; init; }
    public string? ExecutablePath { get; init; }
    public bool ExecutableExists { get; init; }
    /// <summary>Version of steam.exe. This is only the <b>bootstrapper</b>; do not use it for compatibility checks.</summary>
    public string? BootstrapperVersion { get; init; }
    /// <summary>The real client build, read from bootstrap_log.txt. Use this for compatibility checks.</summary>
    public string? ClientBuild { get; init; }
}

/// <summary>The live signed-in state, as reported by <c>ActiveProcess</c>.</summary>
public sealed record SteamActiveState
{
    public required ActiveStateKind Kind { get; init; }
    public SteamIdentity? Identity { get; init; }
    public int ProcessId { get; init; }
}

public enum ActiveStateKind
{
    Unknown = 0,
    /// <summary>An account is signed in.</summary>
    SignedIn,
    /// <summary>A live Steam client is running with nobody signed in — the account picker.</summary>
    NotSignedIn,
    /// <summary>No live client.</summary>
    SignedOut,
}
