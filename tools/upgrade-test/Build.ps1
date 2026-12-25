# Builds the TEST-IDENTITY installers for the 1.0.3 -> 1.0.4 upgrade test:
#   old: the released 1.0.3's own installer script (from -OldRef) over the
#        RELEASED 1.0.3 portable payload (-OldZip);
#   new: the current installer script over the candidate's portable payload
#        (-NewZip), with the candidate's own generated lists.
# The old payload must be the released file, not a rebuild: 1.0.4 changes the
# .NET runtime, one runtime file carries its build number in its name, and two
# builds made with the same SDK can never show what an upgrade leaves behind.
#
# A second pair (old-u, new-u) is identical except that the program itself is
# a stand-in that does nothing. Update mode starts the program when it is
# done, and a released build started here would open the user's real data.
#
# Touches no registry and nothing under %LOCALAPPDATA%; writes only to -Work.
# Needs NSIS in .tools\. Then run Run.ps1 -Work <same folder> from a normal
# PowerShell.
param(
    [Parameter(Mandatory = $true)][string]$Work,
    [Parameter(Mandatory = $true)][string]$OldZip,
    [Parameter(Mandatory = $true)][string]$NewZip,
    [string]$OldRef = 'v1.0.3',
    [string]$OldVersion = '1.0.3',
    [string]$NewVersion = '1.0.4'
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$W = [IO.Path]::GetFullPath($Work)
$short = 'SteamAccountVaultUpdateTest'
$appName = 'SAV Update Test'
$makensis = Join-Path $repo '.tools\nsis\nsis-3.13\makensis.exe'
if (Test-Path $W) { throw "$W exists; remove it first" }
New-Item -ItemType Directory $W | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem

# A minimal tree from a git ref: the installer folder, the icon and LICENSE,
# which the script references as ..\src\... and ..\LICENSE.
function New-Tree([string]$ref, [string]$dir) {
    $z = Join-Path $W ("tree-" + (Split-Path $dir -Leaf) + '.zip')
    & git -C $repo archive --format=zip -o $z $ref installer LICENSE src/SAV.Desktop/Assets
    if ($LASTEXITCODE -ne 0) { throw "git archive $ref failed" }
    [IO.Compression.ZipFile]::ExtractToDirectory($z, $dir)
    return (Join-Path $dir 'installer')
}
function Write-List([string]$payload, [string]$file, [string]$fileLine, [string]$dirLine) {
    $full = (Resolve-Path $payload).Path
    $m = @('; generated for the upgrade test')
    foreach ($f in Get-ChildItem -LiteralPath $full -Recurse -File) { $m += ($fileLine -f $f.FullName.Substring($full.Length + 1)) }
    foreach ($d in (Get-ChildItem -LiteralPath $full -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending)) { $m += ($dirLine -f $d.FullName.Substring($full.Length + 1)) }
    [IO.File]::WriteAllLines($file, $m, (New-Object Text.UTF8Encoding $false))
}
# Compressing one installer takes most of a minute, so they are all started
# first and checked together at the end.
$script:setups = @()
function Start-Setup([string]$version, [string]$payload, [string]$scriptDir, [string]$name) {
    $out = Join-Path $W $name
    $p = Start-Process -FilePath $makensis -NoNewWindow -PassThru -RedirectStandardOutput "$out.log" -ArgumentList `
        '-V2', "-DVERSION=$version", "`"-DSOURCE=$payload`"", "`"-DOUTFILE=$out`"", "-DSHORTNAME=$short", "`"-DAPPNAME=$appName`"", "`"$(Join-Path $scriptDir 'SAV_Setup.nsi')`""
    [void]$p.Handle   # or ExitCode is empty afterwards
    $script:setups += @{ Name = $name; Out = $out; Payload = $payload; Process = $p }
}
function Wait-Setups {
    foreach ($s in $script:setups) {
        $s.Process.WaitForExit()
        if ($s.Process.ExitCode -ne 0 -or -not (Test-Path $s.Out)) { throw "$($s.Name) build failed: $(Get-Content "$($s.Out).log" -Raw)" }
        '{0}: {1:N0} bytes, payload {2} files' -f $s.Name, (Get-Item $s.Out).Length, @(Get-ChildItem $s.Payload -Recurse -File).Count
    }
}

$pOld = Join-Path $W 'p-old'; [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $OldZip).Path, $pOld)
$pNew = Join-Path $W 'p-new'; [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path $NewZip).Path, $pNew)
foreach ($pair in @(@($pOld, $OldVersion), @($pNew, $NewVersion))) {
    $v = (Get-Item (Join-Path $pair[0] 'SteamAccountVault.exe')).VersionInfo.FileVersion
    if ($v -notlike "$($pair[1])*") { throw "$($pair[0]) holds $v, not $($pair[1])" }
}
$sOld = New-Tree $OldRef (Join-Path $W 't-old')
$sNew = New-Tree 'HEAD' (Join-Path $W 't-new')
$del = 'Delete "$INSTDIR\{0}"'; $rmd = 'RMDir "$INSTDIR\{0}"'
$prf = '!insertmacro PruneIfNew "{0}"'; $prd = '!insertmacro PruneDirIfNew "{0}"'
Write-List $pOld (Join-Path $sOld 'uninstall-files.nsh') $del $rmd
Write-List $pOld (Join-Path $sOld 'rollback-prune.nsh') $prf $prd
& (Join-Path $repo 'tools\Write-ProgramLists.ps1') -Payload $pNew -Installer $sNew
foreach ($l in 'program-files.nsh', 'program-dirs.nsh') {
    $rcList = Get-Content (Join-Path $repo "installer\$l") | Where-Object { $_ -notmatch '^;' } | Sort-Object
    $myList = Get-Content (Join-Path $sNew $l) | Where-Object { $_ -notmatch '^;' } | Sort-Object
    if (Compare-Object $rcList $myList) { throw "the candidate's $l does not match the candidate payload" }
}

Start-Setup $OldVersion $pOld $sOld 'Setup-old.exe'
Start-Setup $NewVersion $pNew $sNew 'Setup-new.exe'

# The stand-in program: a silent NSIS file that starts, leaves a trace of that, and ends.
foreach ($k in 'old', 'new') {
    $nsi = Join-Path $W "standin-$k.nsi"; $exe = Join-Path $W "standin-$k.exe"
    [IO.File]::WriteAllText($nsi, "Name `"stand-in $k`"`r`nOutFile `"$exe`"`r`nSilentInstall silent`r`nRequestExecutionLevel user`r`nSection`r`nFileOpen `$0 `"`$TEMP\sav-upgrade-test-started.txt`" w`r`nFileClose `$0`r`nSectionEnd`r`n")
    & $makensis $nsi | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'stand-in build failed' }
    $p = Join-Path $W "p-$k-u"
    Copy-Item -LiteralPath (Join-Path $W "p-$k") -Destination $p -Recurse
    Copy-Item -LiteralPath $exe -Destination (Join-Path $p 'SteamAccountVault.exe') -Force
}
Start-Setup $OldVersion (Join-Path $W 'p-old-u') $sOld 'Setup-old-u.exe'
Start-Setup $NewVersion (Join-Path $W 'p-new-u') $sNew 'Setup-new-u.exe'
Wait-Setups

$o = Get-ChildItem $pOld -Recurse -File | ForEach-Object { $_.FullName.Substring($pOld.Length + 1) }
$n = Get-ChildItem $pNew -Recurse -File | ForEach-Object { $_.FullName.Substring($pNew.Length + 1) }
'only in old: ' + ((@($o | Where-Object { $n -notcontains $_ })) -join ', ')
'only in new: ' + ((@($n | Where-Object { $o -notcontains $_ })) -join ', ')
