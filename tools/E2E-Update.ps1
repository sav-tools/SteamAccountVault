# End-to-end update test in an ISOLATED test identity.
#
# Builds two test-identity versions of SAV (1.0.3 and 1.0.4) from the
# COMMITTED tree (or 1.0.3 from -OldRef, the released code, with the SDK it
# was released with: -OldSdk 10.0.404), signs 1.0.4 with a throwaway test key, installs 1.0.3 under
# its own name, folder, registry keys and data folder, and lets the test build
# update itself through the real card commands and the real installer.
#
# Scenarios, in order:
#   C  tampered package  -> refused, nothing installed
#   B  locked file       -> installer fails, previous files restored, "NotApplied"
#   A  clean update      -> 1.0.4 installed and running, "Succeeded"
# After each: the test identity's data files are byte-compared, and the
# user's REAL install, data folder and Steam registry values are compared
# against a baseline taken before anything ran.
#
# The test build always runs on the mock Steam adapter (AppIdentity.IsTestBuild),
# so nothing here reads or writes Steam. Run it from the user's own shell:
# it installs into %LOCALAPPDATA% and HKCU, which the agent sandbox cannot see.
#
# Keep this file ASCII (Windows PowerShell 5.1 reads BOM-less scripts as ANSI).

# Two stages, because they need different views of the machine:
#   -Stage build -Work <dir>  builds and signs into <dir>. Needs the .NET SDK;
#                             touches nothing outside <dir>.
#   -Stage run   -Work <dir>  installs and runs the scenarios, from the user's
#                             own shell (it installs into %LOCALAPPDATA% and HKCU).
# <dir> must be outside any git working tree and visible to both.
param(
    [Parameter(Mandatory = $true)][ValidateSet('build', 'run')][string]$Stage,
    [Parameter(Mandatory = $true)][string]$Work,
    [string]$OldRef = 'HEAD',
    [string]$OldSdk = '',
    [switch]$KeepFolder
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'upgrade-test\SetupBox.ps1')
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
$makensis = Join-Path $root '.tools\nsis\nsis-3.13\makensis.exe'

$short = 'SteamAccountVaultUpdateTest'
$appName = 'SAV Update Test'
$testInstall = Join-Path $env:LOCALAPPDATA "Programs\$short"
$testData = Join-Path $env:LOCALAPPDATA $short
$testUninst = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$short"
$testReg = "HKCU:\Software\$short"

$T = $Work
$results = New-Object System.Collections.Generic.List[string]
function Note([string]$s) { Write-Host $s; $results.Add($s) }
function Check([bool]$ok, [string]$what) {
    if ($ok) { Note "PASS  $what" } else { Note "FAIL  $what"; $script:failed = $true }
}
$failed = $false

# ================================================================ build stage
if ($Stage -eq 'build') {
    if (Test-Path -LiteralPath $T) { throw "$T already exists; give a new folder" }
    $dirty = @(& git -C $root status --porcelain --untracked-files=no)
    if ($dirty.Count -gt 0) { throw 'commit first: the E2E builds the committed tree' }
    New-Item -ItemType Directory -Force -Path $T | Out-Null
    # ----------------------------------------------------------- build tools
    $src = Join-Path $T 'src'
    & git -C $root archive --format=zip -o (Join-Path $T 'src.zip') HEAD
    Expand-Archive -LiteralPath (Join-Path $T 'src.zip') -DestinationPath $src
    $commit = (& git -C $root rev-parse --short HEAD)
    Note "building commit $commit in a temporary folder"

    # The old version's tree: its own code and its own installer script.
    $newSrc = $src
    $oldSrc = $src
    if ($OldRef -ne 'HEAD') {
        $oldSrc = Join-Path $T 'src-old'
        & git -C $root archive --format=zip -o (Join-Path $T 'src-old.zip') $OldRef
        if ($LASTEXITCODE -ne 0) { throw "cannot archive $OldRef" }
        Expand-Archive -LiteralPath (Join-Path $T 'src-old.zip') -DestinationPath $oldSrc
        Note "old version built from $(& git -C $root rev-parse --short "$OldRef^{commit}"), SDK $(if ($OldSdk) { $OldSdk } else { 'as for the new one' })"
        # dotnet reads global.json from the current folder, so the publish
        # below runs from inside each tree.
        if ($OldSdk) { [IO.File]::WriteAllText((Join-Path $oldSrc 'global.json'), '{ "sdk": { "version": "' + $OldSdk + '", "rollForward": "disable" } }') }
    }

    & $dotnet build (Join-Path $src 'tools\SAV.ReleaseSigner') -c Release --nologo -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'signer build failed' }
    $signer = Join-Path $src 'tools\SAV.ReleaseSigner\bin\Release\net10.0-windows\sav-release-signer.exe'

    $keyDir = Join-Path $T 'key'; New-Item -ItemType Directory -Force -Path $keyDir | Out-Null
    $key = Join-Path $keyDir 'e2e-test.p8'
    & $signer keygen --out $key --insecure-test-key | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'test key generation failed' }
    $releases = Join-Path $T 'releases'; New-Item -ItemType Directory -Force -Path $releases | Out-Null
    $trust = Join-Path $T 'TestIdentityTrust.cs'
    & $signer test-trust --key $key --releases $releases --out $trust | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'test trust generation failed' }

    function Build-TestVersion([string]$v, [string]$src) {
        $out = Join-Path $T "publish-$v"
        Push-Location $src
        & $dotnet publish (Join-Path $src 'src\SAV.Desktop\SAV.Desktop.csproj') -c Release -r win-x64 --self-contained true `
            -p:DebugType=none -p:SavTestIdentity=true "-p:SavTestTrustFile=$trust" "-p:Version=$v" -o $out --nologo -v q | Out-Null
        Pop-Location
        if ($LASTEXITCODE -ne 0) { throw "publish $v failed" }
        $product = (Get-Item (Join-Path $out 'SteamAccountVault.exe')).VersionInfo.ProductName
        if ($product -notlike '*TEST BUILD*') { throw "build $v is not a test-identity build" }
        Copy-Item (Join-Path $src 'docs\KNOWN_LIMITATIONS.md') $out
        # A file only the newer version has, so scenario B2 can make one write
        # fail without any lock that would also block the restore.
        if ($v -eq '1.0.4') { Set-Content -LiteralPath (Join-Path $out 'E2E-ONLY-IN-1.0.4.txt') -Value 'new in 1.0.4' -Encoding ASCII }
        $full = (Resolve-Path $out).Path
        $m = @('; generated for the E2E test')
        foreach ($f in Get-ChildItem -LiteralPath $out -Recurse -File) { $m += ('Delete "$INSTDIR\' + $f.FullName.Substring($full.Length + 1) + '"') }
        foreach ($d in (Get-ChildItem -LiteralPath $out -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending)) {
            $m += ('RMDir "$INSTDIR\' + $d.FullName.Substring($full.Length + 1) + '"')
        }
        [IO.File]::WriteAllLines((Join-Path $src 'installer\uninstall-files.nsh'), $m, (New-Object Text.UTF8Encoding $false))
        $pr = @('; generated for the E2E test')
        foreach ($f in Get-ChildItem -LiteralPath $out -Recurse -File) { $pr += ('!insertmacro PruneIfNew "' + $f.FullName.Substring($full.Length + 1) + '"') }
        foreach ($d in (Get-ChildItem -LiteralPath $out -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending)) {
            $pr += ('!insertmacro PruneDirIfNew "' + $d.FullName.Substring($full.Length + 1) + '"')
        }
        [IO.File]::WriteAllLines((Join-Path $src 'installer\rollback-prune.nsh'), $pr, (New-Object Text.UTF8Encoding $false))
        # The two lists above are what installers up to 1.0.3 are built with;
        # the current one uses these.
        & (Join-Path $root 'tools\Write-ProgramLists.ps1') -Payload $out -Installer (Join-Path $src 'installer')
        $setup = Join-Path $T "SAV_v${v}_Setup.exe"
        & $makensis "/DVERSION=$v" "/DSOURCE=$out" "/DOUTFILE=$setup" "/DSHORTNAME=$short" "/DAPPNAME=$appName" `
            (Join-Path $src 'installer\SAV_Setup.nsi') | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "installer $v failed" }
        $zip = Join-Path $T "SAV_v${v}_Portable_win-x64.zip"
        Compress-Archive -Path "$out\*" -DestinationPath $zip
        return $setup
    }
    $oldSetup = Build-TestVersion '1.0.3' $oldSrc
    $newSetup = Build-TestVersion '1.0.4' $newSrc
    foreach ($v in '1.0.3', '1.0.4') {
        $rc = Get-Content (Join-Path $T "publish-$v\SteamAccountVault.runtimeconfig.json") -Raw | ConvertFrom-Json
        Note "test build $v runs on .NET $(@($rc.runtimeOptions.includedFrameworks)[0].version)"
    }

    # Publish 1.0.4 as a signed release in the local release folder.
    $rel = Join-Path $releases 'v1.0.4'; New-Item -ItemType Directory -Force -Path $rel | Out-Null
    Copy-Item $newSetup $rel
    Copy-Item (Join-Path $T 'SAV_v1.0.4_Portable_win-x64.zip') $rel
    Set-Content -LiteralPath (Join-Path $T 'en.txt') -Value 'E2E test release (synthetic).' -Encoding ASCII
    [IO.File]::WriteAllText((Join-Path $T 'ar.txt'), 'E2E (ar) synthetic', (New-Object Text.UTF8Encoding $false))
    & $signer manifest --version 1.0.4 --dir $rel --notes-en (Join-Path $T 'en.txt') --notes-ar (Join-Path $T 'ar.txt') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'manifest failed' }
    & $signer sign --allow-test-key --key $key --manifest (Join-Path $rel 'sav-release.json') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'signing failed' }
    Note 'built 1.0.3 and 1.0.4 test builds; 1.0.4 signed with the throwaway test key'
    Write-Host "build stage complete"
    exit 0
}

# ================================================================== run stage
# ------------------------------------------------------------ preconditions
foreach ($p in @($testInstall, $testData)) {
    if (Test-Path -LiteralPath $p) { throw "leftover test identity at $p; remove it (it belongs to an earlier E2E run) and retry" }
}
if (Test-Path $testUninst) { throw "leftover test uninstall key $testUninst; remove it and retry" }

# ------------------------------------------------------ baseline of the REAL
function Get-TreeDigest([string]$dir) {
    if (-not $dir -or -not (Test-Path -LiteralPath $dir)) { return 'absent' }
    $lines = foreach ($f in Get-ChildItem -LiteralPath $dir -Recurse -File | Sort-Object FullName) {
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
$realUninst = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SteamAccountVault'
$realInstall = $null
if (Test-Path $realUninst) { $realInstall = (Get-ItemProperty $realUninst).InstallLocation }
function Get-RealBaseline {
    [ordered]@{
        'real install files'   = (Get-TreeDigest $realInstall)
        'real data folder'     = (Get-TreeDigest (Join-Path $env:LOCALAPPDATA 'SteamAccountVault'))
        'real uninstall key'   = (Get-RegDigest $realUninst @('DisplayVersion', 'InstallLocation', 'DisplayName'))
        'real app key'         = (Get-RegDigest 'HKCU:\Software\SteamAccountVault' @('InstallDir', 'Version'))
        'Steam login settings' = (Get-RegDigest 'HKCU:\Software\Valve\Steam' @('AutoLoginUser', 'RememberPassword'))
    }
}
$baseline = Get-RealBaseline
Note ("baseline taken (digests only, no values printed); real install " + $(if ($realInstall) { 'present' } else { 'absent' }))

New-Item -ItemType Directory -Force -Path $T | Out-Null
try {
    $oldSetup = Join-Path $T 'SAV_v1.0.3_Setup.exe'
    $rel = Join-Path $T 'releases\v1.0.4'
    if (-not (Test-Path -LiteralPath $oldSetup) -or -not (Test-Path -LiteralPath (Join-Path $rel 'sav-release.json.sig'))) {
        throw "run the build stage into $T first"
    }


    # --------------------------------------------------------- install 1.0.3
    $p = Start-Process -FilePath $oldSetup -ArgumentList '/S' -PassThru -Wait
    Check ($p.ExitCode -eq 0) "test 1.0.3 installs (exit $($p.ExitCode))"
    $exe = Join-Path $testInstall 'SteamAccountVault.exe'
    Check ((Get-Item $exe).VersionInfo.ProductVersion -like '1.0.3*') 'test install runs 1.0.3'

    # Stand-ins for the user's data in the TEST data folder.
    New-Item -ItemType Directory -Force -Path $testData | Out-Null
    $sentinels = @{ 'accounts.db.bak.1' = 'backup bytes'; 'demo.settings.json' = '{"Language":"ar","Theme":"light","UseWindowsHello":false,"ViewMode":1,"CheckForUpdatesDaily":false}'; 'notes-sentinel.txt' = 'keep me' }
    foreach ($k in $sentinels.Keys) { [IO.File]::WriteAllText((Join-Path $testData $k), $sentinels[$k]) }
    function Check-Sentinels([string]$when) {
        $ok = $true
        foreach ($k in $sentinels.Keys) {
            $f = Join-Path $testData $k
            if (-not (Test-Path -LiteralPath $f) -or [IO.File]::ReadAllText($f) -ne $sentinels[$k]) { $ok = $false }
        }
        Check $ok "test data files unchanged ($when)"
    }

    function Stop-TestSav {
        Get-Process -Name SteamAccountVault -ErrorAction SilentlyContinue |
            Where-Object { try { $_.Path -eq $exe } catch { $false } } |
            ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }
    }
    function Run-Update([int]$seconds) {
        Remove-Item -LiteralPath (Join-Path $testData 'e2e-outcome.txt') -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath (Join-Path $testData 'e2e-log.txt') -ErrorAction SilentlyContinue
        $sav = Start-Process -FilePath $exe -ArgumentList '--e2e-update' -PassThru
        $deadline = (Get-Date).AddSeconds($seconds)
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500
            $o = Join-Path $testData 'e2e-outcome.txt'
            if (Test-Path -LiteralPath $o) {
                $t = [IO.File]::ReadAllText($o)
                if ($t -match '^(Succeeded|NotApplied|Unknown)') { return @{ Outcome = $t; Log = (Get-Content (Join-Path $testData 'e2e-log.txt') -ErrorAction SilentlyContinue) } }
            }
            $log = Join-Path $testData 'e2e-log.txt'
            if ((Test-Path -LiteralPath $log) -and -not $sav.HasExited -and ((Get-Content $log) -match 'phase=(DownloadFailed|Invalid|Error|Offline|HandoffFailed)')) {
                return @{ Outcome = 'none'; Log = (Get-Content $log); StillRunning = $true }
            }
        }
        return @{ Outcome = 'timeout'; Log = (Get-Content (Join-Path $testData 'e2e-log.txt') -ErrorAction SilentlyContinue) }
    }

    # ---------------------------------------- C: tampered package is refused
    $goodSetup = Join-Path $T 'good-setup.bin'
    Copy-Item (Join-Path $rel 'SAV_v1.0.4_Setup.exe') $goodSetup
    $bytes = [IO.File]::ReadAllBytes((Join-Path $rel 'SAV_v1.0.4_Setup.exe'))
    $bytes[$bytes.Length - 1] = $bytes[$bytes.Length - 1] -bxor 0xFF
    [IO.File]::WriteAllBytes((Join-Path $rel 'SAV_v1.0.4_Setup.exe'), $bytes)
    $r = Run-Update 120
    Stop-TestSav
    Check (($r.Log -join ' ') -match 'downloaded phase=DownloadFailed') 'C: tampered installer is refused after download'
    Check ((Get-Item $exe).VersionInfo.ProductVersion -like '1.0.3*') 'C: still 1.0.3'
    Check (-not (Test-Path (Join-Path $testData 'updates\SAV_v1.0.4_Setup.exe'))) 'C: nothing staged'
    Copy-Item $goodSetup (Join-Path $rel 'SAV_v1.0.4_Setup.exe') -Force
    Check-Sentinels 'C'

    # ------------------------------ B: installer fails part-way, rolls back
    $before = Get-TreeDigest $testInstall
    $locked = [IO.File]::Open((Join-Path $testInstall 'KNOWN_LIMITATIONS.md'), 'Open', 'Read', 'Read')
    try { $r = Run-Update 180 } finally { $locked.Dispose() }
    Stop-TestSav
    Note ("B: log: " + (($r.Log | ForEach-Object { ($_ -split ' ', 2)[1] }) -join ' | '))
    # The lock is held for the whole attempt, so the copy back also meets it.
    # That file was never written, and since 1.0.4 the installer can tell (the
    # same bytes as its copy), so it records "restored". The folder check below
    # shows the files really are the old ones. "restore-failed" is B3.
    Check ($r.Outcome -like 'NotApplied running=1.0.3 * record=restored') "B: next start reports NotApplied from the installer's restored record ($($r.Outcome))"
    Check ((Get-Item $exe).VersionInfo.ProductVersion -like '1.0.3*') 'B: 1.0.3 files are back'
    Check ((Get-TreeDigest $testInstall) -eq $before) 'B: program folder byte-identical to before the attempt'
    Check ((Get-ItemProperty $testUninst).DisplayVersion -eq '1.0.3') 'B: registered version still 1.0.3'
    Check ($null -eq (Get-ItemProperty "HKCU:\Software\$short" -Name UpdateResult -ErrorAction SilentlyContinue)) 'B: installer record consumed'
    Check-Sentinels 'B'

    # ------------- B2: a write fails with nothing locked; the restore succeeds
    # A folder stands where 1.0.4's new file must go, so that one write fails.
    # The copy back has nothing in its way, so the installer records
    # "restored" and SAV must say the update was not applied.
    $blocker = Join-Path $testInstall 'E2E-ONLY-IN-1.0.4.txt'
    New-Item -ItemType Directory -Path $blocker | Out-Null
    $before = Get-TreeDigest $testInstall
    $r = Run-Update 180
    Stop-TestSav
    Note ("B2: log: " + (($r.Log | ForEach-Object { ($_ -split ' ', 2)[1] }) -join ' | '))
    Check ($r.Outcome -like 'NotApplied running=1.0.3 * record=restored') "B2: next start reports NotApplied from the installer's restored record ($($r.Outcome))"
    Check ((Get-Item $exe).VersionInfo.ProductVersion -like '1.0.3*') 'B2: 1.0.3 files are back'
    Check ((Get-TreeDigest $testInstall) -eq $before) 'B2: program folder byte-identical to before the attempt'
    Check ((Get-ItemProperty $testUninst).DisplayVersion -eq '1.0.3') 'B2: registered version still 1.0.3'
    Remove-Item -LiteralPath $blocker -Recurse -Force
    Check-Sentinels 'B2'

    # ------ B3: the old version cannot be put back: SAV must stay closed
    # One library is held as soon as it has been replaced, so the rollback is not
    # complete. The setup must say so although it is silent, name the file that
    # repairs it (the one SAV downloaded, which the user has never seen), and not
    # start SAV. That file must then really repair it.
    $lib = Join-Path $testInstall 'SAV.Core.dll'; $was = (Get-FileHash -LiteralPath $lib).Hash
    $staged = Join-Path $testData 'updates\SAV_v1.0.4_Setup.exe'
    $locked = [IO.File]::Open((Join-Path $testInstall 'zh-Hant\WindowsBase.resources.dll'), 'Open', 'Read', 'Read'); $h2 = $null; $said = ''; $setup = $null
    try {
        [void](Start-Process -FilePath $exe -ArgumentList '--e2e-update' -PassThru)
        $until = (Get-Date).AddSeconds(120)
        $h2 = Wait-Replaced { (Get-Date) -gt $until } $lib $was
        $setup = Get-Process | Where-Object { try { $_.Path -eq $staged } catch { $false } } | Select-Object -First 1
        if ($setup) { [void]$setup.Handle; $said = Close-SetupBox $setup; if (-not $setup.WaitForExit(60000)) { $setup.Kill() } }
    } finally { $locked.Dispose(); if ($h2) { $h2.Dispose() } }
    Start-Sleep -Seconds 6
    $running = @(Get-Process -Name SteamAccountVault -ErrorAction SilentlyContinue | Where-Object { try { $_.Path -eq $exe } catch { $false } }).Count
    Check ($null -ne $h2 -and $null -ne $setup -and $setup.ExitCode -eq 5) 'B3: SAV started the update, which failed with a replaced file held open'
    Check ((Get-ItemProperty "HKCU:\Software\$short").UpdateResult -eq 'restore-failed') 'B3: the installer recorded "restore-failed"'
    Check ($said -like "*could not be put back*so it was not started*To repair it*$staged*") 'B3: the silent update says so, and names the setup file SAV downloaded'
    Check ($running -eq 0) 'B3: SAV is not started again'
    $p = Start-Process -FilePath $staged -ArgumentList '/S' -PassThru -Wait
    Check ($p.ExitCode -eq 0 -and (Get-Item $exe).VersionInfo.ProductVersion -like '1.0.4*' -and (Get-FileHash -LiteralPath $lib).Hash -ne $was) 'B3: that file repairs the installation'
    $r = Run-Update 60
    Stop-TestSav
    Check ($r.Outcome -like 'Unknown running=1.0.4 *') "B3: SAV starts again, and claims no success for that update ($($r.Outcome))"
    Check-Sentinels 'B3'
    # Back to 1.0.3 for the clean update.
    Start-Process -FilePath (Join-Path $testInstall 'Uninstall.exe') -ArgumentList '/S' -Wait
    for ($i = 0; $i -lt 30 -and (Test-Path -LiteralPath $testInstall); $i++) { Start-Sleep -Seconds 1 }
    $p = Start-Process -FilePath $oldSetup -ArgumentList '/S' -PassThru -Wait
    if ($p.ExitCode -ne 0 -or (Get-Item $exe).VersionInfo.ProductVersion -notlike '1.0.3*') { throw '1.0.3 did not install again' }

    # ------------------------------------------------- A: a clean update
    $r = Run-Update 180
    Stop-TestSav
    Note ("A: log: " + (($r.Log | ForEach-Object { ($_ -split ' ', 2)[1] }) -join ' | '))
    Check ($r.Outcome -like 'Succeeded running=1.0.4*') "A: next start reports Succeeded ($($r.Outcome))"
    Check ((Get-Item $exe).VersionInfo.ProductVersion -like '1.0.4*') 'A: 1.0.4 is installed'
    Check ((Get-ItemProperty $testUninst).DisplayVersion -eq '1.0.4') 'A: registered version 1.0.4'
    Check (-not (Test-Path (Join-Path $testData 'updates\pending-update.json'))) 'A: update note consumed'
    Check ($null -eq (Get-ItemProperty "HKCU:\Software\$short" -Name UpdateResult -ErrorAction SilentlyContinue)) 'A: installer record consumed'
    Check (@(Get-ChildItem (Join-Path $testData 'updates') -Filter 'SAV_v*' -ErrorAction SilentlyContinue).Count -eq 0) 'A: staged packages removed'
    Check-Sentinels 'A'

    # ----------------------------------------------------- uninstall the test
    Stop-TestSav
    $u = Start-Process -FilePath (Join-Path $testInstall 'Uninstall.exe') -ArgumentList '/S' -PassThru -Wait
    Start-Sleep -Seconds 3   # the NSIS uninstaller re-launches itself from %TEMP%
    Check (-not (Test-Path $testUninst)) 'test identity uninstalled'
}
finally {
    # Whatever happened above, leave no test identity behind. Every path here
    # is the TEST identity's own (its short name is fixed at the top).
    if (Test-Path -LiteralPath (Join-Path $testInstall 'Uninstall.exe')) {
        if (Get-Command Stop-TestSav -ErrorAction SilentlyContinue) { Stop-TestSav }
        Start-Process -FilePath (Join-Path $testInstall 'Uninstall.exe') -ArgumentList '/S' -Wait | Out-Null
        Start-Sleep -Seconds 3
        Note 'cleanup: test identity uninstalled after an aborted run'
    }
    if ((Test-Path -LiteralPath $testInstall) -and $testInstall -like "*\Programs\$short") {
        Remove-Item -LiteralPath $testInstall -Recurse -Force -ErrorAction SilentlyContinue
    }
    foreach ($k in "HKCU:\Software\$short", $testUninst) { if (Test-Path $k) { Remove-Item $k -Recurse -Force -ErrorAction SilentlyContinue } }
    $after = Get-RealBaseline
    foreach ($k in $baseline.Keys) { Check ($baseline[$k] -eq $after[$k]) "unchanged: $k" }
    if (Test-Path -LiteralPath $testData) { Remove-Item -LiteralPath $testData -Recurse -Force -ErrorAction SilentlyContinue }
    if (-not $KeepFolder) { Remove-Item -LiteralPath $T -Recurse -Force -ErrorAction SilentlyContinue }
    $report = Join-Path $root 'e2e-update-result.txt'
    [IO.File]::WriteAllLines($report, $results.ToArray(), (New-Object Text.UTF8Encoding $false))
    Write-Host "report: $report"
}
if ($failed) { exit 1 } else { exit 0 }
