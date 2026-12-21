namespace SAV.Core;

/// <summary>
/// Everything SAV needs from Steam, behind one seam so the adapter can be
/// replaced when the Steam client changes, and so the engine can be tested
/// without a real Steam installation.
/// </summary>
/// <remarks>
/// Implementations must honour the project's security contract: never read,
/// copy, decrypt or transmit authentication material (<c>ssfn*</c> files,
/// <c>ConnectCache</c> token values, Steam process memory), and never write
/// <c>config.vdf</c>.
/// </remarks>
public interface ISteamAdapter
{
    SteamInstallInfo GetInstall();

    bool IsSteamRunning();

    /// <summary>PIDs of live <c>steam.exe</c> processes.</summary>
    IReadOnlyList<int> GetSteamProcessIds();

    /// <summary>Count of live helper processes (<c>steamwebhelper.exe</c>).</summary>
    int GetHelperProcessCount();

    /// <summary>Who is signed in right now.</summary>
    SteamActiveState GetActiveState();

    /// <summary>
    /// AppID of a running game, or 0. A non-zero value must block a switch: SAV
    /// never interrupts a running game.
    /// </summary>
    uint GetRunningAppId();

    /// <summary>Remembered accounts, from non-sensitive metadata only.</summary>
    IReadOnlyList<SteamAccountInfo> GetRememberedAccounts();

    /// <summary>
    /// Why the last <see cref="GetRememberedAccounts"/> call could not read
    /// Steam's list, or null when it read it successfully.
    ///
    /// Without this, an empty list meant two completely different things —
    /// "this user has nothing remembered" and "the file could not be read" —
    /// and the interface showed the reassuring one. Implementations must keep
    /// the reason free of account names and identifiers: it is displayed and
    /// may be written to the error log.
    /// </summary>
    string? AccountListError { get; }

    /// <summary>
    /// Which account Steam currently has <i>selected</i>, from the marker Steam
    /// maintains itself. Works for offline-mode accounts, which never populate
    /// the active state. Weaker evidence than <see cref="GetActiveState"/>: it
    /// means "last selected", not "currently signed in".
    /// </summary>
    SteamIdentity? GetSelectedAccount();

    /// <summary>
    /// When the Steam client now running was started, or null if none is.
    ///
    /// <para>The anchor for offline verification: a login timestamp means
    /// "this session signed in" only if it is newer than the process that
    /// would have written it. Operating-system process metadata only --
    /// nothing is read out of Steam's memory.</para>
    /// </summary>
    DateTimeOffset? GetSteamStartedAt();

    /// <summary>
    /// When the Steam client with this process id was started, or null if it
    /// is not a running Steam client or cannot be asked.
    /// </summary>
    DateTimeOffset? GetSteamStartedAt(int processId);

    /// <summary>
    /// Points Steam at <paramref name="accountName"/> for its next start, and
    /// returns the previous state so it can be restored exactly on failure.
    ///
    /// <para>If the change was begun and not finished, throws
    /// <see cref="SelectionWriteException"/>, which says what became of it. Any
    /// other exception means nothing was written.</para>
    /// </summary>
    SteamSelection SelectAccount(string accountName);

    /// <summary>
    /// Restores a previous selection exactly, including whether the values were
    /// present at all. Restoring a selection that was never captured would be
    /// worse than doing nothing. Throws when the selection could not be
    /// written back, so a caller never reports a restore that did not happen.
    /// </summary>
    void RestoreSelection(SteamSelection previous);

    /// <summary>
    /// Asks Steam to shut down <b>gracefully</b> and waits for steam.exe and all
    /// helpers to exit. Implementations must not kill processes: that is the
    /// TcNo issue #539 failure mode.
    /// </summary>
    Task<SteamShutdownResult> ShutdownAsync(TimeSpan timeout, CancellationToken cancellationToken);

    void StartSteam();
}

/// <summary>
/// The account-selection state, captured before SAV changes it.
///
/// <c>RememberPassword</c> is included because SAV sets it: a user who had
/// deliberately told Steam NOT to remember their session would otherwise have
/// that preference silently and permanently flipped.
/// </summary>
public sealed record SteamSelection
{
    /// <summary>True when the values were read successfully and can be restored.</summary>
    public bool Captured { get; init; }
    public string? AutoLoginUser { get; init; }
    /// <summary>Null when the value was absent, so restoring removes it again.</summary>
    public int? RememberPassword { get; init; }

    public static SteamSelection NotCaptured => new() { Captured = false };
}

/// <summary>
/// Writing the selection failed part-way. The adapter has already tried to put
/// the previous one back, and <see cref="Rollback"/> says how that went: a
/// failure in there used to be swallowed, and the switch then reported the
/// selection as unchanged when it was not.
/// </summary>
public sealed class SelectionWriteException(SelectionRollback rollback, Exception cause)
    : Exception("The account selection could not be written.", cause)
{
    public SelectionRollback Rollback { get; } = rollback;
}

public sealed record SteamShutdownResult
{
    public required bool Stopped { get; init; }
    public required TimeSpan Waited { get; init; }
    public IReadOnlyList<int> PreviousProcessIds { get; init; } = [];
    public string? Detail { get; init; }
}
