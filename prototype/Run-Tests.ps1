<#
  Run-Tests.ps1 — automated tests for the SAV feasibility prototype.

  These tests use SYNTHETIC fixtures only. They never read, write or depend on
  the real Steam installation, and they never touch authentication material.
  Real-Steam results are recorded separately in docs/FEASIBILITY_REPORT.md so
  that simulated and real evidence are never mixed.
#>
[CmdletBinding()]
param([string]$ModulePath)

Set-StrictMode -Version Latest
if (-not $ModulePath) {
    $here = Split-Path -Parent $MyInvocation.MyCommand.Path
    $ModulePath = Join-Path $here 'SteamAccountVault.psm1'
}
Import-Module $ModulePath -Force -WarningAction SilentlyContinue

$script:Pass = 0; $script:Fail = 0; $script:Failures = @()

function Check([string]$Name, [scriptblock]$Body) {
    try {
        $r = & $Body
        if ($r -eq $true) { $script:Pass++; Write-Host ("  PASS  " + $Name) -ForegroundColor Green }
        else { $script:Fail++; $script:Failures += $Name; Write-Host ("  FAIL  " + $Name + "  -> $r") -ForegroundColor Red }
    } catch {
        $script:Fail++; $script:Failures += $Name
        Write-Host ("  FAIL  " + $Name + "  -> EXCEPTION: " + $_.Exception.Message) -ForegroundColor Red
    }
}

$base = [uint64]76561197960265728

function New-Fixture {
    <# Builds a synthetic loginusers.vdf in current-client schema. #>
    param([int]$Count, [int]$ActiveIndex = 0, [switch]$LegacySchema, [switch]$OmitAutoLogin)
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.Append("`"users`"`n{`n")
    for ($i = 0; $i -lt $Count; $i++) {
        $sid = ($base + [uint64](100000 + $i)).ToString()
        $on  = if ($i -eq $ActiveIndex) { '1' } else { '0' }
        [void]$sb.Append("`t`"$sid`"`n`t{`n")
        [void]$sb.Append("`t`t`"AccountName`"`t`t`"mock_user_$i`"`n")
        [void]$sb.Append("`t`t`"PersonaName`"`t`t`"Mock Persona $i`"`n")
        [void]$sb.Append("`t`t`"RememberPassword`"`t`t`"1`"`n")
        [void]$sb.Append("`t`t`"WantsOfflineMode`"`t`t`"0`"`n")
        [void]$sb.Append("`t`t`"SkipOfflineModeWarning`"`t`t`"0`"`n")
        if ($LegacySchema) {
            [void]$sb.Append("`t`t`"MostRecent`"`t`t`"$on`"`n")
            [void]$sb.Append("`t`t`"AllowAutoLogin`"`t`t`"1`"`n")
            [void]$sb.Append("`t`t`"Timestamp`"`t`t`"1790000000`"`n")
        } else {
            [void]$sb.Append("`t`t`"timestamp`"`t`t`"1790000000`"`n")
        }
        if (-not $OmitAutoLogin) { [void]$sb.Append("`t`t`"AutoLogin`"`t`t`"$on`"`n") }
        [void]$sb.Append("`t}`n")
    }
    [void]$sb.Append("}`n")
    return $sb.ToString()
}
function Fixture-Sid([int]$i) { return ($base + [uint64](100000 + $i)).ToString() }

Write-Host "`n=== A. VDF parser ===" -ForegroundColor Cyan

Check 'parses a 5-account fixture into 5 user blocks' {
    $p = ConvertFrom-SavVdf -Text (New-Fixture -Count 5)
    ($p['users'].Keys.Count -eq 5)
}
Check 'round-trips a fixture byte-for-byte' {
    $t = New-Fixture -Count 6
    $r = ConvertTo-SavVdf -Node (ConvertFrom-SavVdf -Text $t)
    if ($r.TrimEnd("`n") -eq $t.TrimEnd("`n")) { $true } else { 'serialized form differs' }
}
Check 'round-trips the LEGACY schema byte-for-byte' {
    $t = New-Fixture -Count 6 -LegacySchema
    $r = ConvertTo-SavVdf -Node (ConvertFrom-SavVdf -Text $t)
    if ($r.TrimEnd("`n") -eq $t.TrimEnd("`n")) { $true } else { 'legacy serialized form differs' }
}
Check 'preserves unknown/extra keys' {
    $t = "`"users`"`n{`n`t`"$(Fixture-Sid 0)`"`n`t{`n`t`t`"SomeFutureKey`"`t`t`"xyz`"`n`t`t`"AutoLogin`"`t`t`"1`"`n`t}`n}`n"
    $r = ConvertTo-SavVdf -Node (ConvertFrom-SavVdf -Text $t)
    if ($r -match 'SomeFutureKey') { $true } else { 'unknown key was dropped' }
}
Check 'rejects unbalanced braces' {
    try { ConvertFrom-SavVdf -Text "`"users`"`n{`n" | Out-Null; 'should have thrown' } catch { $true }
}

Write-Host "`n=== B. Switch mutation (pure function) ===" -ForegroundColor Cyan

Check 'flips AutoLogin to target and clears all others' {
    $t = New-Fixture -Count 6 -ActiveIndex 0
    $u = Build-SavLoginUsersUpdate -Text $t -TargetSteamId64 (Fixture-Sid 4)
    $p = ConvertFrom-SavVdf -Text $u.NewText
    $on = @($p['users'].Keys | Where-Object { $p['users'][$_]['AutoLogin'] -eq '1' })
    if ($on.Count -eq 1 -and $on[0] -eq (Fixture-Sid 4)) { $true } else { "expected exactly target on, got $($on.Count)" }
}
Check 'diff guard reports Safe for a normal switch' {
    $u = Build-SavLoginUsersUpdate -Text (New-Fixture -Count 8) -TargetSteamId64 (Fixture-Sid 7)
    if ($u.Safe -and $u.Unexpected.Count -eq 0) { $true } else { "unexpected: $($u.Unexpected -join '; ')" }
}
Check 'only AutoLogin lines change; every other line is identical' {
    $t = New-Fixture -Count 6 -ActiveIndex 1
    $u = Build-SavLoginUsersUpdate -Text $t -TargetSteamId64 (Fixture-Sid 3)
    $a = ($t -replace "`r`n","`n").TrimEnd("`n") -split "`n"
    $b = ($u.NewText -replace "`r`n","`n").TrimEnd("`n") -split "`n"
    if ($a.Count -ne $b.Count) { return "line count changed" }
    $bad = @()
    for ($i=0; $i -lt $a.Count; $i++) {
        if ($a[$i] -ne $b[$i] -and $a[$i] -notmatch '"AutoLogin"') { $bad += $a[$i].Trim() }
    }
    if ($bad.Count -eq 0) { $true } else { "changed non-marker lines: $($bad -join ' | ')" }
}
Check 'maintains the legacy MostRecent marker when Steam wrote it' {
    $t = New-Fixture -Count 5 -ActiveIndex 0 -LegacySchema
    $u = Build-SavLoginUsersUpdate -Text $t -TargetSteamId64 (Fixture-Sid 2)
    $p = ConvertFrom-SavVdf -Text $u.NewText
    $mr = @($p['users'].Keys | Where-Object { $p['users'][$_]['MostRecent'] -eq '1' })
    if ($mr.Count -eq 1 -and $mr[0] -eq (Fixture-Sid 2)) { $true } else { "MostRecent not maintained ($($mr.Count) set)" }
}
Check 'does NOT introduce MostRecent on a current-schema file' {
    $u = Build-SavLoginUsersUpdate -Text (New-Fixture -Count 5) -TargetSteamId64 (Fixture-Sid 1)
    if ($u.NewText -notmatch 'MostRecent') { $true } else { 'MostRecent was invented' }
}
Check 'adds AutoLogin when the key is absent' {
    $t = New-Fixture -Count 4 -OmitAutoLogin
    $u = Build-SavLoginUsersUpdate -Text $t -TargetSteamId64 (Fixture-Sid 2)
    $p = ConvertFrom-SavVdf -Text $u.NewText
    $on = @($p['users'].Keys | Where-Object { $p['users'][$_]['AutoLogin'] -eq '1' })
    if ($on.Count -eq 1 -and $on[0] -eq (Fixture-Sid 2)) { $true } else { 'AutoLogin not added correctly' }
}
Check 'throws when the target is not in the file' {
    try { Build-SavLoginUsersUpdate -Text (New-Fixture -Count 5) -TargetSteamId64 '76561190000000000' | Out-Null; 'should have thrown' }
    catch { if ($_.Exception.Message -match 'not present') { $true } else { "wrong error: $($_.Exception.Message)" } }
}
Check 'throws on a file with no users block' {
    try { Build-SavLoginUsersUpdate -Text "`"other`"`n{`n}`n" -TargetSteamId64 (Fixture-Sid 0) | Out-Null; 'should have thrown' }
    catch { $true }
}
Check 'switching to the already-active account is a no-op mutation' {
    $t = New-Fixture -Count 6 -ActiveIndex 2
    $u = Build-SavLoginUsersUpdate -Text $t -TargetSteamId64 (Fixture-Sid 2)
    if ($u.Changes.Count -eq 0) { $true } else { "expected no changes, got: $($u.Changes -join ', ')" }
}

Write-Host "`n=== C. Masking and identity math ===" -ForegroundColor Cyan

Check 'Protect-SavName is opaque: leaks no character of the input' {
    $v = 'mock_user_12'; $m = Protect-SavName $v
    if ($m -match 'mock' -or $m -match 'user' -or $m -match '12$') { return "label '$m' leaks input" }
    if ($m -notmatch '^acct-[0-9a-f]{4}$') { return "unexpected label shape '$m'" }
    $true
}
Check 'Protect-SavName leaks no length information' {
    $a = Protect-SavName 'ab'; $b = Protect-SavName 'a_very_long_account_name_here'
    if ($a.Length -eq $b.Length) { $true } else { "lengths differ: $($a.Length) vs $($b.Length)" }
}
Check 'Protect-SavName is stable and case-insensitive' {
    ((Protect-SavName 'SomeUser') -eq (Protect-SavName 'someuser')) -and ($null -eq (Protect-SavName ''))
}
Check 'Protect-SavName distinguishes names the old masker collided' {
    # The old scheme kept length plus first and last character, so any two
    # six-character names sharing those collided. These two are synthetic; the
    # real pair that exposed the bug is deliberately not recorded here.
    (Protect-SavName 'wtest1') -ne (Protect-SavName 'wdemo1')
}
Check 'AccountID <-> SteamID64 conversion is exact for every fixture' {
    $ok = $true
    for ($i=0; $i -lt 50; $i++) {
        $sid = Fixture-Sid $i
        if (([uint64]$sid - $base) -ne [uint64](100000+$i)) { $ok = $false }
    }
    $ok
}

Write-Host "`n=== D. Capacity (synthetic) ===" -ForegroundColor Cyan

$capacity = @()
foreach ($n in @(5,6,8,10,20,100,1000,10000)) {
    $t = New-Fixture -Count $n
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $parsed = ConvertFrom-SavVdf -Text $t
    $tParse = $sw.Elapsed.TotalMilliseconds
    $sw.Restart()
    $u = Build-SavLoginUsersUpdate -Text $t -TargetSteamId64 (Fixture-Sid ($n-1))
    $tUpd = $sw.Elapsed.TotalMilliseconds
    $okCount = ($parsed['users'].Keys.Count -eq $n)
    # verify exactly one marker set, reparsing ONCE (not per key)
    $after = ConvertFrom-SavVdf -Text $u.NewText
    $onSet = @($after['users'].Keys | Where-Object { $after['users'][$_]['AutoLogin'] -eq '1' })
    $markerOk = ($onSet.Count -eq 1 -and $onSet[0] -eq (Fixture-Sid ($n-1)))
    $capacity += [pscustomobject]@{
        Accounts = $n; ParsedOk = $okCount; MarkerOk = $markerOk; Safe = $u.Safe
        ParseMs = [math]::Round($tParse,1); UpdateMs = [math]::Round($tUpd,1)
    }
    Check "capacity $n accounts: parses, mutates, diff-guard safe" {
        if ($okCount -and $u.Safe -and $markerOk) { $true } else { "parsedOk=$okCount safe=$($u.Safe) markerOk=$markerOk" }
    }
}
$capacity | Format-Table -AutoSize

Write-Host "`n=== E. 1,000 simulated switch operations ===" -ForegroundColor Cyan

Check '1000 sequential switches over 10 fixture accounts keep exactly one marker set' {
    $n = 10
    $text = New-Fixture -Count $n -ActiveIndex 0
    $bad = 0; $mismatch = 0
    $sw = [Diagnostics.Stopwatch]::StartNew()
    for ($i = 1; $i -le 1000; $i++) {
        $target = Fixture-Sid ($i % $n)
        $u = Build-SavLoginUsersUpdate -Text $text -TargetSteamId64 $target
        if (-not $u.Safe) { $bad++ }
        $text = $u.NewText
        $p = ConvertFrom-SavVdf -Text $text
        $on = @($p['users'].Keys | Where-Object { $p['users'][$_]['AutoLogin'] -eq '1' })
        if ($on.Count -ne 1 -or $on[0] -ne $target) { $mismatch++ }
    }
    $sw.Stop()
    Write-Host ("        1000 switches in {0}s ({1} ms/op); unsafe={2} mismatch={3}" -f `
        [math]::Round($sw.Elapsed.TotalSeconds,1), [math]::Round($sw.Elapsed.TotalMilliseconds/1000,2), $bad, $mismatch) -ForegroundColor DarkGray
    if ($bad -eq 0 -and $mismatch -eq 0) { $true } else { "unsafe=$bad mismatch=$mismatch" }
}
Check 'alternating first<->last account 200 times stays consistent' {
    $n = 8
    $text = New-Fixture -Count $n -ActiveIndex 0
    $ok = $true
    for ($i = 0; $i -lt 200; $i++) {
        $target = if ($i % 2 -eq 0) { Fixture-Sid ($n-1) } else { Fixture-Sid 0 }
        $u = Build-SavLoginUsersUpdate -Text $text -TargetSteamId64 $target
        $text = $u.NewText
        $p = ConvertFrom-SavVdf -Text $text
        $on = @($p['users'].Keys | Where-Object { $p['users'][$_]['AutoLogin'] -eq '1' })
        if ($on.Count -ne 1 -or $on[0] -ne $target) { $ok = $false; break }
    }
    $ok
}
Check 'fixture text never grows across repeated switches (no key duplication)' {
    $text = New-Fixture -Count 6 -ActiveIndex 0
    $len0 = $text.Length
    for ($i=0; $i -lt 100; $i++) {
        $text = (Build-SavLoginUsersUpdate -Text $text -TargetSteamId64 (Fixture-Sid ($i % 6))).NewText
    }
    if ($text.Length -eq $len0) { $true } else { "length drifted $len0 -> $($text.Length)" }
}

Write-Host "`n=== E2. Verification state machine (injected probes) ===" -ForegroundColor Cyan

# Probe factory: replays a scripted sequence of readings.
function New-Probe([object[]]$Seq) {
    # The closure must NOT use $script: scope: when the module invokes this
    # scriptblock, $script: resolves to the MODULE's scope, not this file's.
    # Capturing a mutable object by reference works from any scope.
    $state = [pscustomobject]@{ Index = -1; Seq = $Seq }
    return {
        $state.Index++
        $i = [Math]::Min($state.Index, $state.Seq.Count - 1)
        $state.Seq[$i]
    }.GetNewClosure()
}
function New-Reading([uint32]$acct, [int]$procId, [bool]$running = $true) {
    [pscustomobject]@{ AccountId = $acct; Pid = $procId; SteamRunning = $running }
}

Check 'ignores STALE ActiveProcess holding the OLD account and pid' {
    # old pid 100 still reported with the old account, then the new client appears
    $seq = @( (New-Reading 1111 100), (New-Reading 1111 100), (New-Reading 0 200), (New-Reading 2222 200), (New-Reading 2222 200), (New-Reading 2222 200) )
    $r = Wait-SavActiveAccount -ExpectedAccountId 2222 -PreviousPids @(100) `
            -Probe (New-Probe $seq) -PollMilliseconds 1 -StableReads 3 -TimeoutSeconds 10
    if ($r.Outcome -eq 'Completed' -and $r.ActiveAccountId -eq 2222) { $true } else { "got $($r.Outcome)/$($r.ActiveAccountId)" }
}
Check 'does NOT call a normal startup zero "AuthenticationRequired"' {
    # ActiveUser==0 briefly, then the target signs in
    $seq = @( (New-Reading 0 200), (New-Reading 0 200), (New-Reading 3333 200), (New-Reading 3333 200), (New-Reading 3333 200) )
    $r = Wait-SavActiveAccount -ExpectedAccountId 3333 -PreviousPids @(100) `
            -Probe (New-Probe $seq) -PollMilliseconds 1 -StableReads 3 -AuthDwellSeconds 25 -TimeoutSeconds 10
    if ($r.Outcome -eq 'Completed') { $true } else { "got $($r.Outcome)" }
}
Check 'reports AuthenticationRequired when zero PERSISTS past the dwell' {
    $r = Wait-SavActiveAccount -ExpectedAccountId 4444 -PreviousPids @(100) `
            -Probe (New-Probe @( (New-Reading 0 200) )) -PollMilliseconds 1 -StableReads 3 `
            -AuthDwellSeconds 0 -TimeoutSeconds 5
    if ($r.Outcome -eq 'AuthenticationRequired') { $true } else { "got $($r.Outcome)" }
}
Check 'reports IdentityMismatch when a DIFFERENT account becomes active' {
    $seq = @( (New-Reading 0 200), (New-Reading 9999 200), (New-Reading 9999 200), (New-Reading 9999 200) )
    $r = Wait-SavActiveAccount -ExpectedAccountId 5555 -PreviousPids @(100) `
            -Probe (New-Probe $seq) -PollMilliseconds 1 -StableReads 3 -TimeoutSeconds 10
    if ($r.Outcome -eq 'IdentityMismatch' -and $r.ActiveAccountId -eq 9999) { $true } else { "got $($r.Outcome)/$($r.ActiveAccountId)" }
}
Check 'reports SteamDidNotStart when no fresh client ever appears (TcNo #539 shape)' {
    $r = Wait-SavActiveAccount -ExpectedAccountId 6666 -PreviousPids @(100) `
            -Probe (New-Probe @( (New-Reading 0 0 $false) )) -PollMilliseconds 1 -StableReads 3 -TimeoutSeconds 2
    if ($r.Outcome -eq 'SteamDidNotStart') { $true } else { "got $($r.Outcome)" }
}
Check 'requires StableReads consecutive readings before deciding' {
    # a single torn reading of the wrong account must not decide
    $seq = @( (New-Reading 0 200), (New-Reading 8888 200), (New-Reading 7777 200), (New-Reading 7777 200), (New-Reading 7777 200) )
    $r = Wait-SavActiveAccount -ExpectedAccountId 7777 -PreviousPids @(100) `
            -Probe (New-Probe $seq) -PollMilliseconds 1 -StableReads 3 -TimeoutSeconds 10
    if ($r.Outcome -eq 'Completed') { $true } else { "got $($r.Outcome) (a torn reading decided too early)" }
}
Check 'never treats a reused previous pid as a fresh client' {
    # Even though ActiveUser already reads the expected account, the pid is the
    # pre-shutdown one, so this is stale state and must NOT verify as success.
    # SteamDidNotStart is the correct label here: no fresh client ever appeared.
    $r = Wait-SavActiveAccount -ExpectedAccountId 1234 -PreviousPids @(200) `
            -Probe (New-Probe @( (New-Reading 1234 200) )) -PollMilliseconds 1 -StableReads 2 -TimeoutSeconds 2
    if ($r.Outcome -eq 'Completed') { return 'stale pid was trusted as success' }
    if ($r.Outcome -in @('SteamDidNotStart','Unverified')) { $true } else { "unexpected outcome $($r.Outcome)" }
}
Check 'an untrusted reading breaks the run of consecutive readings' {
    # pid 100 is a previous pid. Two + a gap + two is not three in a row.
    $seq = @( (New-Reading 7777 200), (New-Reading 7777 100), (New-Reading 7777 200), (New-Reading 7777 200), (New-Reading 0 200) )
    $r = Wait-SavActiveAccount -ExpectedAccountId 7777 -PreviousPids @(100) `
            -Probe (New-Probe $seq) -PollMilliseconds 1 -StableReads 3 -AuthDwellSeconds 0 -TimeoutSeconds 10
    if ($r.Outcome -eq 'AuthenticationRequired') { $true } else { "got $($r.Outcome)" }
}
Check 'readings from different clients are not one run' {
    $seq = @( (New-Reading 7777 200), (New-Reading 7777 201), (New-Reading 7777 202), (New-Reading 0 202) )
    $r = Wait-SavActiveAccount -ExpectedAccountId 7777 -PreviousPids @(100) `
            -Probe (New-Probe $seq) -PollMilliseconds 1 -StableReads 3 -AuthDwellSeconds 0 -TimeoutSeconds 10
    if ($r.Outcome -eq 'AuthenticationRequired') { $true } else { "got $($r.Outcome)" }
}
Check 'records an observation trail for diagnostics' {
    $seq = @( (New-Reading 0 200), (New-Reading 4242 200), (New-Reading 4242 200), (New-Reading 4242 200) )
    $r = Wait-SavActiveAccount -ExpectedAccountId 4242 -PreviousPids @(100) `
            -Probe (New-Probe $seq) -PollMilliseconds 1 -StableReads 3 -TimeoutSeconds 10
    if ($r.Observations.Count -ge 4) { $true } else { "only $($r.Observations.Count) observations" }
}

Check 'offline-mode target: persistent zero reports OfflineNoSession, not AuthenticationRequired' {
    # Measured live 2026-12-06: accounts with WantsOfflineMode=1 never populate
    # ActiveUser, so a persistent zero must NOT be called "authentication required".
    $r = Wait-SavActiveAccount -ExpectedAccountId 4444 -PreviousPids @(100) `
            -Probe (New-Probe @( (New-Reading 0 200) )) -PollMilliseconds 1 -StableReads 3 `
            -AuthDwellSeconds 0 -TimeoutSeconds 5 -TargetIsOfflineMode
    if ($r.Outcome -eq 'OfflineNoSession') { $true } else { "got $($r.Outcome)" }
}
Check 'offline flag does NOT suppress a real sign-in when one does occur' {
    $seq = @( (New-Reading 0 200), (New-Reading 5150 200), (New-Reading 5150 200), (New-Reading 5150 200) )
    $r = Wait-SavActiveAccount -ExpectedAccountId 5150 -PreviousPids @(100) `
            -Probe (New-Probe $seq) -PollMilliseconds 1 -StableReads 3 -TimeoutSeconds 10 -TargetIsOfflineMode
    if ($r.Outcome -eq 'Completed') { $true } else { "got $($r.Outcome)" }
}
Check 'offline flag does not change IdentityMismatch detection' {
    $seq = @( (New-Reading 0 200), (New-Reading 9191 200), (New-Reading 9191 200), (New-Reading 9191 200) )
    $r = Wait-SavActiveAccount -ExpectedAccountId 1212 -PreviousPids @(100) `
            -Probe (New-Probe $seq) -PollMilliseconds 1 -StableReads 3 -TimeoutSeconds 10 -TargetIsOfflineMode
    if ($r.Outcome -eq 'IdentityMismatch') { $true } else { "got $($r.Outcome)" }
}
Check 'Get-SavSteamSelectedAccount reads the AutoLogin marker from a fixture' {
    # exercised through the parser, not the live file
    $t = New-Fixture -Count 5 -ActiveIndex 3
    $p = ConvertFrom-SavVdf -Text $t
    $sel = @($p['users'].Keys | Where-Object { (Get-SavLeaf $p['users'][$_] 'AutoLogin') -eq '1' })
    if ($sel.Count -eq 1 -and $sel[0] -eq (Fixture-Sid 3)) { $true } else { "selected $($sel.Count) accounts" }
}

Write-Host "`n=== F. Atomic write + recovery (synthetic files in temp) ===" -ForegroundColor Cyan

$tmpRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("sav-tests-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmpRoot -Force | Out-Null
try {
    Check 'backup produces an identical copy' {
        $f = Join-Path $tmpRoot 'loginusers.vdf'
        New-Fixture -Count 6 | Set-Content -LiteralPath $f -Encoding UTF8 -NoNewline
        $b = New-SavBackup -Path $f -BackupDir (Join-Path $tmpRoot 'backups')
        if ((Get-FileHash $f).Hash -eq (Get-FileHash $b).Hash) { $true } else { 'backup differs from source' }
    }
    Check 'restoring a backup recovers the original byte-for-byte' {
        $f = Join-Path $tmpRoot 'lu2.vdf'
        $orig = New-Fixture -Count 6 -ActiveIndex 1
        [IO.File]::WriteAllText($f, $orig)
        $b = New-SavBackup -Path $f -BackupDir (Join-Path $tmpRoot 'backups2')
        [IO.File]::WriteAllText($f, 'CORRUPTED')
        Copy-Item -LiteralPath $b -Destination $f -Force
        if ([IO.File]::ReadAllText($f) -eq $orig) { $true } else { 'restore mismatch' }
    }
    Check 'round-trip gate REJECTS a corrupted file (refuses to write)' {
        $f = Join-Path $tmpRoot 'bad.vdf'
        [IO.File]::WriteAllText($f, "`"users`"`n{`n`t`"123`"`n`t{`n`t`tnot-a-valid-line`n`t}`n}`n")
        $r = Test-SavVdfRoundTrip -Path $f
        if (-not $r.Ok) { $true } else { 'gate wrongly accepted a malformed file' }
    }
    Check 'round-trip gate ACCEPTS a well-formed fixture' {
        $f = Join-Path $tmpRoot 'good.vdf'
        [IO.File]::WriteAllText($f, (New-Fixture -Count 6))
        (Test-SavVdfRoundTrip -Path $f).Ok
    }
} finally { Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host "`n=== G. Putting the selection back (a throwaway registry key, never Steam's) ===" -ForegroundColor Cyan

$tmpKey = 'HKCU:\Software\SAV-tests-' + [Guid]::NewGuid().ToString('N')
New-Item -Path $tmpKey -Force | Out-Null
try {
    Check 'restoring brings back both values, and absent as absent' {
        Set-ItemProperty -LiteralPath $tmpKey -Name AutoLoginUser -Value 'alice' -Type String
        $before = Get-SavSelection -Key $tmpKey
        Set-ItemProperty -LiteralPath $tmpKey -Name AutoLoginUser -Value 'bob' -Type String
        Set-ItemProperty -LiteralPath $tmpKey -Name RememberPassword -Value 1 -Type DWord
        $ok = Restore-SavSelection -Previous $before -Key $tmpKey
        $now = Get-SavSelection -Key $tmpKey
        if ($ok -and $now.AutoLoginUser -eq 'alice' -and $null -eq $now.RememberPassword) { $true } else { 'a value was left behind' }
    }
    Check 'a restore that cannot happen is not reported as one' {
        $gone = $tmpKey + '-missing'
        $r = Restore-SavSelection -Previous ([pscustomobject]@{ AutoLoginUser = 'alice'; RememberPassword = 1 }) -Key $gone
        if ($r -eq $false -and -not (Test-Path -LiteralPath $gone)) { $true } else { "said $r" }
    }
} finally { Remove-Item -LiteralPath $tmpKey -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host "`n======================================================" -ForegroundColor Cyan
Write-Host ("  RESULT: {0} passed, {1} failed  (synthetic fixtures only)" -f $script:Pass, $script:Fail) `
    -ForegroundColor $(if ($script:Fail -eq 0) { 'Green' } else { 'Red' })
if ($script:Fail -gt 0) { $script:Failures | ForEach-Object { Write-Host "    - $_" -ForegroundColor Red } }
Write-Host "======================================================`n" -ForegroundColor Cyan
exit $(if ($script:Fail -eq 0) { 0 } else { 1 })
