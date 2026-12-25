using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text;
using Microsoft.Win32;
using SAV.Core;

namespace SAV.Steam;

/// <summary>
/// The real Steam adapter for Windows, implementing the mechanism verified
/// against Steam client build 1794536281 on 2026-12-06.
///
/// <para><b>Security contract.</b> This type never reads, copies, decrypts or
/// transmits authentication material. It does not open <c>ssfn*</c> files, never
/// reads <c>ConnectCache</c> token values, never touches Steam process memory,
/// and never writes <c>config.vdf</c>. It reads <c>config.vdf</c> only for the
/// <c>Accounts</c> name→SteamID map, and writes only two registry values that
/// select an account.</para>
///
/// <para><b>It does not write <c>loginusers.vdf</c>.</b> Proven live: after a
/// registry-only switch, Steam itself moved the <c>AutoLogin</c> marker to the
/// new account. Writing that file is unnecessary, so the whole
/// file-corruption risk class stays off the normal path.</para>
/// </summary>
public sealed partial class WindowsSteamAdapter : ISteamAdapter
{
    private const string UserKey = @"Software\Valve\Steam";
    private const string ActiveProcessKey = @"Software\Valve\Steam\ActiveProcess";

    private readonly string? _overrideInstallPath;

    public WindowsSteamAdapter(string? overrideInstallPath = null) => _overrideInstallPath = overrideInstallPath;

    // ---------------------------------------------------------------- install

    public SteamInstallInfo GetInstall()
    {
        var path = _overrideInstallPath ?? ReadInstallPath();
        if (string.IsNullOrWhiteSpace(path)) return new SteamInstallInfo { Found = false };

        path = Path.GetFullPath(path);
        var exe = Path.Combine(path, "steam.exe");
        var exists = File.Exists(exe);

        string? bootstrapper = null;
        if (exists)
        {
            try { bootstrapper = FileVersionInfo.GetVersionInfo(exe).FileVersion; }
            catch (IOException) { /* version block unreadable; not fatal */ }
        }

        return new SteamInstallInfo
        {
            Found = true,
            InstallPath = path,
            ExecutablePath = exe,
            ExecutableExists = exists,
            BootstrapperVersion = bootstrapper,
            ClientBuild = ReadClientBuild(path),
        };
    }

    private static string? ReadInstallPath()
    {
        foreach (var (hive, sub) in new[]
                 {
                     (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam"),
                     (RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam"),
                 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var key = root.OpenSubKey(sub);
            if (key?.GetValue("InstallPath") is string s && s.Length > 0) return s;
        }
        using var cu = Registry.CurrentUser.OpenSubKey(UserKey);
        return cu?.GetValue("SteamPath") as string;
    }

    /// <summary>
    /// The real client build, from <c>logs/bootstrap_log.txt</c>. The
    /// <c>steam.exe</c> file version is only the bootstrapper and must not be
    /// used for compatibility decisions.
    /// </summary>
    private static string? ReadClientBuild(string installPath)
    {
        var log = Path.Combine(installPath, "logs", "bootstrap_log.txt");
        if (!File.Exists(log)) return null;
        try
        {
            string? build = null;
            // Read-share: Steam holds this file open.
            using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                var m = InstalledVersionRegex().Match(line);
                if (m.Success) build = m.Groups[1].Value;
            }
            return build;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"installed version (\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex InstalledVersionRegex();

    // ---------------------------------------------------------------- process

    public bool IsSteamRunning() => GetSteamProcessIds().Count > 0;

    public IReadOnlyList<int> GetSteamProcessIds() => SafeProcessIds("steam");

    public int GetHelperProcessCount() => SafeProcessIds("steamwebhelper").Count;

    /// <summary>
    /// The EARLIEST start time among running Steam clients. Earliest, not
    /// latest, because this is used as a lower bound: a login timestamp must
    /// be newer than the process that could have written it, and taking the
    /// latest of several would wrongly reject a genuine login recorded by the
    /// first one.
    /// </summary>
    public DateTimeOffset? GetSteamStartedAt() => StartedAt(onlyProcessId: null);

    /// <inheritdoc />
    public DateTimeOffset? GetSteamStartedAt(int processId) => StartedAt(processId);

    private DateTimeOffset? StartedAt(int? onlyProcessId)
    {
        var expected = GetInstall().ExecutablePath;

        Process[] found;
        try { found = Process.GetProcessesByName("steam"); }
        catch (InvalidOperationException) { return null; }

        var candidates = new List<(string? Path, DateTimeOffset Start)>();
        foreach (var p in found)
        {
            try
            {
                if (onlyProcessId is { } id && p.Id != id) continue;
                candidates.Add((SafeModulePath(p), new DateTimeOffset(p.StartTime)));
            }
            catch (Exception ex) when (ex is InvalidOperationException
                                       or System.ComponentModel.Win32Exception
                                       or NotSupportedException)
            {
                // Exited between enumeration and read, or the start time is
                // not readable. Neither is an error: a missing anchor makes
                // offline verification decline, which is the safe direction.
            }
            finally { p.Dispose(); }
        }

        return EarliestConfirmedClientStart(candidates, expected);
    }

    private static string? SafeModulePath(Process p)
    {
        try { return p.MainModule?.FileName; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
                                   or InvalidOperationException
                                   or NotSupportedException)
        {
            // Readable for a same-user process, which the real client is.
            return null;
        }
    }

    /// <summary>
    /// The earliest start time among processes CONFIRMED to be the installed
    /// Steam client.
    ///
    /// <para><b>Why confirmation is required.</b>
    /// <c>GetProcessesByName("steam")</c> matches on name alone, so a second
    /// install, a hung client, or any unrelated binary called
    /// <c>steam.exe</c> used to count. Each one can only drag the anchor
    /// EARLIER, and an earlier anchor lets older login records through -- the
    /// exact direction that turns a stale record into a false "verified
    /// offline session". A process whose path cannot be read is therefore
    /// dropped rather than trusted, and if nothing can be confirmed the
    /// answer is null, which makes the caller decline.</para>
    ///
    /// <para>Earliest rather than latest among the confirmed ones, because a
    /// login timestamp must be newer than the client that could have written
    /// it, and Steam runs more than one process from the same executable.</para>
    ///
    /// <para><b>Known limit, not fixable here.</b> If the system clock is
    /// moved BACKWARDS before Steam starts, the anchor lands behind records
    /// that really are stale. <c>Process.StartTime</c> is wall-clock and
    /// there is no monotonic alternative that survives a reboot.</para>
    ///
    /// <para>Internal so it can be tested: it is a pure function of its
    /// arguments, while the method above cannot be driven from a test.</para>
    /// </summary>
    internal static DateTimeOffset? EarliestConfirmedClientStart(
        IReadOnlyList<(string? Path, DateTimeOffset Start)> candidates, string? expectedExecutable)
    {
        if (string.IsNullOrWhiteSpace(expectedExecutable)) return null;

        string expectedFull;
        try { expectedFull = Path.GetFullPath(expectedExecutable); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        DateTimeOffset? earliest = null;
        foreach (var (path, start) in candidates)
        {
            if (path is null) continue;

            string full;
            try { full = Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!string.Equals(full, expectedFull, StringComparison.OrdinalIgnoreCase)) continue;
            if (earliest is null || start < earliest) earliest = start;
        }

        return earliest;
    }

    private static List<int> SafeProcessIds(string name)
    {
        var ids = new List<int>();
        Process[] found;
        try { found = Process.GetProcessesByName(name); }
        catch (InvalidOperationException) { return ids; }

        foreach (var p in found)
        {
            try { ids.Add(p.Id); }
            catch (InvalidOperationException) { /* exited between enumeration and read */ }
            finally { p.Dispose(); }
        }
        return ids;
    }

    // ------------------------------------------------------------ active state

    public SteamActiveState GetActiveState()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ActiveProcessKey);
        if (key is null) return new SteamActiveState { Kind = ActiveStateKind.Unknown };

        var activeUser = ToUInt32(key.GetValue("ActiveUser"));
        var procId = (int)ToUInt32(key.GetValue("pid"));

        // ActiveProcess keeps its last values after Steam exits or crashes, so
        // the recorded pid must be a LIVE steam.exe before any reading is
        // trusted. This applies to BOTH branches: a stale non-zero ActiveUser
        // would otherwise report an account as signed in with no Steam running,
        // which is how this was spotted.
        var live = procId != 0 && GetSteamProcessIds().Contains(procId);

        if (!live)
        {
            return new SteamActiveState { Kind = ActiveStateKind.SignedOut, ProcessId = procId };
        }

        if (activeUser == 0)
        {
            return new SteamActiveState { Kind = ActiveStateKind.NotSignedIn, ProcessId = procId };
        }

        return new SteamActiveState
        {
            Kind = ActiveStateKind.SignedIn,
            Identity = SteamIdentity.FromAccountId(activeUser),
            ProcessId = procId,
        };
    }

    public uint GetRunningAppId()
    {
        using var key = Registry.CurrentUser.OpenSubKey(UserKey);
        return key is null ? 0u : ToUInt32(key.GetValue("RunningAppID"));
    }

    private static uint ToUInt32(object? value) => value switch
    {
        int i => i < 0 ? 0u : (uint)i,
        long l => l is < 0 or > uint.MaxValue ? 0u : (uint)l,
        string s => uint.TryParse(s, CultureInfo.InvariantCulture, out var p) ? p : 0u,
        _ => 0u,
    };

    // -------------------------------------------------------------- discovery

    // Set on every GetRememberedAccounts call. Volatile because the UI thread
    // and the status poll timer both read it.
    private volatile string? _accountListError;

    /// <inheritdoc />
    public string? AccountListError => _accountListError;

    public IReadOnlyList<SteamAccountInfo> GetRememberedAccounts()
    {
        var install = GetInstall();
        if (!install.Found)
        {
            _accountListError = "Steam installation not found.";
            return [];
        }

        var loginUsers = Path.Combine(install.InstallPath!, "config", "loginusers.vdf");
        if (!File.Exists(loginUsers))
        {
            _accountListError = "Steam has not written loginusers.vdf yet. Sign in through Steam once.";
            return [];
        }

        // Each failure records WHY. Returning a bare empty list here was
        // indistinguishable from a user with no remembered accounts, so an
        // unreadable file showed an empty, confident, wrong account list.
        VdfNode parsed;
        try { parsed = Vdf.Parse(ReadShared(loginUsers)); }
        catch (FormatException ex)
        {
            // ex.Message carries a line number only, never file content.
            _accountListError = $"Steam's loginusers.vdf could not be parsed ({ex.Message}).";
            return [];
        }
        catch (IOException ex)
        {
            _accountListError = $"Steam's loginusers.vdf could not be read ({ex.GetType().Name}).";
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            _accountListError = "Steam's loginusers.vdf could not be read (access denied).";
            return [];
        }

        // A plain value named "users" holds no accounts and has to say so too,
        // or the list is empty with no reason given.
        var users = parsed.Find("users");
        if (users is null || users.IsLeaf)
        {
            _accountListError = "Steam's loginusers.vdf has no \"users\" section.";
            return [];
        }

        var nameMap = ReadAccountNameMap(install.InstallPath!);
        var result = new List<SteamAccountInfo>();

        foreach (var sid in users.Keys)
        {
            if (!SteamIdentity.TryParseSteamId64(sid, out var identity)) continue;
            var block = users[sid]!;

            var accountName = block.FindValue("AccountName")
                              ?? (nameMap.TryGetValue(sid, out var n) ? n : null);
            if (string.IsNullOrWhiteSpace(accountName)) continue;

            result.Add(new SteamAccountInfo
            {
                Identity = identity,
                AccountName = accountName,
                PersonaName = block.FindValue("PersonaName"),
                AutoLogin = block.FindValue("AutoLogin") == "1" || block.FindValue("MostRecent") == "1",
                RememberPassword = block.FindValue("RememberPassword") == "1",
                WantsOfflineMode = block.FindValue("WantsOfflineMode") == "1",
                LastSeen = ParseUnix(block.FindValue("timestamp") ?? block.FindValue("Timestamp")),
            });
        }

        _accountListError = null;
        return result.OrderByDescending(a => a.LastSeen ?? DateTimeOffset.MinValue).ToList();
    }

    /// <summary>
    /// Reads only the <c>Accounts</c> name→SteamID map out of config.vdf.
    ///
    /// <para>The claim that the rest of the file "is never read" used to be
    /// untrue of the code underneath it. This called <c>ReadShared</c>, which
    /// reads the file to its end: on this machine 63,969 bytes, with the
    /// <c>depots</c> block -- depot decryption keys -- starting 233 bytes
    /// after the Accounts block ends. All of it was pulled into a string and
    /// then mostly ignored. CLAUDE.md's rule is that reading the name map is
    /// allowed and reading values is not, and ignoring a secret you have
    /// already loaded is not the same as not reading it.</para>
    ///
    /// <para>It now streams and stops as soon as the Accounts block closes. The
    /// honest form of that claim is narrower than the one which stood here
    /// before. "Nothing after that block ever enters memory" is not something a
    /// buffered reader can promise, and an audit said so. What is true: SAV
    /// stops reading at the block's closing brace, so whatever reaches memory
    /// past it is bounded by the read buffers -- set explicitly below, and
    /// small, for exactly this reason -- and none of it is parsed, matched or
    /// kept. A precise claim about handling secrets is worth more than an
    /// absolute one, because the absolute one invites nobody to check it.</para>
    ///
    /// <para>Streaming also removed an 8,000-character cap on the segment,
    /// which would have silently dropped account names for anyone with a long
    /// enough list.</para>
    /// </summary>
    private static Dictionary<string, string> ReadAccountNameMap(string installPath)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var configVdf = Path.Combine(installPath, "config", "config.vdf");
        if (!File.Exists(configVdf)) return map;

        try
        {
            using var stream = new FileStream(
                configVdf, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 4096);

            // Not about total memory -- ReadBlock bounds its own walk -- but
            // about the one allocation that happens before any check inside it
            // can run. StreamReader.ReadLine materialises a whole line, and a
            // file with no newline in it is a single line. Same limit as
            // ReadShared, since a file too large to read is also too large to
            // scan. The name map is optional, so an oversized file means an
            // empty map rather than a failure: the accounts themselves come
            // from loginusers.vdf.
            if (stream.Length > MaxSteamFileBytes) return map;

            using var reader = new StreamReader(
                stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024);
            // Depth 2: the Accounts block is a map of entries, each a map
            // of leaves, and nothing in it goes deeper. That number is what
            // stops the read when the file is not shaped the way this code
            // believes -- an independent review showed that one unclosed
            // level inside Accounts makes the block's own closing brace read
            // as an inner one, so the scan runs into the depots block and the
            // trailing closers of a real config.vdf then mark the result
            // complete. Balance alone cannot catch that without reading to
            // the end of the file, which is the one thing this avoids.
            var block = VdfBlocks.ReadBlock(reader, "Accounts", maxDepth: 2);
            foreach (var m in AccountsEntryRegex().Matches(block).Cast<Match>())
                map[m.Groups[2].Value] = m.Groups[1].Value;
        }
        catch (IOException) { /* Steam holds it open; discovery still works from loginusers.vdf */ }
        catch (UnauthorizedAccessException) { /* permissions changed; name map is optional */ }
        return map;
    }

    // One run of white space between two fixed characters, never two in a row.
    // The earlier pattern spelled out the line break as well ("\s*\r?\n\s*"),
    // so when a match failed every split of a long blank run was tried: a
    // damaged file full of empty lines held the window for minutes. ReadBlock
    // has already checked that each brace stands on a line of its own.
    [GeneratedRegex("\"([^\"]+)\"\\s*\\{\\s*\"SteamID\"\\s*\"(\\d+)\"",
        RegexOptions.CultureInvariant)]
    private static partial Regex AccountsEntryRegex();

    public SteamIdentity? GetSelectedAccount()
    {
        var install = GetInstall();
        if (!install.Found) return null;
        var loginUsers = Path.Combine(install.InstallPath!, "config", "loginusers.vdf");
        if (!File.Exists(loginUsers)) return null;

        try
        {
            var users = Vdf.Parse(ReadShared(loginUsers)).Find("users");
            if (users is null) return null;
            foreach (var sid in users.Keys)
            {
                if (users[sid]!.FindValue("AutoLogin") != "1") continue;
                if (SteamIdentity.TryParseSteamId64(sid, out var id)) return id;
            }
        }
        catch (FormatException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        return null;
    }

    /// <summary>
    /// The largest Steam file SAV will read whole. A real
    /// <c>loginusers.vdf</c> runs to a few hundred bytes per account, so this
    /// allows room for roughly a hundred thousand of them.
    ///
    /// <para>SECURITY.md and THREAT_MODEL.md both claimed this file was
    /// "bounded in size" while no bound existed anywhere in the code. Reading
    /// a corrupted or hostile multi-gigabyte file straight into a string is a
    /// real way to take the application down, and threat A4 is specifically
    /// about a malicious or corrupted <c>loginusers.vdf</c>. Writing the bound
    /// was the better of the two ways to make the documents true.</para>
    /// </summary>
    internal const long MaxSteamFileBytes = 32L * 1024 * 1024;

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        // Checked on the open handle rather than by path, so the file cannot be
        // swapped for a larger one between the check and the read.
        if (stream.Length > MaxSteamFileBytes)
        {
            // Sizes only. This message reaches errors.log and the diagnostic
            // report, so it must not carry a byte of the file's content.
            throw new IOException(
                $"Steam file is larger than SAV will read: {stream.Length} bytes, limit {MaxSteamFileBytes}.");
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// A Unix seconds value from a VDF, or null when it is absent or not a
    /// usable date.
    ///
    /// <para><b>The range check is load-bearing.</b> <c>long.TryParse</c>
    /// accepts values that <c>FromUnixTimeSeconds</c> refuses, and it throws
    /// <see cref="ArgumentOutOfRangeException"/> outside roughly year 1 to
    /// 9999. That throw escaped: it happens inside the account loop, which
    /// catches only <c>FormatException</c>, <c>IOException</c> and
    /// <c>UnauthorizedAccessException</c>, and <c>ShellViewModel.Refresh</c>
    /// is called from the constructor. One hand-edited or corrupted
    /// <c>Timestamp</c> in <c>loginusers.vdf</c> therefore stopped SAV
    /// starting, on every launch, naming no file. An unreadable date is
    /// "unknown", which the rest of the code already handles -- it is never a
    /// reason to refuse to start.</para>
    /// </summary>
    private static DateTimeOffset? ParseUnix(string? value)
    {
        if (!long.TryParse(value, CultureInfo.InvariantCulture, out var seconds)) return null;

        // The documented bounds of FromUnixTimeSeconds.
        if (seconds is < -62135596800L or > 253402300799L) return null;

        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    // --------------------------------------------------------------- selection

    private static readonly SelectionWriter Selection = new(() =>
        Registry.CurrentUser.OpenSubKey(UserKey, writable: true) is { } key ? new RegistrySelectionValues(key) : null);

    public SteamSelection SelectAccount(string accountName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountName);
        return Selection.Select(accountName);
    }

    public void RestoreSelection(SteamSelection previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        Selection.Restore(previous);
    }

    // ------------------------------------------------------- lifecycle

    /// <summary>
    /// Graceful shutdown via Steam's own <c>-shutdown</c>, waiting for steam.exe
    /// <b>and every steamwebhelper.exe</b> to exit, then settling briefly.
    /// Never kills a process: that is the TcNo issue #539 failure mode, and
    /// measured shutdown takes only ~4 seconds anyway.
    /// </summary>
    public async Task<SteamShutdownResult> ShutdownAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var install = GetInstall();
        if (!install.Found || !install.ExecutableExists)
            throw new InvalidOperationException("Steam is not installed where expected.");

        var previousPids = GetSteamProcessIds();
        if (previousPids.Count == 0 && GetHelperProcessCount() == 0)
            return new SteamShutdownResult { Stopped = true, Waited = TimeSpan.Zero, Detail = "already stopped" };

        using (var shutdown = Process.Start(new ProcessStartInfo(install.ExecutablePath!, "-shutdown")
               { UseShellExecute = false, CreateNoWindow = true }))
        {
            _ = shutdown; // fire and forget; we wait on process disappearance below
        }

        var started = Environment.TickCount64;
        TimeSpan Waited() => TimeSpan.FromMilliseconds(Environment.TickCount64 - started);

        while (Waited() < timeout)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(700), cancellationToken).ConfigureAwait(false);
            if (!IsSteamRunning() && GetHelperProcessCount() == 0)
            {
                // Let the client service release state before relaunching.
                await Task.Delay(TimeSpan.FromMilliseconds(2500), cancellationToken).ConfigureAwait(false);
                return new SteamShutdownResult
                {
                    Stopped = true, Waited = Waited(), PreviousProcessIds = previousPids, Detail = "-shutdown",
                };
            }
        }

        return new SteamShutdownResult
        {
            Stopped = false,
            Waited = Waited(),
            PreviousProcessIds = previousPids,
            Detail = $"steam={IsSteamRunning()} helpers={GetHelperProcessCount()}",
        };
    }

    public void StartSteam()
    {
        var install = GetInstall();
        if (!install.Found || !install.ExecutableExists)
            throw new InvalidOperationException("Steam is not installed where expected.");

        // Validated absolute path, no shell, no arguments from user input.
        using var p = Process.Start(new ProcessStartInfo(install.ExecutablePath!) { UseShellExecute = false });
        _ = p;
    }
}
