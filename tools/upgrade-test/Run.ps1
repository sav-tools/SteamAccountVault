# 1.0.3 -> 1.0.4 upgrade, failed update with rollback, and uninstall, under
# the TEST identity (SteamAccountVaultUpdateTest). Installers run silently
# only, and update mode uses payloads whose program is a stand-in, so neither
# real build is ever started. The user's real install, data folder,
# registry keys and Steam login settings are compared by digest before and
# after; no value is printed.
# Run from the user's own PowerShell (it reads and writes HKCU and
# %LOCALAPPDATA%), after Build.ps1 -Work <folder>.
param([Parameter(Mandatory = $true)][string]$Work)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SetupBox.ps1')
$W = [IO.Path]::GetFullPath($Work)
$setupOld = Join-Path $W 'Setup-old.exe'
$setupNew = Join-Path $W 'Setup-new.exe'
$setupOldU = Join-Path $W 'Setup-old-u.exe'
$setupNewU = Join-Path $W 'Setup-new-u.exe'
$pOld = Join-Path $W 'p-old'
$pNew = Join-Path $W 'p-new'
$short = 'SteamAccountVaultUpdateTest'
$testInstall = Join-Path $env:LOCALAPPDATA "Programs\$short"
$testData = Join-Path $env:LOCALAPPDATA $short
$testUninst = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$short"
$testReg = "HKCU:\Software\$short"
$testMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'SAV Update Test'

$testLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'SAV Update Test.lnk'

# Written by the stand-in program when a setup starts it.
$trace = Join-Path $env:TEMP 'sav-upgrade-test-started.txt'
function Test-Started { $was = Test-Path -LiteralPath $trace; Remove-Item -LiteralPath $trace -ErrorAction SilentlyContinue; return $was }

$script:failed = $false
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host "PASS  $what" } else { Write-Host "FAIL  $what"; $script:failed = $true }
}
function Get-TreeDigest([string]$dir) {
    if (-not $dir -or -not (Test-Path -LiteralPath $dir)) { return 'absent' }
    $lines = foreach ($f in Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Sort-Object FullName) {
        $h = $null
        try {
            $s = [IO.File]::Open($f.FullName, 'Open', 'Read', 'ReadWrite,Delete')
            try { $h = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($s)) } finally { $s.Dispose() }
        } catch { $h = 'unreadable' }
        $f.FullName.Substring($dir.Length) + '|' + $f.Length + '|' + $h
    }
    $joined = [string]::Join("`n", @($lines))
    return [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($joined))).Replace('-', '').Substring(0, 16)
}
function Get-RegDigest([string]$path, [string[]]$names) {
    if (-not (Test-Path $path)) { return 'absent' }
    $k = Get-ItemProperty -Path $path
    $vals = foreach ($n in $names) { $n + '=' + [string]$k.$n }
    $joined = [string]::Join("`n", @($vals))
    return [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($joined))).Replace('-', '').Substring(0, 16)
}
# Relative path -> SHA-256 for every file under a folder.
function Get-FileMap([string]$dir) {
    $m = @{}
    foreach ($f in Get-ChildItem -LiteralPath $dir -Recurse -File -Force) {
        $m[$f.FullName.Substring($dir.Length + 1)] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
    }
    return $m
}
# The install folder must hold exactly the payload plus Uninstall.exe and the
# ownership marker: nothing missing, nothing extra, every byte the payload's.
function Test-InstallMatches([string]$payload) {
    $want = Get-FileMap $payload
    $have = Get-FileMap $testInstall
    $extra = @($have.Keys | Where-Object { -not $want.ContainsKey($_) -and $_ -ne 'Uninstall.exe' -and $_ -ne '.sav-install' })
    $missing = @($want.Keys | Where-Object { -not $have.ContainsKey($_) })
    $differ = @($want.Keys | Where-Object { $have.ContainsKey($_) -and $have[$_] -ne $want[$_] })
    $ok = ($extra.Count -eq 0 -and $missing.Count -eq 0 -and $differ.Count -eq 0 -and $have.ContainsKey('Uninstall.exe') -and $have.ContainsKey('.sav-install'))
    if (-not $ok) { Write-Host ("      extra {0} [{1}], missing {2}, differ {3}" -f $extra.Count, ($extra -join ', '), $missing.Count, $differ.Count) }
    return $ok
}
$realUninst = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SteamAccountVault'
$realInstall = $null
if (Test-Path $realUninst) { $realInstall = (Get-ItemProperty $realUninst).InstallLocation }
function Get-RealBaseline {
    [ordered]@{
        'real install files'   = (Get-TreeDigest $realInstall)
        'real data folder'     = (Get-TreeDigest (Join-Path $env:LOCALAPPDATA 'SteamAccountVault'))
        'real uninstall key'   = (Get-RegDigest $realUninst @('DisplayVersion', 'InstallLocation', 'DisplayName'))
        'real app key'         = (Get-RegDigest 'HKCU:\Software\SteamAccountVault' @('InstallDir', 'Version', 'UpdateResult'))
        'Steam login settings' = (Get-RegDigest 'HKCU:\Software\Valve\Steam' @('AutoLoginUser', 'RememberPassword'))
    }
}
# Everything a failed upgrade must leave alone.
function Get-State {
    $vals = { param($p) (Get-Item $p).GetValueNames() | Where-Object { $_ -ne 'UpdateResult' } | Sort-Object }
    [ordered]@{
        'program folder'  = (Get-TreeDigest $testInstall)
        'uninstall entry' = (Get-RegDigest $testUninst @(& $vals $testUninst))
        'app key'         = (Get-RegDigest $testReg @(& $vals $testReg))
        'Start menu'      = (Get-TreeDigest $testMenu)
        'desktop icon'    = $(if (Test-Path -LiteralPath $testLink) { (Get-FileHash -LiteralPath $testLink).Hash } else { 'none' })
        'data folder'     = (Get-TreeDigest $testData)
    }
}
function Get-SavPids { @(Get-Process -Name 'SteamAccountVault' -ErrorAction SilentlyContinue | ForEach-Object Id | Sort-Object) -join ',' }

# ------------------------------------------------------------ preconditions
foreach ($p in @($setupOld, $setupNew, $setupOldU, $setupNewU, $pOld, $pNew, "$pOld-u", "$pNew-u")) { if (-not (Test-Path -LiteralPath $p)) { throw "missing $p" } }
foreach ($p in @($testUninst, $testReg)) { if (Test-Path $p) { throw "test identity key present: $p -- remove it first" } }
foreach ($p in @($testInstall, $testMenu, $testLink)) { if (Test-Path -LiteralPath $p) { throw "test identity folder present: $p -- remove it first" } }
$dataExisted = Test-Path -LiteralPath $testData
$baseline = Get-RealBaseline
$pidsBefore = Get-SavPids
Write-Host ("baseline taken (digests only); real install " + $(if ($realInstall) { 'present' } else { 'absent' }) + "; test data folder existed before: $dataExisted")

$sentinels = [ordered]@{ 'upgrade-sentinel-accounts.db' = 'stand-in database bytes'; 'upgrade-sentinel-settings.json' = '{"Language":"ar","Theme":"light"}' }
$handle = $null
try {
    # ------------------------------------------------------- A. install 1.0.3
    $r = Start-Process -FilePath $setupOld -ArgumentList '/S' -Wait -PassThru
    Check ($r.ExitCode -eq 0) "A  1.0.3 installs silently (exit $($r.ExitCode))"
    $exe = Join-Path $testInstall 'SteamAccountVault.exe'
    Check ((Get-Item $exe).VersionInfo.FileVersion -like '1.0.3*') 'A  installed program is 1.0.3'
    Check ((Get-ItemProperty $testUninst).DisplayVersion -eq '1.0.3') 'A  uninstall entry says 1.0.3'
    Check ((Get-ItemProperty $testUninst).InstallLocation -eq $testInstall) 'A  InstallLocation is the default folder'
    Check (Test-InstallMatches $pOld) 'A  install folder is exactly the 1.0.3 payload'
    New-Item -ItemType Directory -Force -Path $testData | Out-Null
    foreach ($k in $sentinels.Keys) { [IO.File]::WriteAllText((Join-Path $testData $k), $sentinels[$k]) }

    # ------------------------------- B. upgrade refused while 1.0.3 is in use
    $before = Get-TreeDigest $testInstall
    $handle = [IO.File]::Open($exe, 'Open', 'Read', 'Read')
    $r = Start-Process -FilePath $setupNew -ArgumentList '/S' -Wait -PassThru
    $handle.Dispose(); $handle = $null
    Check ($r.ExitCode -eq 2) "B  1.0.4 refuses while the 1.0.3 program is in use (exit $($r.ExitCode), 2 expected)"
    Check ((Get-TreeDigest $testInstall) -eq $before) 'B  install folder unchanged by the refusal'
    Check ((Get-ItemProperty $testUninst).DisplayVersion -eq '1.0.3') 'B  uninstall entry still says 1.0.3'

    # ------------------------------------------- C. normal upgrade to 1.0.4
    $r = Start-Process -FilePath $setupNew -ArgumentList '/S' -Wait -PassThru
    Check ($r.ExitCode -eq 0) "C  1.0.4 installs over 1.0.3 (exit $($r.ExitCode))"
    Check ((Get-Item $exe).VersionInfo.FileVersion -like '1.0.4*') 'C  installed program is 1.0.4'
    Check ((Get-ItemProperty $testUninst).DisplayVersion -eq '1.0.4') 'C  uninstall entry says 1.0.4'
    Check ((Get-ItemProperty $testUninst).InstallLocation -eq $testInstall) 'C  InstallLocation unchanged'
    Check (Test-InstallMatches $pNew) 'C  install folder is exactly the 1.0.4 payload (new files present, nothing stale)'
    $ur = (Get-ItemProperty $testReg -ErrorAction SilentlyContinue).UpdateResult
    Check ($null -eq $ur) 'C  a normal install writes no update record'
    Check (Test-Path -LiteralPath (Join-Path $testMenu 'SAV Update Test.lnk')) 'C  Start menu shortcut present'
    $ok = $true; foreach ($k in $sentinels.Keys) { $f = Join-Path $testData $k; if (-not (Test-Path -LiteralPath $f) -or [IO.File]::ReadAllText($f) -ne $sentinels[$k]) { $ok = $false } }
    Check $ok 'C  data folder files unchanged by the upgrade'

    Check (-not (Test-Path -LiteralPath $testLink)) 'C  a silent upgrade adds no desktop shortcut'

    # ------------------------------------------------------- D. uninstall
    $r = Start-Process -FilePath (Join-Path $testInstall 'Uninstall.exe') -ArgumentList '/S' -Wait -PassThru
    for ($i = 0; $i -lt 30 -and (Test-Path $testUninst); $i++) { Start-Sleep -Seconds 1 }   # it re-launches itself from %TEMP%
    Start-Sleep -Seconds 2
    Check (-not (Test-Path $testUninst)) 'D  uninstall entry removed'
    Check (-not (Test-Path -LiteralPath $testInstall)) 'D  program folder removed'
    Check (-not (Test-Path -LiteralPath $testMenu)) 'D  Start menu folder removed'
    $ok = $true; foreach ($k in $sentinels.Keys) { $f = Join-Path $testData $k; if (-not (Test-Path -LiteralPath $f) -or [IO.File]::ReadAllText($f) -ne $sentinels[$k]) { $ok = $false } }
    Check $ok 'D  data folder files kept by the uninstall'

    # ------------- E. an update that fails part-way puts every old file back
    # The released payload's files, and update mode as SAV's updater runs it.
    # A folder stands where a file only the new version has must go, so that
    # one write fails after most of the new files are already in.
    function Get-NewOnly {
        $have = Get-FileMap $pOld
        @((Get-FileMap $pNew).Keys | Where-Object { -not $have.ContainsKey($_) } | Sort-Object)
    }
    $newOnly = @(Get-NewOnly)
    Check ($newOnly.Count -gt 0) "E  the new version has files the old one does not ($($newOnly -join ', '))"
    $r = Start-Process -FilePath $setupOldU -ArgumentList '/S' -Wait -PassThru
    Check ($r.ExitCode -eq 0 -and (Test-InstallMatches "$pOld-u")) 'E  1.0.3 files installed (stand-in program)'
    $blocker = Join-Path $testInstall $newOnly[0]
    New-Item -ItemType Directory -Path $blocker | Out-Null
    [IO.File]::WriteAllText((Join-Path $blocker 'keep.txt'), 'x'); [void](Test-Started)
    $before = Get-TreeDigest $testInstall
    $r = Start-Process -FilePath $setupNewU -ArgumentList '/S', '/UPDATE' -Wait -PassThru
    Start-Sleep -Seconds 2
    Check ($r.ExitCode -eq 5) "E  the failed update says so (exit $($r.ExitCode), 5 expected)"
    Check ((Get-TreeDigest $testInstall) -eq $before) 'E  program folder byte-identical to before the attempt'
    Check (Test-Started) 'E  everything is back, so the program is started again'
    Check ((Get-ItemProperty $testReg).UpdateResult -eq 'restored') 'E  the installer recorded "restored"'
    Check ((Get-ItemProperty $testUninst).DisplayVersion -eq '1.0.3') 'E  uninstall entry still says 1.0.3'
    Remove-Item -LiteralPath $blocker -Recurse -Force

    # ------------------- G. the same, failing AFTER the renamed file is written
    # E stops at that very file, so it cannot show that rollback removes it.
    # The installer packs the top folder first (capitals before lower case), then
    # the language folders; zh-Hant is the last of them. The lock also stops the
    # copy back of that one file, but it was never written, and the installer
    # can tell: the same bytes as the copy it took.
    $handle = [IO.File]::Open((Join-Path $testInstall 'zh-Hant\WindowsBase.resources.dll'), 'Open', 'Read', 'Read')
    $before = Get-TreeDigest $testInstall
    $seen = $false
    $p = Start-Process -FilePath $setupNewU -ArgumentList '/S', '/UPDATE' -PassThru
    while (-not $p.HasExited) { if (Test-Path -LiteralPath (Join-Path $testInstall $newOnly[0])) { $seen = $true }; Start-Sleep -Milliseconds 20 }
    $handle.Dispose(); $handle = $null
    Start-Sleep -Seconds 2
    Check $seen 'G  the renamed file was written before the failure'
    Check (Test-Started) 'G  everything is back, so the program is started again'
    Check ($p.ExitCode -eq 5) "G  the failed update says so (exit $($p.ExitCode), 5 expected)"
    Check ((Get-TreeDigest $testInstall) -eq $before) 'G  program folder byte-identical to before the attempt'
    Check ((Get-ItemProperty $testReg).UpdateResult -eq 'restored') 'G  the installer recorded "restored"'
    Check ((Get-ItemProperty $testUninst).DisplayVersion -eq '1.0.3') 'G  uninstall entry still says 1.0.3'

    # --------------- I. an upgrade BY HAND (no /UPDATE) that fails part-way
    # The files, the uninstaller, the mark, the registration, the shortcuts and
    # the data must all be what they were, wherever the failure comes.
    Remove-ItemProperty $testReg UpdateResult
    foreach ($at in @(@('cs\WindowsBase.resources.dll', 'early, in the first language folder'), @('zh-Hant\WindowsBase.resources.dll', 'late, in the last one'),
                      @('.sav-install', 'after all program files, at the ownership mark'), @('Uninstall.exe', 'last of all, at the uninstaller'))) {
        $before = Get-State
        $handle = [IO.File]::Open((Join-Path $testInstall $at[0]), 'Open', 'Read', 'Read')
        $seen = $false
        $p = Start-Process -FilePath $setupNewU -ArgumentList '/S' -PassThru
        while (-not $p.HasExited) { if (Test-Path -LiteralPath (Join-Path $testInstall $newOnly[0])) { $seen = $true }; Start-Sleep -Milliseconds 20 }
        $handle.Dispose(); $handle = $null
        Check ($seen -and $p.ExitCode -eq 5) "I  $($at[1]): new files were written, then it failed (exit $($p.ExitCode), 5 expected)"
        $after = Get-State
        foreach ($k in $before.Keys) { Check ($after[$k] -eq $before[$k]) "I  $($at[1]): $k as before" }
        Check ($null -eq (Get-ItemProperty $testReg).UpdateResult) "I  $($at[1]): no update record, since SAV did not start this"
    }

    # ------------------- J. a file that really cannot be put back is counted
    # A library is held only after it has been replaced, so the old one is gone
    # from the folder and the copy back fails.
    $handle = [IO.File]::Open((Join-Path $testInstall 'zh-Hant\WindowsBase.resources.dll'), 'Open', 'Read', 'Read'); $h2 = $null
    $victim = Join-Path $testInstall 'SAV.Core.dll'; $was = (Get-FileHash -LiteralPath $victim).Hash
    $p = Start-Process -FilePath $setupNewU -ArgumentList '/S', '/UPDATE' -PassThru; [void]$p.Handle
    $h2 = Wait-Replaced { $p.HasExited } $victim $was
    $said = Close-SetupBox $p
    if (-not $p.WaitForExit(60000)) { $p.Kill(); $p.WaitForExit() }
    $handle.Dispose(); $handle = $null; if ($h2) { $h2.Dispose() }
    Start-Sleep -Seconds 2
    Check ($null -ne $h2) 'J  a replaced program file was held open'
    Check ($p.ExitCode -eq 5 -and (Get-ItemProperty $testReg).UpdateResult -eq 'restore-failed') 'J  the installer recorded "restore-failed"'
    Check ($said -like "*could not be put back*so it was not started*To repair it*$setupNewU*") 'J  the silent update says so, and names the setup file that repairs it'
    Check (-not (Test-Started)) 'J  the program is not started'
    $r = Start-Process -FilePath $setupOldU -ArgumentList '/S' -Wait -PassThru
    Check ($r.ExitCode -eq 0 -and (Get-Item $victim).Length -gt 0 -and (Get-FileHash -LiteralPath $victim).Hash -eq $was) 'J  running the old setup again repairs it'
    Remove-Item -LiteralPath (Join-Path $testInstall $newOnly[0]) -ErrorAction SilentlyContinue

    # ------------------------------ F. the same update, with nothing in its way
    $r = Start-Process -FilePath $setupNewU -ArgumentList '/S', '/UPDATE' -Wait -PassThru
    Start-Sleep -Seconds 2
    Check ($r.ExitCode -eq 0) "F  the update installs (exit $($r.ExitCode))"
    Check (Test-InstallMatches "$pNew-u") 'F  install folder is exactly the 1.0.4 payload (nothing stale)'
    Check ((Get-ItemProperty $testReg).UpdateResult -eq 'installed:1.0.4') 'F  the installer recorded "installed:1.0.4"'
    $r = Start-Process -FilePath (Join-Path $testInstall 'Uninstall.exe') -ArgumentList '/S' -Wait -PassThru
    for ($i = 0; $i -lt 30 -and (Test-Path $testUninst); $i++) { Start-Sleep -Seconds 1 }
    Start-Sleep -Seconds 2
    Check (-not (Test-Path -LiteralPath $testInstall)) 'F  program folder removed by the uninstall'

    # ------------- H. desktop shortcut: new install, then an update over it
    # The pages, and everything that deletes data, are tested only in Windows
    # Sandbox (tools\installer-test); nothing here ever asks for that.
    $r = Start-Process -FilePath $setupNewU -ArgumentList '/S' -Wait -PassThru
    Check ($r.ExitCode -eq 0 -and (Test-Path -LiteralPath $testLink)) 'H  a new install creates the desktop shortcut'
    $lnk = (New-Object -ComObject WScript.Shell).CreateShortcut($testLink)
    Check ($lnk.TargetPath -eq $exe) 'H  it opens the installed program'
    $before = (Get-FileHash -LiteralPath $testLink).Hash
    $r = Start-Process -FilePath $setupNewU -ArgumentList '/S', '/UPDATE' -Wait -PassThru
    Start-Sleep -Seconds 2
    Check ($r.ExitCode -eq 0 -and (Get-FileHash -LiteralPath $testLink).Hash -eq $before) 'H  an update leaves it byte for byte'
    $r = Start-Process -FilePath (Join-Path $testInstall 'Uninstall.exe') -ArgumentList '/S' -Wait -PassThru
    for ($i = 0; $i -lt 30 -and (Test-Path $testUninst); $i++) { Start-Sleep -Seconds 1 }
    Start-Sleep -Seconds 2
    Check (-not (Test-Path -LiteralPath $testLink) -and -not (Test-Path -LiteralPath $testInstall)) 'H  the uninstall removes it'
}
finally {
    if ($handle) { $handle.Dispose() }
    Remove-Item -LiteralPath $trace -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath (Join-Path $testInstall 'Uninstall.exe')) {
        Start-Process -FilePath (Join-Path $testInstall 'Uninstall.exe') -ArgumentList '/S' -Wait | Out-Null
        Start-Sleep -Seconds 5
        Write-Host 'cleanup: test identity uninstalled after an aborted run'
    }
    # Remove only what this script created in the test data folder.
    foreach ($k in $sentinels.Keys) { Remove-Item -LiteralPath (Join-Path $testData $k) -ErrorAction SilentlyContinue }
    if (-not $dataExisted -and (Test-Path -LiteralPath $testData) -and -not (Get-ChildItem -LiteralPath $testData -Force)) { Remove-Item -LiteralPath $testData }
    if ((Test-Path $testReg) -and -not (Get-ItemProperty $testReg | Get-Member -MemberType NoteProperty | Where-Object Name -notlike 'PS*') -and -not (Get-ChildItem $testReg)) { Remove-Item $testReg }
}

# ------------------------------------------------ the user's real state
$after = Get-RealBaseline
foreach ($k in $baseline.Keys) { Check ($after[$k] -eq $baseline[$k]) "R  $k unchanged" }
Check ((Get-SavPids) -eq $pidsBefore) 'R  no SAV process started or stopped'
Check (-not (Test-Path $testUninst) -and -not (Test-Path -LiteralPath $testInstall)) 'R  no test identity left installed'
if ($script:failed) { Write-Host 'UPGRADE TEST: FAILED'; exit 1 } else { Write-Host 'UPGRADE TEST: ALL PASS'; exit 0 }
