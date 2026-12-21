<#
  Get-Nsis.ps1 — establish and check the provenance of the NSIS toolchain.

  The installer is compiled by a binary that was downloaded once and then
  committed to nobody's memory. That binary decides what ends up inside
  SAV_Setup.exe, so "whatever makensis happens to be on this machine" is not an
  acceptable answer for a release build.

  HONESTY NOTE, and read it before quoting this file as a supply-chain control:
  $ExpectedHash below was taken from the copy already in .tools on the build
  machine. It was NOT verified against a signature or a published checksum from
  the NSIS project. So it pins "the same binary we have been building with all
  along" and will catch later tampering or an accidental swap. It does not prove
  that copy was genuine when it arrived. Verifying that needs the upstream zip
  and its published hash, which is the next step for anyone who wants it; until
  someone does that and updates this file, do not describe NSIS as verified.

  An audit found this pinning the wrong binary. nsis-3.13\makensis.exe is a
  2,560-byte launcher shim; the compiler is nsis-3.13\Bin\makensis.exe at
  468,992 bytes. This script pinned Bin, and tools\package.ps1 executed the
  shim -- so the binary the release actually ran through was never checked, and
  the one that was checked was never run. Both are pinned now, because
  verifying either alone leaves a gap: the shim is what runs, and it loads the
  compiler out of Bin.

  Usage:
    tools\Get-Nsis.ps1            # check the local copy, fail if it differs
    tools\Get-Nsis.ps1 -Record    # rewrite the expected hashes from the local copy
#>
[CmdletBinding()]
param(
    [switch]$Record
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$NsisVersion  = '3.13'
$NsisDir      = Join-Path $Root ".tools\nsis\nsis-$NsisVersion"

# The shim is what gets executed; the compiler in Bin is what it forwards to.
# package.ps1 runs $MakeNsis, so that is the one whose path must be exported
# and the one that must not go unverified.
$MakeNsis     = Join-Path $NsisDir 'makensis.exe'
$MakeNsisCore = Join-Path $NsisDir 'Bin\makensis.exe'

# Where this build of NSIS came from. Pinned to the exact version, never to a
# "latest" link, so the URL cannot start resolving to a different build.
$SourceUrl = "https://sourceforge.net/projects/nsis/files/NSIS%203/$NsisVersion/nsis-$NsisVersion.zip/download"

# SHA-256 of both binaries. See the honesty note above for what this proves.
$ExpectedShimHash = '4ec390d0f96f9728507fbc2f4e91311dd90bfc6c8ddfe2159357b3651ae151c0'
$ExpectedHash     = '65343c225ec88393cc4453b0963caf63f763f42f48cb55736d51893ff2e29d4a'

if (-not (Test-Path -LiteralPath $MakeNsis) -or -not (Test-Path -LiteralPath $MakeNsisCore)) {
    Write-Host "NSIS $NsisVersion is not present at:" -ForegroundColor Red
    Write-Host "  $NsisDir"
    Write-Host ''
    Write-Host 'Download it yourself and extract it there:' -ForegroundColor Yellow
    Write-Host "  $SourceUrl"
    Write-Host ''
    Write-Host 'This script deliberately does not download it for you: fetching and'
    Write-Host 'then trusting a binary on the strength of a hash stored beside it in'
    Write-Host 'the same repository would be a circular check, not a control.'
    exit 2
}

$actualShim = (Get-FileHash -LiteralPath $MakeNsis     -Algorithm SHA256).Hash.ToLowerInvariant()
$actual     = (Get-FileHash -LiteralPath $MakeNsisCore -Algorithm SHA256).Hash.ToLowerInvariant()

if ($Record) {
    $me = $PSCommandPath
    $text = [IO.File]::ReadAllText($me)
    $text = $text -replace "(?<=\`$ExpectedShimHash = ')[0-9a-f]{64}(?=')", $actualShim
    $text = $text -replace "(?<=\`$ExpectedHash     = ')[0-9a-f]{64}(?=')", $actual
    [IO.File]::WriteAllText($me, $text)
    Write-Host "Recorded makensis.exe (shim) SHA-256: $actualShim" -ForegroundColor Green
    Write-Host "Recorded Bin\makensis.exe    SHA-256: $actual"     -ForegroundColor Green
    exit 0
}

$reported = (& $MakeNsis /VERSION) 2>$null

Write-Host "NSIS        : $reported"
Write-Host "shim        : $MakeNsis"
Write-Host "  SHA-256   : $actualShim"
Write-Host "compiler    : $MakeNsisCore"
Write-Host "  SHA-256   : $actual"
Write-Host "source URL  : $SourceUrl"

$mismatch = @()
if ($actualShim -ne $ExpectedShimHash) {
    $mismatch += "  makensis.exe (the one package.ps1 runs)`n    expected: $ExpectedShimHash`n    actual  : $actualShim"
}
if ($actual -ne $ExpectedHash) {
    $mismatch += "  Bin\makensis.exe (the compiler it forwards to)`n    expected: $ExpectedHash`n    actual  : $actual"
}

if ($mismatch.Count -gt 0) {
    Write-Host ''
    Write-Host 'HASH MISMATCH. The NSIS toolchain in .tools is not the one this' -ForegroundColor Red
    Write-Host 'repository was built with. Do NOT cut a release from it until you' -ForegroundColor Red
    Write-Host 'know why it changed.' -ForegroundColor Red
    foreach ($m in $mismatch) { Write-Host $m -ForegroundColor Red }
    exit 1
}

if ("v$NsisVersion" -ne $reported) {
    Write-Host ''
    Write-Host "WARNING: makensis reports '$reported', expected 'v$NsisVersion'." -ForegroundColor Yellow
}

Write-Host ''
Write-Host 'OK: both NSIS binaries match their recorded hashes.' -ForegroundColor Green
Write-Host 'Reminder: those hashes were recorded locally, not verified upstream.' -ForegroundColor DarkYellow
exit 0
