<#
  Export-Public.ps1 -- build the publication copy of this repository.

  The public repository starts with fresh history, so it is made from a
  committed tree (git archive), never from the working folder, and only from
  files on an explicit list. Every tracked file must be either included or
  excluded by name below; a file on neither list stops the export, so nothing
  is published -- or dropped -- because nobody thought about it.

  Not published: the maintainer's working notes (they describe the test
  machine), the raw evidence folder, the live-test plans and probes that only
  make sense on that machine, and the reference and design images (the
  reference images need the owner's approval; the old screenshots are stale).

  Transforms, all in the copy only:
    - README_EN.md becomes README.md, and links to it are rewritten;
    - in every .md file, each last-4 account handle ("..." and four digits) is
      replaced with an opaque label (acct-A, acct-B, ...), the same label for
      the same handle everywhere, so the documents stay coherent. The handles
      are never printed. Code files keep their synthetic "...1234".
  Then every relative markdown link in the copy must resolve.

  -NoGit    write the files only (tools\package.ps1 uses this for the source
            and documentation zips).
  Otherwise the folder gets `git init -b main` and nothing else: no files are
  staged and nothing is committed, because the public author identity is the
  owner's decision. Run tools\Test-PublicPrivacy.ps1 -Path <Out> afterwards.

  -Replace  allows writing over an earlier export. It refuses a folder that
            does not look like one, and a repository that has commits.

  Keep this file ASCII (Windows PowerShell 5.1 reads BOM-less scripts as ANSI).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Out,
    [string]$Ref = 'HEAD',
    [switch]$NoGit,
    [switch]$Replace
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

# ------------------------------------------------------------------ the lists
$excludeExact = @(
    'CLAUDE.md', 'PROGRESS.json', 'TASKS.md', 'BUG_TRACKER.md', 'PROJECT_STATUS.md',
    'DECISIONS.md', 'TEST_RESULTS.md', 'ROADMAP.md',
    'tools/edit.py', 'tools/Probe-OfflineIdentity.ps1', 'tools/Read-SavLiveState.ps1',
    'tools/Show-RealPaths.ps1', 'tools/Watch-OfflineSwitch.ps1',
    'prototype/Run-LiveCycle.ps1'
)
$excludePrefix = @('evidence/', 'docs/reference/', 'docs/design/', 'docs/LIVE_TEST_PLAN')
$includeExact = @(
    '.gitignore', 'Directory.Build.props', 'SteamAccountVault.slnx', 'nuget.config', 'global.json',
    'LICENSE', 'CHANGELOG.md', 'THIRD_PARTY_NOTICES.md', 'SECURITY.md', 'CONTRIBUTING.md',
    'README.md', 'README_EN.md', 'README_AR.md',
    'tools/build.ps1', 'tools/package.ps1', 'tools/Write-ProgramLists.ps1', 'tools/Get-Nsis.ps1', 'tools/E2E-Update.ps1',
    'tools/Test-PublicPrivacy.ps1', 'tools/Export-Public.ps1', 'tools/Test-ShippedDependencies.ps1',
    'prototype/Check-NoIdentifiers.ps1', 'prototype/Run-Tests.ps1', 'prototype/SteamAccountVault.psm1'
)
$includePrefix = @('src/', 'tests/', 'installer/', '.github/', 'docs/',
    'tools/SAV.ReleaseSigner/', 'tools/recovery-grid/', 'tools/upgrade-test/', 'tools/installer-test/',
    'tools/security-test/')

function Get-Class([string]$rel) {
    if ($excludeExact -ccontains $rel) { return 'exclude' }
    foreach ($p in $excludePrefix) { if ($rel.StartsWith($p, [StringComparison]::Ordinal)) { return 'exclude' } }
    if ($includeExact -ccontains $rel) { return 'include' }
    foreach ($p in $includePrefix) { if ($rel.StartsWith($p, [StringComparison]::Ordinal)) { return 'include' } }
    return $null
}

# ------------------------------------------------------------------ the target
$outFull = [IO.Path]::GetFullPath($Out).TrimEnd('\')
$rootFull = [IO.Path]::GetFullPath($repoRoot).TrimEnd('\')
# Outside the repository, except a files-only staging copy under the ignored
# publish\ folder (tools\package.ps1 builds its zips from one).
$inPublish = $NoGit -and $outFull.StartsWith($rootFull + '\publish\', [StringComparison]::OrdinalIgnoreCase)
if (-not $inPublish -and ($outFull -ieq $rootFull -or $outFull.StartsWith($rootFull + '\', [StringComparison]::OrdinalIgnoreCase) -or
    $rootFull.StartsWith($outFull + '\', [StringComparison]::OrdinalIgnoreCase))) {
    throw "the export folder must be outside this repository: $outFull"
}
if (Test-Path -LiteralPath $outFull) {
    $existing = @(Get-ChildItem -LiteralPath $outFull -Force)
    if ($existing.Count -gt 0) {
        if (-not $Replace) { throw "$outFull is not empty. Pass -Replace to write over an earlier export." }
        $looksLikeExport = (Test-Path -LiteralPath (Join-Path $outFull 'SteamAccountVault.slnx')) -and
                           (Test-Path -LiteralPath (Join-Path $outFull 'tools\Export-Public.ps1'))
        if (-not $looksLikeExport) { throw "$outFull does not look like an earlier export; refusing to replace it" }
        if (Test-Path -LiteralPath (Join-Path $outFull '.git')) {
            & git -C $outFull rev-parse --verify -q HEAD 2>$null | Out-Null
            if ($LASTEXITCODE -eq 0) { throw "$outFull is a repository with commits; refusing to replace it" }
        }
        Remove-Item -LiteralPath $outFull -Recurse -Force
    }
}

$dirty = @(& git -C $repoRoot status --porcelain)
if ($LASTEXITCODE -ne 0) { throw 'git status failed' }
if ($dirty.Count -gt 0 -and $Ref -eq 'HEAD') {
    Write-Host "note: the working tree has uncommitted changes; they are NOT in the export (it is made from $Ref)" -ForegroundColor Yellow
}
$commit = (& git -C $repoRoot rev-parse --verify "$Ref^{commit}")
if ($LASTEXITCODE -ne 0) { throw "cannot resolve $Ref" }

# ------------------------------------------------------------------ classify
$tracked = @(& git -C $repoRoot -c core.quotepath=off ls-tree -r --name-only $commit)
if ($LASTEXITCODE -ne 0 -or $tracked.Count -eq 0) { throw 'git ls-tree failed' }
foreach ($t in $tracked) {
    if ($t -match '[^\x20-\x7E]') { throw "a tracked path is not plain ASCII; this script cannot name it safely: $t" }
}
$included = New-Object System.Collections.Generic.List[string]
$excluded = New-Object System.Collections.Generic.List[string]
$unclassified = New-Object System.Collections.Generic.List[string]
foreach ($t in $tracked) {
    switch (Get-Class $t) {
        'include' { $included.Add($t) }
        'exclude' { $excluded.Add($t) }
        default   { $unclassified.Add($t) }
    }
}
if ($unclassified.Count -gt 0) {
    throw ("these tracked files are on neither list in tools\Export-Public.ps1; decide each one:`n  " + ($unclassified -join "`n  "))
}
$renameReadme = $included -ccontains 'README_EN.md'
if ($renameReadme -and ($included -ccontains 'README.md')) { throw 'both README.md and README_EN.md exist; keep one' }

# ------------------------------------------------------------------ copy
Add-Type -AssemblyName System.IO.Compression.FileSystem
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('sav-export-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    $zip = Join-Path $tmp 'tree.zip'
    & git -C $repoRoot archive --format=zip -o $zip $commit
    if ($LASTEXITCODE -ne 0) { throw 'git archive failed' }
    $tree = Join-Path $tmp 'tree'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $tree)

    New-Item -ItemType Directory -Force -Path $outFull | Out-Null
    foreach ($rel in $included) {
        $destRel = $rel
        if ($renameReadme -and $rel -ceq 'README_EN.md') { $destRel = 'README.md' }
        $src = Join-Path $tree ($rel -replace '/', '\')
        $dst = Join-Path $outFull ($destRel -replace '/', '\')
        if (-not (Test-Path -LiteralPath $src)) { throw "missing from the archive: $rel" }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
        Copy-Item -LiteralPath $src -Destination $dst
    }
} finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

# ------------------------------------------------------------------ transforms
$utf8 = New-Object Text.UTF8Encoding($false, $true)
function Read-Md([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    $bom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    $start = 0; if ($bom) { $start = 3 }
    return @{ Bom = $bom; Text = $utf8.GetString($bytes, $start, $bytes.Length - $start) }
}
function Write-Md([string]$path, $doc) {
    $body = $utf8.GetBytes($doc.Text)
    if ($doc.Bom) { $body = [byte[]](@(0xEF, 0xBB, 0xBF) + $body) }
    [IO.File]::WriteAllBytes($path, $body)
}

$handlePattern = '(?<![0-9A-Za-z])(?:\.\.\.|\u2026)(\d{4})(?!\d)'
$labels = @{}
function Get-Label([int]$n) {
    $s = ''
    do { $s = [char](65 + ($n % 26)) + $s; $n = [int][Math]::Floor($n / 26) - 1 } while ($n -ge 0)
    return 'acct-' + $s
}
$mdFiles = @(Get-ChildItem -LiteralPath $outFull -Recurse -File -Filter '*.md' |
    Sort-Object { $_.FullName.Substring($outFull.Length) })
$replacedCount = 0
foreach ($f in $mdFiles) {
    $doc = Read-Md $f.FullName
    $before = $doc.Text
    if ($renameReadme) { $doc.Text = $doc.Text.Replace('README_EN.md', 'README.md') }
    $doc.Text = [regex]::Replace($doc.Text, $handlePattern, {
        param($m)
        $h = $m.Groups[1].Value
        if (-not $labels.ContainsKey($h)) { $labels[$h] = Get-Label $labels.Count }
        $script:replacedCount++
        return $labels[$h]
    })
    if (-not [string]::Equals($before, $doc.Text, [StringComparison]::Ordinal)) { Write-Md $f.FullName $doc }
}
foreach ($f in $mdFiles) {
    if ([regex]::IsMatch((Read-Md $f.FullName).Text, $handlePattern)) {
        throw "an account handle is still present in $($f.FullName.Substring($outFull.Length + 1))"
    }
}

# ------------------------------------------------------------------ link check
$broken = New-Object System.Collections.Generic.List[string]
$linkPattern = '!?\[[^\]\r\n]*\]\(\s*<?([^)\s>]+)>?(?:\s+"[^"]*")?\s*\)'
foreach ($f in $mdFiles) {
    $text = (Read-Md $f.FullName).Text
    foreach ($m in [regex]::Matches($text, $linkPattern)) {
        $target = $m.Groups[1].Value
        if ($target -match '^(?i)(https?|mailto|ftp):' -or $target.StartsWith('#')) { continue }
        $pathPart = ($target -split '#', 2)[0]
        if ($pathPart -eq '') { continue }
        $pathPart = [Uri]::UnescapeDataString($pathPart) -replace '/', '\'
        $resolved = [IO.Path]::GetFullPath((Join-Path $f.DirectoryName $pathPart))
        if (-not (Test-Path -LiteralPath $resolved)) {
            $broken.Add(('{0} -> {1}' -f $f.FullName.Substring($outFull.Length + 1), $target))
        }
    }
}
if ($broken.Count -gt 0) { throw ("relative links that do not resolve in the export:`n  " + ($broken -join "`n  ")) }

# ------------------------------------------------------------------ git
if (-not $NoGit) {
    & git init -q -b main $outFull
    if ($LASTEXITCODE -ne 0) { throw 'git init failed' }
}

Write-Host ('exported {0} files from {1} to {2}' -f $included.Count, $commit.Substring(0, 12), $outFull) -ForegroundColor Green
Write-Host ('  left out {0} tracked files (maintainer notes, evidence, live-test tools, images)' -f $excluded.Count)
Write-Host ('  account handles replaced: {0} occurrences of {1} distinct handles (values not shown)' -f $replacedCount, $labels.Count)
if ($renameReadme) { Write-Host '  README_EN.md published as README.md' }
Write-Host '  relative links: all resolve'
if (-not $NoGit) {
    Write-Host '  git: initialised on branch main; nothing staged, nothing committed (author identity needs approval)' -ForegroundColor Yellow
}
Write-Host ('next: powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-PublicPrivacy.ps1 -Path "{0}"' -f $outFull)
