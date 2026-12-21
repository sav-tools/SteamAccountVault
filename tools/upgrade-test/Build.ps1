# Builds two TEST-IDENTITY installers for the 1.0.2 -> 1.0.3 normal-upgrade test:
#   1.0.2: the v1.0.2 tag's installer script, with only APPNAME and SHORTNAME
#          changed, over the released 1.0.2 portable payload;
#   1.0.3: the current installer script with /DSHORTNAME /DAPPNAME, over the
#          release candidate's portable payload, with the RC's own generated
#          uninstall and rollback lists.
# Touches no registry and nothing under %LOCALAPPDATA%; writes only to -Work.
# Needs release\v1.0.2\ and release\v1.0.3\ (the portable zips) and NSIS in
# .tools\. Then run Run.ps1 -Work <same folder> from a normal PowerShell.
param([Parameter(Mandatory = $true)][string]$Work)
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

function Write-Lists([string]$payload, [string]$dir) {
    $full = (Resolve-Path $payload).Path
    $m = @('; generated for the upgrade test')
    foreach ($f in Get-ChildItem -LiteralPath $full -Recurse -File) { $m += ('Delete "$INSTDIR\' + $f.FullName.Substring($full.Length + 1) + '"') }
    foreach ($d in (Get-ChildItem -LiteralPath $full -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending)) { $m += ('RMDir "$INSTDIR\' + $d.FullName.Substring($full.Length + 1) + '"') }
    [IO.File]::WriteAllLines((Join-Path $dir 'uninstall-files.nsh'), $m, (New-Object Text.UTF8Encoding $false))
}

# ---- 1.0.2 test installer
$p102 = Join-Path $W 'p102'
[IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $repo 'release\v1.0.2\SAV_v1.0.2_Portable_win-x64.zip'), $p102)
$s102 = New-Tree 'v1.0.2' (Join-Path $W 't102')
$nsi = [IO.File]::ReadAllText((Join-Path $s102 'SAV_Setup.nsi'))
foreach ($pair in @(@('!define APPNAME     "Steam Account Vault"', "!define APPNAME     `"$appName`""),
                    @('!define SHORTNAME   "SteamAccountVault"', "!define SHORTNAME   `"$short`""))) {
    $n = ([regex]::Matches($nsi, [regex]::Escape($pair[0]))).Count
    if ($n -ne 1) { throw "anchor found $n times: $($pair[0])" }
    $nsi = $nsi.Replace($pair[0], $pair[1])
}
[IO.File]::WriteAllText((Join-Path $s102 'SAV_Setup.nsi'), $nsi, (New-Object Text.UTF8Encoding $false))
Write-Lists $p102 $s102
$setup102 = Join-Path $W 'Setup-1.0.2-test.exe'
& $makensis "/DVERSION=1.0.2" "/DSOURCE=$p102" "/DOUTFILE=$setup102" (Join-Path $s102 'SAV_Setup.nsi') | Out-Null
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $setup102)) { throw '1.0.2 test installer build failed' }

# ---- 1.0.3 test installer (current script, RC payload and RC-generated lists)
$p103 = Join-Path $W 'p103'
[IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $repo 'release\v1.0.3\SAV_v1.0.3_Portable_win-x64.zip'), $p103)
$s103 = New-Tree 'HEAD' (Join-Path $W 't103')
Copy-Item (Join-Path $repo 'installer\rollback-prune.nsh') $s103
Write-Lists $p103 $s103
$rcList = Get-Content (Join-Path $repo 'installer\uninstall-files.nsh') | Where-Object { $_ -notmatch '^;' } | Sort-Object
$myList = Get-Content (Join-Path $s103 'uninstall-files.nsh') | Where-Object { $_ -notmatch '^;' } | Sort-Object
if (Compare-Object $rcList $myList) { throw 'the RC uninstall list does not match the RC payload' }
$setup103 = Join-Path $W 'Setup-1.0.3-test.exe'
& $makensis "/DVERSION=1.0.3" "/DSOURCE=$p103" "/DOUTFILE=$setup103" "/DSHORTNAME=$short" "/DAPPNAME=$appName" (Join-Path $s103 'SAV_Setup.nsi') | Out-Null
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $setup103)) { throw '1.0.3 test installer build failed' }

'built: {0} ({1:N0} bytes), {2} ({3:N0} bytes)' -f (Split-Path $setup102 -Leaf), (Get-Item $setup102).Length, (Split-Path $setup103 -Leaf), (Get-Item $setup103).Length
'payload files: 1.0.2 {0}, 1.0.3 {1}' -f @(Get-ChildItem $p102 -Recurse -File).Count, @(Get-ChildItem $p103 -Recurse -File).Count
