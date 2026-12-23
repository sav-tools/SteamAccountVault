<#
  package.ps1 — build the release artifacts.

  Produces a portable zip, a source zip, a documentation zip and SHA256SUMS.
  Everything here needs only the .NET SDK; no third-party packaging tool.

  It deliberately does NOT claim a code signature. Nothing here is signed, and
  the report says so.

  The installer step fails closed. It used to print "NSIS not present; skipping
  the installer" in yellow and carry straight on to write SHA256SUMS.txt, so a
  release could be cut, checksummed and look complete while simply having no
  installer in it -- and the checksum file gave no hint that one was missing. It
  also never ran Get-Nsis.ps1, so the pinned-hash check existed and was not
  part of the release path. Pass -SkipInstaller to build the zips alone; it is
  then recorded in SHA256SUMS.txt rather than left to be noticed.
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.4',
    [switch]$SkipPublish,
    [switch]$SkipInstaller
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) {
    $onPath = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $onPath) { throw "dotnet not found at $dotnet or on PATH" }
    $dotnet = $onPath.Source
}

$release = Join-Path $root 'release'
$publish = Join-Path $root 'publish\portable'
$staging = Join-Path $root 'publish\staging'

Push-Location $root
try {
    # The executable's version names a commit, and the source zip claims to be
    # that commit. A dirty tree makes both claims false, so refuse it.
    $dirty = @(& git -C $root status --porcelain)
    if ($LASTEXITCODE -ne 0) { throw 'git status failed' }
    if ($dirty.Count -gt 0) {
        throw ("the working tree has uncommitted changes; commit them before packaging:`n  " + ($dirty -join "`n  "))
    }

    New-Item -ItemType Directory -Force -Path $release | Out-Null
    Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $staging | Out-Null

    # ---------------------------------------------------------------- portable
    if (-not $SkipPublish) {
        Write-Host 'publishing self-contained win-x64...' -ForegroundColor Cyan
        # SavTestIdentity=false explicitly: MSBuild reads environment variables
        # as properties, so a variable left set in this shell by an end-to-end
        # test would otherwise turn the release into a test build.
        & $dotnet publish src/SAV.Desktop/SAV.Desktop.csproj -c Release -r win-x64 `
            --self-contained true -p:DebugType=none -p:SavTestIdentity=false -o $publish --nologo | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
    }
    if (-not (Test-Path (Join-Path $publish 'SteamAccountVault.exe'))) {
        throw 'published executable is missing'
    }

    # -Version and Directory.Build.props are two separate sources for one
    # number. When they drift, every artifact is NAMED one version while the
    # binary inside it reports another, and SHA256SUMS.txt makes that look
    # deliberate. Compare them against the file that was actually built.
    # Never package an isolated update-test build (it has its own identity and
    # trusts a throwaway key). -SkipPublish could otherwise pick one up from
    # publish\portable.
    $builtProduct = (Get-Item (Join-Path $publish 'SteamAccountVault.exe')).VersionInfo.ProductName
    if ($builtProduct -like '*TEST BUILD*') { throw "publish\portable holds an update-test build ('$builtProduct'); refusing to package it" }
    $builtVersion = (Get-Item (Join-Path $publish 'SteamAccountVault.exe')).VersionInfo.FileVersion
    if ($builtVersion -notlike "$Version*") {
        throw "version mismatch: -Version says '$Version' but the built executable reports '$builtVersion'. Update Directory.Build.props, or pass the matching -Version."
    }
    Write-Host "version     : $Version (executable reports $builtVersion)" -ForegroundColor Cyan

    # What is really inside the build: runtime and SQLite versions, and every
    # shipped package and runtime pack against the published advisories.
    # `dotnet list package --vulnerable` sees neither the runtime of a
    # self-contained build nor the SQLite engine; 1.0.3 passed it with both out
    # of date.
    & (Join-Path $root 'tools/Test-ShippedDependencies.ps1') -Path $publish
    if ($LASTEXITCODE -ne 0) { throw 'the shipped dependency check failed; no release cut' }

    # ------------------------------------------------------- public tree
    # The source and documentation zips, and the documents inside the
    # portable folder, all come from the PUBLICATION copy made by
    # Export-Public.ps1, not from this repository. Staging them from here
    # shipped the maintainer's working notes, the live-test tools, the
    # reference images and the real last-4 account handles in the docs -- in
    # the very assets that are uploaded with a release. One allowlist, used by
    # both the public repository and every release artifact.
    $publicStage = Join-Path $staging 'public'
    & (Join-Path $root 'tools/Export-Public.ps1') -Out $publicStage -NoGit
    function Copy-PublicDoc([string]$rel, [string]$destDir, [string]$asName) {
        $src = Join-Path $publicStage $rel
        if (-not (Test-Path -LiteralPath $src)) { throw "the public tree has no $rel" }
        if (-not $asName) { $asName = Split-Path -Leaf $rel }
        Copy-Item -LiteralPath $src -Destination (Join-Path $destDir $asName)
    }

    $portableStage = Join-Path $staging "SAV_v${Version}_Portable"
    Copy-Item -LiteralPath $publish -Destination $portableStage -Recurse
    # The English README keeps its installed name, README_EN.md, so an update
    # over 1.0.2 replaces the file instead of leaving the old one behind.
    # THIRD_PARTY_NOTICES.md travels with the binaries: the MIT and Apache
    # licences of the bundled libraries require their notices with every copy.
    # A missing document is now an error, not a quiet omission.
    Copy-PublicDoc 'README.md'                  $portableStage 'README_EN.md'
    Copy-PublicDoc 'README_AR.md'               $portableStage
    Copy-PublicDoc 'docs\KNOWN_LIMITATIONS.md' $portableStage
    Copy-PublicDoc 'LICENSE'                    $portableStage
    Copy-PublicDoc 'THIRD_PARTY_NOTICES.md'     $portableStage

    $portableZip = Join-Path $release "SAV_v${Version}_Portable_win-x64.zip"
    Remove-Item -LiteralPath $portableZip -Force -ErrorAction SilentlyContinue
    Compress-Archive -Path "$portableStage\*" -DestinationPath $portableZip -CompressionLevel Optimal
    Write-Host ("  portable: {0:N1} MB" -f ((Get-Item $portableZip).Length / 1MB)) -ForegroundColor Green

    # ------------------------------------------------------------------ source
    # The committed tree, through the publication allowlist (above). A
    # hand-kept list of what to copy once left out LICENSE, nuget.config and
    # installer/SAV_Setup.nsi; Export-Public.ps1 instead fails on any tracked
    # file it has not classified, so nothing is dropped unnoticed.
    $sourceStage = Join-Path $staging "SAV_v${Version}_Source"
    Copy-Item -LiteralPath $publicStage -Destination $sourceStage -Recurse
    # Never ship build output or local state. .gitignore does NOT protect this
    # zip: the staging above copies whole directories off disk, tracked or not,
    # which is how tools/__pycache__ reached SAV_v1.0.0_Source.zip.
    Get-ChildItem $sourceStage -Recurse -Directory -Include bin,obj,__pycache__ -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }

    $sourceZip = Join-Path $release "SAV_v${Version}_Source.zip"
    Remove-Item -LiteralPath $sourceZip -Force -ErrorAction SilentlyContinue
    Compress-Archive -Path "$sourceStage\*" -DestinationPath $sourceZip -CompressionLevel Optimal
    Write-Host ("  source:   {0:N1} MB" -f ((Get-Item $sourceZip).Length / 1MB)) -ForegroundColor Green

    # --------------------------------------------------------------- documents
    $docsStage = Join-Path $staging "SAV_v${Version}_Documentation"
    New-Item -ItemType Directory -Force -Path $docsStage | Out-Null
    Copy-Item (Join-Path $publicStage 'docs\*') $docsStage -Recurse -Force
    foreach ($f in @('README.md','README_AR.md','CHANGELOG.md','THIRD_PARTY_NOTICES.md',
                     'SECURITY.md','CONTRIBUTING.md','LICENSE')) {
        Copy-PublicDoc $f $docsStage
    }
    $docsZip = Join-Path $release "SAV_v${Version}_Documentation.zip"
    Remove-Item -LiteralPath $docsZip -Force -ErrorAction SilentlyContinue
    Compress-Archive -Path "$docsStage\*" -DestinationPath $docsZip -CompressionLevel Optimal
    Write-Host ("  docs:     {0:N1} MB" -f ((Get-Item $docsZip).Length / 1MB)) -ForegroundColor Green

    # --------------------------------------------------------------- installer
    # Built from the STAGED folder, not the raw publish output, so the docs the
    # finish page offers are actually present. The first attempt sourced the raw
    # publish directory and shipped without README or KNOWN_LIMITATIONS.
    $makensis = Join-Path $root '.tools/nsis/nsis-3.13/makensis.exe'
    $installerNote = $null

    if ($SkipInstaller) {
        # Explicitly asked for, so allowed -- but written into the checksum file
        # rather than left as a line of console output nobody keeps.
        $installerNote = 'NO INSTALLER: built with -SkipInstaller.'
        Write-Host '  -SkipInstaller given; no installer in this release' -ForegroundColor Yellow
    } else {
        # Verify the toolchain before using it. This check existed in
        # Get-Nsis.ps1 and was not on the release path at all.
        Write-Host 'verifying NSIS toolchain...' -ForegroundColor Cyan
        & (Join-Path $root 'tools/Get-Nsis.ps1')
        if ($LASTEXITCODE -ne 0) {
            throw "NSIS verification failed (exit $LASTEXITCODE). No release cut. " +
                  'Run tools\Get-Nsis.ps1 to see why, or pass -SkipInstaller to build the zips alone.'
        }
        if (-not (Test-Path -LiteralPath $makensis)) { throw "makensis.exe not found at $makensis" }

        # The uninstaller used to delete by wildcard -- *.dll, *.exe, *.json,
        # *.md, *.pdb -- plus RMDir /r over fourteen hardcoded culture folders.
        # A canary install proved what that means: a user's own other.exe,
        # mydata.json and de\mine.txt were all deleted, inside a folder that is
        # SAV's but that the user had put files into. The requirement is that
        # uninstalling never removes unrelated user files, so the uninstaller
        # now deletes exactly the paths this build installs and nothing else.
        #
        # Generated from $portableStage, which is the same tree the installer
        # packs with File /r, so the two cannot drift. Directories are listed
        # deepest-first and removed with a NON-recursive RMDir, which fails
        # harmlessly on any directory the user has left something in.
        $manifest  = Join-Path $root 'installer\uninstall-files.nsh'
        $stageFull = (Resolve-Path -LiteralPath $portableStage).Path
        $mlines = @(
            '; GENERATED by tools/package.ps1. Do not edit, do not commit.',
            '; One line per path this build installs, so the uninstaller never',
            '; has to guess from a wildcard what belongs to it.'
        )
        foreach ($f in Get-ChildItem -LiteralPath $portableStage -Recurse -File) {
            $mlines += ('Delete "$INSTDIR\' + $f.FullName.Substring($stageFull.Length + 1) + '"')
        }
        foreach ($d in (Get-ChildItem -LiteralPath $portableStage -Recurse -Directory |
                        Sort-Object { $_.FullName.Length } -Descending)) {
            $mlines += ('RMDir "$INSTDIR\' + $d.FullName.Substring($stageFull.Length + 1) + '"')
        }
        [IO.File]::WriteAllLines($manifest, $mlines, (New-Object Text.UTF8Encoding $false))
        # A path cannot be both shipped and deleted as obsolete.
        foreach ($line in Get-Content -LiteralPath (Join-Path $root 'installer\obsolete-files.nsh')) {
            if ($line -match '^Delete "\$INSTDIR\\(.+)"$' -and (Test-Path -LiteralPath (Join-Path $portableStage $Matches[1]))) {
                throw "installer\obsolete-files.nsh deletes a file this build ships: $($Matches[1])"
            }
        }
        # The same paths again, for an update's rollback: anything this build
        # installs that the previous version did not have is removed when a
        # failed update puts the previous files back.
        $plines = @('; GENERATED by tools/package.ps1. Do not edit, do not commit.')
        foreach ($f in Get-ChildItem -LiteralPath $portableStage -Recurse -File) {
            $plines += ('!insertmacro PruneIfNew "' + $f.FullName.Substring($stageFull.Length + 1) + '"')
        }
        foreach ($d in (Get-ChildItem -LiteralPath $portableStage -Recurse -Directory |
                        Sort-Object { $_.FullName.Length } -Descending)) {
            $plines += ('!insertmacro PruneDirIfNew "' + $d.FullName.Substring($stageFull.Length + 1) + '"')
        }
        [IO.File]::WriteAllLines((Join-Path $root 'installer\rollback-prune.nsh'), $plines, (New-Object Text.UTF8Encoding $false))
        Write-Host ("uninstall manifest: {0} lines" -f $mlines.Count) -ForegroundColor Cyan

        Write-Host 'building installer...' -ForegroundColor Cyan
        $setup = Join-Path $release "SAV_v${Version}_Setup.exe"
        Remove-Item -LiteralPath $setup -Force -ErrorAction SilentlyContinue
        & $makensis "/DVERSION=$Version" "/DSOURCE=$portableStage" "/DOUTFILE=$setup" `
            (Join-Path $root 'installer/SAV_Setup.nsi') | Out-Null
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path $setup)) { throw 'installer build failed' }
        Write-Host ("  setup:    {0:N1} MB" -f ((Get-Item $setup).Length / 1MB)) -ForegroundColor Green
    }

    # -------------------------------------------------------------- checksums
    $sums = Join-Path $release 'SHA256SUMS.txt'
    # Two traps live in these four lines, and both shipped.
    #
    # PowerShell's "," binds TIGHTER than "+", so
    #   @('a ' + $v + ' b', 'c', 'd')
    # parses as 'a ' + $v + (' b','c','d') -- a string plus an ARRAY, which
    # joins with $OFS and yields ONE element. Every SHA256SUMS.txt written
    # before 2026-12-17 had its three comment lines and the blank separator
    # collapsed into a single space-joined line. Parenthesise any element
    # that uses "+".
    #
    # This script is UTF-8 with no BOM, and Windows PowerShell 5.1 reads such
    # a file as ANSI. A literal em dash here therefore reached the output
    # double-encoded, as the mojibake "a,-" sequence. Keep this file ASCII.
    $lines = @(
        ('# Steam Account Vault ' + $Version + ' - SHA-256'),
        ('# generated ' + (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm:ss') + ' UTC'),
        '# NOTE: these files are NOT code-signed. Verify the hash, not a signature.'
    )
    # A checksum file that silently lists whatever happens to be in release/
    # reads as a complete manifest. Say so when it is not one.
    if ($installerNote) { $lines += "# $installerNote" }
    # Only this version's files. Hashing whatever happens to be sitting in
    # release/ meant a leftover artifact from an earlier version was listed as
    # part of this release, which is how a recorded hash came to disagree with
    # the file it named.
    $artifacts = Get-ChildItem $release -File |
        Where-Object { $_.Extension -in '.zip', '.exe' -and $_.Name -like "SAV_v${Version}_*" } |
        Sort-Object Name
    if ($artifacts.Count -eq 0) { throw "no v$Version artifacts found in $release" }

    foreach ($f in $artifacts) {
        $lines += ('{0}  {1}' -f (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $f.Name)
    }
    # Three separate things conspire to break this file, and all three shipped.
    #
    # -Encoding UTF8 writes a BOM on Windows PowerShell 5.1, and the BOM lands
    # on line 1 where sha256sum -c calls it improperly formatted.
    #
    # WriteAllLines then uses Environment.NewLine, which is CRLF here, and the
    # CR becomes part of the FILENAME as sha256sum -c parses it: every entry
    # fails with "No such file or directory" and the whole manifest is
    # unusable. The first attempt to verify this release said all four files
    # were OK -- that run had stripped the CRs first, so it measured a copy
    # that is not what ships. Joined with LF explicitly.
    #
    # And the blank separator line was itself one of the "improperly
    # formatted" warnings, so it is gone.
    [IO.File]::WriteAllText($sums, ($lines -join "`n") + "`n", (New-Object Text.UTF8Encoding $false))
    Write-Host '  SHA256SUMS.txt written' -ForegroundColor Green

    Write-Host "`nrelease artifacts:" -ForegroundColor Cyan
    Get-ChildItem $release -File | ForEach-Object {
        '  {0,-46} {1,9:N1} MB' -f $_.Name, ($_.Length / 1MB)
    }
    Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
}
finally { Pop-Location }
