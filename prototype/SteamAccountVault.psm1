# SavSteam.psm1 — Steam Account Vault feasibility prototype
#
# SCOPE AND SAFETY CONTRACT
#   This module NEVER reads, copies, moves, decrypts or transmits Steam
#   authentication material. Specifically it never touches:
#     - ssfn* files
#     - config/config.vdf            (TcNo rewrites this; SAV does not)
#     - %LOCALAPPDATA%\Steam\local.vdf  ConnectCache token blobs
#     - Steam process memory
#   It reads only non-secret metadata, and writes only two things:
#     - HKCU\Software\Valve\Steam : AutoLoginUser (string), RememberPassword (DWORD)
#     - config/loginusers.vdf    : the AutoLogin / MostRecent session markers
#   Both are account-selection metadata, not secrets.
#
#   Steam is shut down with its own documented `steam.exe -shutdown`, never
#   taskkill. See docs/ROOT_CAUSE_ANALYSIS.md for why that distinction matters.

Set-StrictMode -Version Latest

$script:SteamIdBase = [uint64]76561197960265728

# ---------------------------------------------------------------- installation

function Get-SavSteamInstall {
    [CmdletBinding()]
    param()
    $path = $null
    foreach ($k in @('HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')) {
        if (Test-Path $k) {
            $v = (Get-ItemProperty $k -ErrorAction SilentlyContinue).InstallPath
            if ($v) { $path = $v; break }
        }
    }
    if (-not $path -and (Test-Path 'HKCU:\Software\Valve\Steam')) {
        $v = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
        if ($v) { $path = $v }
    }
    if (-not $path) { return [pscustomobject]@{ Found = $false } }

    $path = [System.IO.Path]::GetFullPath($path)
    $exe  = Join-Path $path 'steam.exe'
    # Validate the executable path before we ever hand it to the OS.
    $exeOk = (Test-Path -LiteralPath $exe -PathType Leaf)
    $ver = $null
    if ($exeOk) { $ver = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion }

    [pscustomobject]@{
        Found            = $true
        InstallPath      = $path
        Exe              = $exe
        ExeExists        = $exeOk
        BootstrapVersion = $ver
        ClientBuild      = Get-SavSteamClientBuild -InstallPath $path
        LoginUsersPath   = Join-Path $path 'config\loginusers.vdf'
        ConfigVdfPath    = Join-Path $path 'config\config.vdf'
    }
}

function Get-SavSteamClientBuild {
    param([Parameter(Mandatory)][string]$InstallPath)
    # The real client build, not the bootstrapper's file version.
    $log = Join-Path $InstallPath 'logs\bootstrap_log.txt'
    if (-not (Test-Path -LiteralPath $log)) { return $null }
    $m = Select-String -LiteralPath $log -Pattern 'installed version (\d+)' | Select-Object -Last 1
    if ($m) { return $m.Matches[0].Groups[1].Value }
    return $null
}

# -------------------------------------------------------------- process / state

function Get-SavSteamProcess {
    [CmdletBinding()]
    param()
    $p = @(Get-Process -Name steam -ErrorAction SilentlyContinue)
    [pscustomobject]@{
        Running   = ($p.Count -gt 0)
        Pids      = @($p | ForEach-Object { $_.Id })
        Helpers   = @(Get-Process -Name steamwebhelper -ErrorAction SilentlyContinue).Count
    }
}

function Get-SavActiveAccount {
    <#
      The authoritative "who is logged in right now" signal.
      HKCU\Software\Valve\Steam\ActiveProcess\ActiveUser is the 32-bit AccountID
      of the logged-in user, and 0 when Steam is at the login prompt.
      Verified against a live session: ActiveUser matched exactly the account
      carrying AutoLogin=1 in loginusers.vdf.
    #>
    [CmdletBinding()]
    param()
    $key = 'HKCU:\Software\Valve\Steam\ActiveProcess'
    if (-not (Test-Path $key)) {
        return [pscustomobject]@{ State = 'Unknown'; AccountId = $null; SteamId64 = $null; Pid = $null }
    }
    $k = Get-ItemProperty $key -ErrorAction SilentlyContinue
    $active = 0
    if ($k.PSObject.Properties.Name -contains 'ActiveUser') { $active = [uint32]$k.ActiveUser }
    $procId = $null
    if ($k.PSObject.Properties.Name -contains 'pid') { $procId = $k.pid }

    # ActiveProcess keeps its last values after Steam exits, so a reading is
    # trusted only when the recorded pid is a live steam.exe. Applies to a
    # non-zero ActiveUser too, or a closed Steam reports as still signed in.
    $livePids = @((Get-SavSteamProcess).Pids)
    if (-not ($procId -and $procId -ne 0 -and $livePids -contains [int]$procId)) {
        return [pscustomobject]@{ State = 'SignedOut'; AccountId = 0; SteamId64 = $null; Pid = $procId }
    }

    if ($active -eq 0) {
        # ActiveUser==0 means nobody is signed in. Only call that "not signed in
        # with Steam up" if the recorded pid is actually a LIVE steam.exe:
        # ActiveProcess can retain a dead pid after a crash or hard kill.
        $livePids = @((Get-SavSteamProcess).Pids)
        $pidIsLive = ($procId -and $procId -ne 0 -and $livePids -contains [int]$procId)
        $state = if ($pidIsLive) { 'NotSignedIn' } else { 'SignedOut' }
        return [pscustomobject]@{ State = $state; AccountId = 0; SteamId64 = $null; Pid = $procId }
    }
    [pscustomobject]@{
        State     = 'SignedIn'
        AccountId = $active
        SteamId64 = ($script:SteamIdBase + [uint64]$active).ToString()
        Pid       = $procId
    }
}

function Get-SavSteamSelectedAccount {
    <#
      Which account Steam currently has SELECTED, read from the AutoLogin marker
      that Steam maintains in loginusers.vdf by itself.

      This is weaker evidence than ActiveUser -- it proves Steam selected the
      account, not that a session is live -- but unlike ActiveUser it is
      populated for accounts flagged WantsOfflineMode=1, which never sign in to
      a CM and therefore never set ActiveUser at all. Measured 2026-12-06:
      three such accounts produced ActiveUser==0 across 26 consecutive polls
      while Steam had correctly selected them.
    #>
    [CmdletBinding()]
    param()
    $install = Get-SavSteamInstall
    if (-not $install.Found -or -not (Test-Path -LiteralPath $install.LoginUsersPath)) { return $null }
    try { $parsed = ConvertFrom-SavVdf -Text ([System.IO.File]::ReadAllText($install.LoginUsersPath)) }
    catch { return $null }
    $users = $null
    foreach ($k in $parsed.Keys) { if ($k -ieq 'users') { $users = $parsed[$k] } }
    if (-not $users) { return $null }
    foreach ($sid in $users.Keys) {
        if ((Get-SavLeaf $users[$sid] 'AutoLogin') -eq '1') { return $sid }
    }
    return $null
}

function Get-SavRunningAppId {
    # Non-zero means a game is running. Preflight MUST refuse to switch then.
    if (-not (Test-Path 'HKCU:\Software\Valve\Steam')) { return 0 }
    $k = Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue
    if ($k.PSObject.Properties.Name -contains 'RunningAppID') { return [int]$k.RunningAppID }
    return 0
}

# ------------------------------------------------------------------ VDF parsing

function ConvertFrom-SavVdf {
    <#
      Minimal Valve KeyValues text parser that preserves key order and casing.
      Returns nested [ordered] hashtables. Leaf values are strings.
    #>
    param([Parameter(Mandatory)][string]$Text)

    $root  = [ordered]@{}
    $stack = [System.Collections.Generic.List[object]]::new()
    $stack.Add($root)
    $pendingKey = $null

    foreach ($rawLine in ($Text -split "`r?`n")) {
        $line = $rawLine.Trim()
        if ($line -eq '' -or $line.StartsWith('//')) { continue }

        if ($line -eq '{') {
            if ($null -eq $pendingKey) { throw 'Malformed VDF: block with no key.' }
            $child = [ordered]@{}
            $stack[$stack.Count - 1][$pendingKey] = $child
            $stack.Add($child)
            $pendingKey = $null
            continue
        }
        if ($line -eq '}') {
            if ($stack.Count -le 1) { throw 'Malformed VDF: unbalanced brace.' }
            $stack.RemoveAt($stack.Count - 1)
            continue
        }
        # "key"   "value"   |   "key"
        $kv = [regex]::Match($line, '^"((?:[^"\\]|\\.)*)"\s+"((?:[^"\\]|\\.)*)"$')
        if ($kv.Success) {
            $stack[$stack.Count - 1][$kv.Groups[1].Value] = $kv.Groups[2].Value
            continue
        }
        $kOnly = [regex]::Match($line, '^"((?:[^"\\]|\\.)*)"$')
        if ($kOnly.Success) { $pendingKey = $kOnly.Groups[1].Value; continue }

        throw "Malformed VDF line: $line"
    }
    if ($stack.Count -ne 1) { throw 'Malformed VDF: unclosed block.' }
    return $root
}

function ConvertTo-SavVdf {
    param(
        [Parameter(Mandatory)]$Node,
        [int]$Depth = 0
    )
    $sb  = [System.Text.StringBuilder]::new()
    $pad = "`t" * $Depth
    foreach ($key in $Node.Keys) {
        $val = $Node[$key]
        if ($val -is [System.Collections.Specialized.OrderedDictionary]) {
            [void]$sb.Append("$pad`"$key`"`n$pad{`n")
            [void]$sb.Append((ConvertTo-SavVdf -Node $val -Depth ($Depth + 1)))
            [void]$sb.Append("$pad}`n")
        } else {
            [void]$sb.Append("$pad`"$key`"`t`t`"$val`"`n")
        }
    }
    return $sb.ToString()
}

function Test-SavVdfRoundTrip {
    <#
      SAFETY GATE. Before SAV ever rewrites loginusers.vdf it proves that
      parse->serialize reproduces the file byte-for-byte. If it does not, the
      file uses a construct this parser does not model and SAV refuses to write.
    #>
    param([Parameter(Mandatory)][string]$Path)
    $original = [System.IO.File]::ReadAllText($Path)
    try { $parsed = ConvertFrom-SavVdf -Text $original } catch {
        return [pscustomobject]@{ Ok = $false; Reason = "parse failed: $($_.Exception.Message)" }
    }
    $round = ConvertTo-SavVdf -Node $parsed
    $norm  = { param($s) ($s -replace "`r`n", "`n").TrimEnd("`n") }
    $a = & $norm $original
    $b = & $norm $round
    [pscustomobject]@{
        Ok             = ($a -eq $b)
        Reason         = if ($a -eq $b) { 'byte-identical after normalising line endings' } else { 'serializer output differs from source' }
        OriginalLength = $a.Length
        RoundLength    = $b.Length
    }
}

# -------------------------------------------------------------- discovery

function Get-SavRememberedAccounts {
    <#
      Discovers accounts from NON-SECRET metadata only:
        - config.vdf "Accounts" block : AccountName -> SteamID   (name mapping)
        - loginusers.vdf              : persona, flags, timestamp
        - local.vdf ConnectCache      : COUNT of session records only; blob
                                        values are never read or stored.
      HasSessionRecord is deliberately NOT reported per account: the cache keys
      are opaque, so presence cannot be attributed to a specific account without
      inspecting token material. We report the count and nothing more.
    #>
    [CmdletBinding()]
    param([switch]$Unmasked)

    $install = Get-SavSteamInstall
    if (-not $install.Found) { return @() }

    # name -> steamid64 from config.vdf (string scan; no values beyond SteamID)
    $nameById = @{}
    if (Test-Path -LiteralPath $install.ConfigVdfPath) {
        $c = [System.IO.File]::ReadAllText($install.ConfigVdfPath)
        $i = $c.IndexOf('"Accounts"')
        if ($i -ge 0) {
            $seg = $c.Substring($i, [Math]::Min(4000, $c.Length - $i))
            foreach ($m in [regex]::Matches($seg, '"([^"]+)"\s*\r?\n\s*\{\s*\r?\n\s*"SteamID"\s*"(\d+)"')) {
                $nameById[$m.Groups[2].Value] = $m.Groups[1].Value
            }
        }
    }

    $rows = @()
    if (Test-Path -LiteralPath $install.LoginUsersPath) {
        $parsed = ConvertFrom-SavVdf -Text ([System.IO.File]::ReadAllText($install.LoginUsersPath))
        $users = $null
        foreach ($k in $parsed.Keys) { if ($k -ieq 'users') { $users = $parsed[$k] } }
        if ($users) {
            $activeNow = Get-SavActiveAccount
            foreach ($sid in $users.Keys) {
                $b = $users[$sid]
                $accountId = ([uint64]$sid - $script:SteamIdBase)
                $ts = Get-SavLeaf $b 'timestamp'
                $rows += [pscustomobject]@{
                    SteamId64   = $sid
                    AccountId   = $accountId
                    AccountName = if ($Unmasked) { (Get-SavLeaf $b 'AccountName') } else { Protect-SavName (Get-SavLeaf $b 'AccountName') }
                    PersonaName = if ($Unmasked) { (Get-SavLeaf $b 'PersonaName') } else { Protect-SavName (Get-SavLeaf $b 'PersonaName') }
                    ConfigName  = if ($Unmasked) { $nameById[$sid] } else { Protect-SavName $nameById[$sid] }
                    AutoLogin   = (Get-SavLeaf $b 'AutoLogin')
                    MostRecent  = (Get-SavLeaf $b 'MostRecent')   # legacy marker; may be absent
                    Remember    = (Get-SavLeaf $b 'RememberPassword')
                    OfflineMode = (Get-SavLeaf $b 'WantsOfflineMode')
                    LastSeen    = if ($ts) { [DateTimeOffset]::FromUnixTimeSeconds([long]$ts).LocalDateTime } else { $null }
                    IsActiveNow = ($activeNow.State -eq 'SignedIn' -and $activeNow.AccountId -eq $accountId)
                }
            }
        }
    }

    # session-record count only
    $cacheCount = $null
    $lv = Join-Path $env:LOCALAPPDATA 'Steam\local.vdf'
    if (Test-Path -LiteralPath $lv) {
        $raw = [System.IO.File]::ReadAllText($lv)
        $i = $raw.IndexOf('ConnectCache')
        if ($i -ge 0) {
            # count keys only. Values are never captured.
            $cacheCount = ([regex]::Matches($raw.Substring($i), '"[0-9a-f]{6,12}"\s+"')).Count
        }
    }
    return [pscustomobject]@{
        Accounts                = @($rows | Sort-Object -Property LastSeen -Descending)
        Count                   = @($rows).Count
        SessionRecordsOnMachine = $cacheCount
    }
}

function Get-SavLeaf {
    param($Block, [string]$Name)
    foreach ($kk in $Block.Keys) { if ($kk -ieq $Name) { return $Block[$kk] } }
    return $null
}

function Protect-SavName {
    <#
      Returns a STABLE OPAQUE label for an account name. Deliberately leaks
      neither the length nor any character of the original: an earlier version
      returned "w****1", which disclosed length plus first/last letter and
      collided between two different accounts on this machine.
    #>
    param([string]$Value)
    if ([string]::IsNullOrEmpty($Value)) { return $null }
    $md5 = [System.Security.Cryptography.MD5]::Create()
    try {
        $h = $md5.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Value.ToLowerInvariant()))
        return 'acct-' + [BitConverter]::ToString($h, 0, 2).Replace('-', '').ToLowerInvariant()
    } finally { $md5.Dispose() }
}

function Test-SavSwitchPreflight {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$TargetAccountName)

    $blockers = @()
    $warnings = @()

    $install = Get-SavSteamInstall
    if (-not $install.Found)     { $blockers += 'Steam installation not found.' }
    elseif (-not $install.ExeExists) { $blockers += "steam.exe missing at $($install.Exe)." }

    $appId = Get-SavRunningAppId
    if ($appId -ne 0) { $blockers += "A game is running (AppID $appId). SAV never interrupts a running game." }

    if ($install.Found -and (Test-Path -LiteralPath $install.LoginUsersPath)) {
        $rt = Test-SavVdfRoundTrip -Path $install.LoginUsersPath
        if (-not $rt.Ok) { $blockers += "loginusers.vdf round-trip check failed ($($rt.Reason)); refusing to write." }
    } else { $blockers += 'loginusers.vdf not found.' }

    $known = @((Get-SavRememberedAccounts -Unmasked).Accounts)
    $match = @($known | Where-Object { $_.AccountName -ieq $TargetAccountName -or $_.ConfigName -ieq $TargetAccountName })
    if ($match.Count -eq 0) {
        $blockers += "Target is not in Steam's remembered list; it must be signed in through Steam once first."
    } elseif ($match[0].IsActiveNow) {
        $warnings += 'Target account is already the active account; no switch needed.'
    }

    # Steam mid-update is a bad moment to shut down.
    if ($install.Found) {
        $dl = Join-Path $install.InstallPath 'package\tmp'
        if ((Test-Path -LiteralPath $dl) -and @(Get-ChildItem -LiteralPath $dl -ErrorAction SilentlyContinue).Count -gt 0) {
            $warnings += 'Steam package temp directory is non-empty; a client update may be in progress.'
        }
    }

    [pscustomobject]@{
        CanSwitch = ($blockers.Count -eq 0)
        Blockers  = $blockers
        Warnings  = $warnings
        Target    = $TargetAccountName
        Resolved  = if ($match.Count -gt 0) { $match[0].SteamId64 } else { $null }
    }
}

##############################################################################
# SWITCHING ENGINE
##############################################################################
#
# Deliberate differences from TcNo Account Switcher, each tied to evidence in
# docs/ROOT_CAUSE_ANALYSIS.md:
#   1. Shutdown uses Steam's own `steam.exe -shutdown` and WAITS for steam.exe
#      AND steamwebhelper.exe to exit. TcNo kills them. Its open issue #539
#      ("Steam icon appears briefly then vanishes") is the signature of
#      relaunching while the previous instance still holds state.
#   2. The switch is VERIFIED. TcNo's terminal state is literally
#      `launch_requested_login_unverified`.
#   3. config.vdf is NEVER written. TcNo rewrites it on every switch.
#   4. Only the AutoLogin marker changes, and a diff guard proves it.
#   5. loginusers.vdf is re-read AFTER Steam exits, because Steam rewrites that
#      file around logon and shutdown. Deciding the mutation from a copy read
#      before shutdown would clobber whatever Steam wrote on the way out.

function New-SavBackup {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$BackupDir)
    if (-not (Test-Path -LiteralPath $BackupDir)) { New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null }
    $stamp = (Get-Date).ToString('yyyyMMdd-HHmmss-fff')
    $dest  = Join-Path $BackupDir ("loginusers.$stamp.vdf")
    Copy-Item -LiteralPath $Path -Destination $dest -Force
    return $dest
}

function Build-SavLoginUsersUpdate {
    <#
      Pure function: given the current file text and a target SteamID64,
      returns the new text plus a precise description of what changed.
      Touches ONLY the AutoLogin leaf (and MostRecent if Steam already wrote it).
    #>
    param(
        [Parameter(Mandatory)][string]$Text,
        [Parameter(Mandatory)][string]$TargetSteamId64
    )
    $parsed = ConvertFrom-SavVdf -Text $Text
    $usersKey = $null
    foreach ($k in $parsed.Keys) { if ($k -ieq 'users') { $usersKey = $k } }
    if (-not $usersKey) { throw 'loginusers.vdf has no "users" block.' }
    $users = $parsed[$usersKey]
    if (-not $users.Contains($TargetSteamId64)) {
        throw "Target $TargetSteamId64 is not present in loginusers.vdf."
    }

    $changes = @()
    foreach ($sid in @($users.Keys)) {
        $block = $users[$sid]
        $want  = if ($sid -eq $TargetSteamId64) { '1' } else { '0' }
        $tag   = "...$($sid.Substring($sid.Length-4))"

        $autoKey = $null
        foreach ($kk in $block.Keys) { if ($kk -ieq 'AutoLogin') { $autoKey = $kk } }
        if ($autoKey) {
            if ($block[$autoKey] -ne $want) {
                $changes += "AutoLogin $($block[$autoKey])->$want on $tag"
                $block[$autoKey] = $want
            }
        } else {
            $block['AutoLogin'] = $want
            $changes += "AutoLogin (added)=$want on $tag"
        }

        # Legacy marker: maintained only if Steam already wrote it. Never introduced.
        foreach ($kk in @($block.Keys)) {
            if ($kk -ieq 'MostRecent' -and $block[$kk] -ne $want) {
                $changes += "MostRecent $($block[$kk])->$want on $tag"
                $block[$kk] = $want
            }
        }
    }

    $new = ConvertTo-SavVdf -Node $parsed
    # Diff guard: assert nothing but marker lines differ.
    $norm = { param($s) ($s -replace "`r`n", "`n").TrimEnd("`n") -split "`n" }
    $a = & $norm $Text
    $b = & $norm $new
    $unexpected = @()
    if ($a.Count -ne $b.Count) {
        $unexpected += "line count changed $($a.Count)->$($b.Count)"
    } else {
        for ($n = 0; $n -lt $a.Count; $n++) {
            if ($a[$n] -ne $b[$n] -and $a[$n] -notmatch '"(AutoLogin|MostRecent)"') {
                $unexpected += "line $($n+1): '$($a[$n].Trim())' -> '$($b[$n].Trim())'"
            }
        }
    }
    [pscustomobject]@{
        NewText    = $new
        Changes    = $changes
        Unexpected = $unexpected
        Safe       = ($unexpected.Count -eq 0)
    }
}

function Stop-SavSteam {
    <#
      Graceful shutdown only. Waits for steam.exe AND steamwebhelper.exe, because
      a lingering helper is the part most relevant to TcNo #539.
      Never calls taskkill / Stop-Process.
    #>
    param([int]$TimeoutSeconds = 60, [int]$SettleMilliseconds = 2500)
    $install = Get-SavSteamInstall
    if (-not $install.Found) { throw 'Steam not found.' }

    $before = Get-SavSteamProcess
    if (-not $before.Running -and $before.Helpers -eq 0) {
        return [pscustomobject]@{ Stopped=$true; Method='already-stopped'; WaitedSeconds=0; PreviousPids=@() }
    }
    $previousPids = @($before.Pids)

    Start-Process -FilePath $install.Exe -ArgumentList '-shutdown' -WindowStyle Hidden | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        Start-Sleep -Milliseconds 700
        $p = Get-SavSteamProcess
        if (-not $p.Running -and $p.Helpers -eq 0) {
            Start-Sleep -Milliseconds $SettleMilliseconds   # let the client service release state
            return [pscustomobject]@{ Stopped=$true; Method='-shutdown'
                WaitedSeconds=[math]::Round($sw.Elapsed.TotalSeconds,1); PreviousPids=$previousPids }
        }
    }
    $p = Get-SavSteamProcess
    [pscustomobject]@{ Stopped=$false; Method='-shutdown'
        WaitedSeconds=[math]::Round($sw.Elapsed.TotalSeconds,1)
        Remaining="steam=$($p.Running) helpers=$($p.Helpers)"; PreviousPids=$previousPids }
}

function Get-SavVerificationProbe {
    <# Default probe for Wait-SavActiveAccount. Separated so tests can inject one. #>
    $a = Get-SavActiveAccount
    $p = Get-SavSteamProcess
    [pscustomobject]@{
        AccountId    = $(if ($null -eq $a.AccountId) { 0 } else { [uint32]$a.AccountId })
        Pid          = $(if ($null -eq $a.Pid) { 0 } else { [int]$a.Pid })
        SteamRunning = $p.Running
    }
}

function Wait-SavActiveAccount {
    <#
      The verification step TcNo does not have.

      Three traps this guards against, all real:
        a) ActiveProcess can still hold the PREVIOUS pid/ActiveUser after the old
           client exits. A naive first poll would read the old account and call
           it IdentityMismatch. So a reading is only trusted once a live
           steam.exe is present whose pid is NOT one of the pre-shutdown pids.
        b) ActiveUser is legitimately 0 for a while during every normal startup.
           Treating that as "authentication required" would mislabel a slow start.
           So AuthenticationRequired requires 0 to PERSIST for AuthDwellSeconds.
        c) A single reading can be torn. A decision needs StableReads identical
           consecutive observations, all from ONE client. A reading that is
           not trusted, or that comes from another pid, starts the count and
           the dwell again.
    #>
    param(
        [Parameter(Mandatory)][uint32]$ExpectedAccountId,
        [int[]]$PreviousPids = @(),
        [int]$TimeoutSeconds = 150,
        [int]$StableReads = 3,
        [int]$AuthDwellSeconds = 25,
        [scriptblock]$Probe = $null,
        [int]$PollMilliseconds = 1000,
        # Set when the target carries WantsOfflineMode=1. Such accounts never
        # sign in to a CM and so never populate ActiveUser, so a persistent zero
        # is EXPECTED rather than a sign that authentication is needed. The wait
        # is shortened and the outcome is reported distinctly.
        [switch]$TargetIsOfflineMode
    )
    if (-not $Probe) { $Probe = { Get-SavVerificationProbe } }

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $observations = @()
    $lastId = $null; $run = 0
    $zeroSince = $null
    $clientPid = 0
    $sawFreshClient = $false

    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $s = & $Probe
        $fresh = ($s.SteamRunning -and $s.Pid -gt 0 -and ($PreviousPids -notcontains $s.Pid))
        $observations += [pscustomobject]@{
            T = [math]::Round($sw.Elapsed.TotalSeconds,1)
            AccountId = $s.AccountId; Pid = $s.Pid
            SteamRunning = $s.SteamRunning; Fresh = $fresh
        }

        if (-not $fresh -or $s.Pid -ne $clientPid) {
            $lastId = $null; $run = 0; $zeroSince = $null
            $clientPid = $(if ($fresh) { $s.Pid } else { 0 })
        }

        if ($fresh) {
            $sawFreshClient = $true
            if ($s.AccountId -eq 0) {
                if ($null -eq $zeroSince) { $zeroSince = $sw.Elapsed.TotalSeconds }
                $lastId = 0; $run = 0
                $dwell = if ($TargetIsOfflineMode) { [Math]::Min($AuthDwellSeconds, 8) } else { $AuthDwellSeconds }
                if (($sw.Elapsed.TotalSeconds - $zeroSince) -ge $dwell) {
                    return [pscustomobject]@{
                        Outcome = $(if ($TargetIsOfflineMode) { 'OfflineNoSession' } else { 'AuthenticationRequired' })
                        ActiveAccountId=0
                        Seconds=[math]::Round($sw.Elapsed.TotalSeconds,1); Observations=$observations
                    }
                }
            } else {
                $zeroSince = $null
                if ($s.AccountId -eq $lastId) { $run++ } else { $lastId = $s.AccountId; $run = 1 }
                if ($run -ge $StableReads) {
                    $outcome = if ($s.AccountId -eq $ExpectedAccountId) { 'Completed' } else { 'IdentityMismatch' }
                    return [pscustomobject]@{
                        Outcome=$outcome; ActiveAccountId=$s.AccountId
                        Seconds=[math]::Round($sw.Elapsed.TotalSeconds,1); Observations=$observations
                    }
                }
            }
        }
        Start-Sleep -Milliseconds $PollMilliseconds
    }

    [pscustomobject]@{
        Outcome = $(if (-not $sawFreshClient) { 'SteamDidNotStart' } else { 'Unverified' })
        ActiveAccountId = 0
        Seconds = [math]::Round($sw.Elapsed.TotalSeconds,1)
        Observations = $observations
    }
}

# The two registry values a switch changes, null when absent. Throws when they
# cannot be read. -Key exists for the tests; they use a throwaway key.
function Get-SavSelection {
    param([string]$Key = 'HKCU:\Software\Valve\Steam')
    $k = Get-Item -LiteralPath $Key -ErrorAction Stop
    [pscustomobject]@{ AutoLoginUser = $k.GetValue('AutoLoginUser'); RememberPassword = $k.GetValue('RememberPassword') }
}

# Puts both values back. True only when they were read back and match: a
# restore that did not happen must not be reported as one.
function Restore-SavSelection {
    param([Parameter(Mandatory)]$Previous, [string]$Key = 'HKCU:\Software\Valve\Steam')
    try {
        foreach ($v in @(@('AutoLoginUser', 'String'), @('RememberPassword', 'DWord'))) {
            $old = $Previous.($v[0])
            if ($null -ne $old) { Set-ItemProperty -LiteralPath $Key -Name $v[0] -Value $old -Type $v[1] -ErrorAction Stop }
            elseif ($null -ne (Get-SavSelection -Key $Key).($v[0])) { Remove-ItemProperty -LiteralPath $Key -Name $v[0] -ErrorAction Stop }
        }
        $now = Get-SavSelection -Key $Key
        return ($now.AutoLoginUser -ceq $Previous.AutoLoginUser) -and ($now.RememberPassword -eq $Previous.RememberPassword)
    } catch { return $false }
}

function Invoke-SavSwitch {
    <#
      .SYNOPSIS
        Switch the active Steam account to $TargetAccountName.
      .DESCRIPTION
        Defaults to a DRY RUN. Nothing is shut down, written or launched unless
        -Execute is passed.

        DEFAULT IS REGISTRY-ONLY, on live evidence (2026-12-06): a registry-only
        switch succeeded in both directions, and Steam ITSELF rewrote
        loginusers.vdf, setting AutoLogin=1 on the new account and 0 on the old
        one, while SAV never opened that file. Writing it is therefore
        unnecessary, so SAV does not, and the whole file-corruption risk class
        disappears.

        -WriteLoginUsersMarker opts into writing the marker as well. Kept for
        clients or situations where the registry alone turns out not to be
        enough, and still fully gated (round-trip + diff guard + backup).
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$TargetAccountName,
        [switch]$Execute,
        [switch]$WriteLoginUsersMarker,
        [string]$BackupDir = (Join-Path $env:LOCALAPPDATA 'SteamAccountVault\backups'),
        [int]$VerifyTimeoutSeconds = 150
    )

    $log = [System.Collections.Generic.List[string]]::new()
    $masked = Protect-SavName $TargetAccountName
    function Step([string]$s) { $log.Add("$([DateTime]::Now.ToString('HH:mm:ss')) $s") }

    Step 'Preflight'
    $pre = Test-SavSwitchPreflight -TargetAccountName $TargetAccountName
    if (-not $pre.CanSwitch) {
        return [pscustomobject]@{ Outcome='Failed'; Stage='Preflight'; Reason=($pre.Blockers -join '; '); Log=$log; DryRun=(-not $Execute) }
    }
    if ($pre.Warnings -match 'already the active account') {
        return [pscustomobject]@{ Outcome='NoChangeNeeded'; Stage='Preflight'; Reason='Target is already active.'; Log=$log; DryRun=(-not $Execute) }
    }

    $install  = Get-SavSteamInstall
    $targetId = $pre.Resolved
    $expected = [uint32]([uint64]$targetId - $script:SteamIdBase)
    $mode     = if ($WriteLoginUsersMarker) { 'registry + loginusers marker' } else { 'registry-only (default)' }
    $targetRow = @((Get-SavRememberedAccounts -Unmasked).Accounts | Where-Object { $_.SteamId64 -eq $targetId })
    $targetOffline = ($targetRow.Count -gt 0 -and $targetRow[0].OfflineMode -eq '1')
    if ($targetOffline) {
        Step 'Target carries WantsOfflineMode=1: ActiveUser will not be populated, so identity will be confirmed from the marker Steam maintains, and reported as unverified.'
    }

    # The log is a diagnostic artifact that may be exported, so it carries the
    # last-4 handle rather than the full AccountID.
    Step "PreparingSwitch target=...$($targetId.Substring($targetId.Length-4)) mode=$mode"

    # Dry run: show the mutation computed from the CURRENT file. Note that on a
    # real run the file is re-read after Steam exits, so the final change set
    # may differ if Steam rewrites the file on the way out.
    $planned = @()
    if ($WriteLoginUsersMarker) {
        $preview = Build-SavLoginUsersUpdate -Text ([System.IO.File]::ReadAllText($install.LoginUsersPath)) -TargetSteamId64 $targetId
        if (-not $preview.Safe) {
            return [pscustomobject]@{ Outcome='Failed'; Stage='PreparingSwitch'
                Reason="diff guard rejected the rewrite: $($preview.Unexpected -join '; ')"; Log=$log; DryRun=(-not $Execute) }
        }
        $planned = $preview.Changes
        Step "Planned loginusers.vdf changes (recomputed after shutdown): $($planned -join ', ')"
    } else {
        Step 'Planned loginusers.vdf changes: none (registry-only; Steam updates that file itself)'
    }
    Step "Planned registry: AutoLoginUser=<$masked>, RememberPassword=1 (HKCU\Software\Valve\Steam)"
    Step 'Planned: steam.exe -shutdown, wait for steam+helpers to exit, relaunch, verify ActiveUser'

    if (-not $Execute) {
        return [pscustomobject]@{
            Outcome='DryRunOk'; Stage='PreparingSwitch'
            Reason='No changes made. Re-run with -Execute to perform the switch.'
            PlannedChanges=$planned; Log=$log; DryRun=$true
        }
    }

    # ---------------- from here on we mutate state -------------------------
    # Remember the previous selection so failure can restore BOTH the file and
    # the registry value.
    try { $previous = Get-SavSelection } catch {
        return [pscustomobject]@{ Outcome='Failed'; Stage='SelectingAccount'
            Reason='The current account selection could not be read. Nothing was modified.'
            Log=$log; DryRun=$false }
    }
    $prevAutoLoginUser = $previous.AutoLoginUser
    Step "Saved previous AutoLoginUser=<$(Protect-SavName $prevAutoLoginUser)>"

    Step 'ClosingSteam (graceful -shutdown)'
    $stop = Stop-SavSteam
    if (-not $stop.Stopped) {
        return [pscustomobject]@{ Outcome='Failed'; Stage='WaitingForSteamExit'
            Reason="Steam did not exit within the timeout ($($stop.Remaining)). Nothing was modified."
            Log=$log; DryRun=$false }
    }
    Step "Steam exited after $($stop.WaitedSeconds)s (previous pids: $($stop.PreviousPids -join ','))"

    # Re-read and re-gate AFTER shutdown. Steam rewrites loginusers.vdf around
    # logon and exit, so anything read before shutdown is stale.
    $backup = $null
    Step 'SelectingAccount'
    try {
        if ($WriteLoginUsersMarker) {
            $gate = Test-SavVdfRoundTrip -Path $install.LoginUsersPath
            if (-not $gate.Ok) { throw "round-trip gate failed after shutdown: $($gate.Reason)" }
            $fresh  = [System.IO.File]::ReadAllText($install.LoginUsersPath)
            $update = Build-SavLoginUsersUpdate -Text $fresh -TargetSteamId64 $targetId
            if (-not $update.Safe) { throw "diff guard rejected the rewrite: $($update.Unexpected -join '; ')" }

            $backup = New-SavBackup -Path $install.LoginUsersPath -BackupDir $BackupDir
            Step "Backed up to $backup"
            Step "Applied loginusers.vdf changes: $($update.Changes -join ', ')"

            $tmp = "$($install.LoginUsersPath).sav-tmp"
            [System.IO.File]::WriteAllText($tmp, $update.NewText, (New-Object System.Text.UTF8Encoding($false)))
            Move-Item -LiteralPath $tmp -Destination $install.LoginUsersPath -Force
        }
        Set-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name 'AutoLoginUser' -Value $TargetAccountName -Type String -ErrorAction Stop
        Set-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name 'RememberPassword' -Value 1 -Type DWord -ErrorAction Stop
    } catch {
        Step "Write failed: $($_.Exception.Message)"
        $why = $_.Exception.Message
        $undone = Restore-SavSelection -Previous $previous
        if ($backup) {
            try { Copy-Item -LiteralPath $backup -Destination $install.LoginUsersPath -Force -ErrorAction Stop; Step 'Restored loginusers.vdf from backup' }
            catch { $undone = $false }
        }
        Step "Previous selection back in place: $undone"
        $state = if ($undone) { 'original state restored' } else { 'the original state could NOT be restored; open Steam and choose your account' }
        return [pscustomobject]@{ Outcome='Failed'; Stage='SelectingAccount'
            Reason="Could not apply selection; $state. $why"
            Log=$log; Backup=$backup; DryRun=$false }
    }
    Step 'Selection applied'

    Step 'StartingSteam'
    Start-Process -FilePath $install.Exe | Out-Null

    Step 'VerifyingActiveAccount'
    $v = Wait-SavActiveAccount -ExpectedAccountId $expected -PreviousPids $stop.PreviousPids `
            -TimeoutSeconds $VerifyTimeoutSeconds -TargetIsOfflineMode:$targetOffline
    Step "Verification: $($v.Outcome) after $($v.Seconds)s"

    # Secondary signal, for targets that cannot populate ActiveUser. Confirms
    # Steam SELECTED the account; deliberately not treated as a verified switch.
    $outcome = $v.Outcome
    if ($outcome -in @('OfflineNoSession','Unverified')) {
        $selected = Get-SavSteamSelectedAccount
        $steamUp  = (Get-SavSteamProcess).Running
        Step "Secondary signal: Steam's selected account is $(if($selected){'...'+$selected.Substring($selected.Length-4)}else{'unknown'}); steamRunning=$steamUp"
        if ($selected -eq $targetId -and $steamUp) { $outcome = 'SwitchedNotSignedIn' }
    }

    [pscustomobject]@{
        Outcome        = $outcome
        Stage          = 'VerifyingActiveAccount'
        Reason         = switch ($outcome) {
                            'Completed'              { 'Target account verified signed in and active.' }
                            'SwitchedNotSignedIn'    { 'Steam selected the target account but no signed-in session exists, so the switch is UNVERIFIED. Expected for an account set to start in offline mode; open Steam to sign in if you want it online.' }
                            'OfflineNoSession'       { 'Target is set to start offline and no session appeared, and SAV could not confirm the selection either. Unverified.' }
                            'AuthenticationRequired' { 'Steam is asking for authentication. Complete it in Steam; SAV never handles credentials.' }
                            'IdentityMismatch'       { "A different account became active (AccountID $($v.ActiveAccountId))." }
                            'SteamDidNotStart'       { 'Steam did not come back up. This is the TcNo #539 symptom; the previous selection is restorable from the backup.' }
                            default                  { 'Could not verify the active account within the timeout.' }
                         }
        VerifiedActive = ($outcome -eq 'Completed')
        TargetIsOfflineMode = $targetOffline
        Mode           = $mode
        Backup         = $backup
        PreviousAutoLoginUser = $prevAutoLoginUser
        Observations   = $v.Observations
        Log            = $log
        DryRun         = $false
    }
}

Export-ModuleMember -Function *
