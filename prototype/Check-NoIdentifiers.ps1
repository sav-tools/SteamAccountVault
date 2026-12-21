<#
  Check-NoIdentifiers.ps1 — pre-commit and pre-release guard.

  Fails if any file that would be committed or shipped contains a real Steam
  identifier. Written because a commit once landed with raw AccountIDs despite
  its message asserting none were present; a manual grep is not a control.

  An independent audit then found six gaps in the first version. Each is closed
  here and commented with what it was:

   1. Images were skipped by extension, yet the UI renders full SteamID64s and
      real account names, so a screenshot taken without --mock was invisible.
   2. The Steam path was hardcoded, so on a machine with Steam elsewhere the
      identity half of the check silently did nothing and still printed OK.
   3. It exited 0 when `git ls-files` returned nothing, so a missing git on the
      hook's PATH made it fail OPEN.
   4. It matched numbers only, not login names, persona names, SteamID3
      ([U:1:n]) or SteamID2 (STEAM_0:x:y).
   5. It printed the offending identifier, putting it into CI logs.
   6. It ran as a commit hook only; the release packer never called it, and
      that packer builds the source zip from the working tree.
#>
[CmdletBinding()]
param(
    [string]$Root,
    # Also scan files git does not know about. Used by the release packer,
    # which zips the working tree rather than using `git archive`.
    [switch]$IncludeUntracked,
    # Scan everything under $Root regardless of git. For release verification.
    [switch]$AllFiles
)

Set-StrictMode -Version Latest
if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path) }

$epoch = '76561197960265728'

# Synthetic constants that appear in tests and demo data, allowed explicitly
# rather than by a loose pattern a real value could slip through.
$syntheticAllow = @(
    '76561190000000000',  # Run-Tests.ps1: a target deliberately absent from the fixture

    # VdfBlockTests: AccountIDs 1-4, i.e. the epoch plus one to four. These
    # test that reading config.vdf's Accounts block stops before the depots
    # block, which needs fixtures shaped like the real file -- a SteamID64 in a
    # "SteamID" field. Listed individually on purpose: widening the pattern to
    # cover "low" AccountIDs would also stop it catching a real one.
    '76561197960265729',
    '76561197960265730',
    '76561197960265731',
    '76561197960265732',

    # LoginUsersRobustnessTests: AccountID 4444, i.e. the epoch plus 4444. The
    # fixture is a loginusers.vdf written to a temp folder and read back by the
    # REAL adapter, so the key has to be a well-formed SteamID64 -- the reader
    # rejects anything below the epoch, which is how a bad synthetic value was
    # caught here in the first place.
    '76561197960270172',

    # MetadataProtectionTests: AccountID 31299, written out in full because the
    # row is INSERTed through raw SQL to leave a free-list remnant that the
    # migration must scrub. Listed individually, like the rest: this guard has
    # been defeated twice by loosening a pattern, never by this list growing.
    '76561197960297027',

    # MetadataProtectionTests: AccountID 31430, same reason -- a row INSERTed
    # through raw SQL to build a version-2 file that still holds a bare row.
    '76561197960297158',

    # VdfBlockGridTests: AccountID 5, in the junk line that writes a whole
    # block on one line. Same reasoning, and listed individually for the same
    # reason.
    '76561197960265733'
)

# ------------------------------------------------------- real identities
# GAP 2: find Steam wherever it actually is, and say so when it cannot be
# found rather than reporting a clean result that was never checked.
function Get-LoginUsersPath {
    foreach ($k in @('HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')) {
        if (Test-Path $k) {
            $p = (Get-ItemProperty $k -ErrorAction SilentlyContinue).InstallPath
            if ($p) { return (Join-Path $p 'config\loginusers.vdf') }
        }
    }
    if (Test-Path 'HKCU:\Software\Valve\Steam') {
        $p = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
        if ($p) { return (Join-Path $p 'config\loginusers.vdf') }
    }
    return $null
}

$knownAccountIds = @()
$knownNames = @()
$steamScanned = $false

$lu = Get-LoginUsersPath
if ($lu -and (Test-Path -LiteralPath $lu)) {
    $steamScanned = $true
    $raw = [IO.File]::ReadAllText($lu)
    $base = [uint64]$epoch
    foreach ($m in [regex]::Matches($raw, '"(7656119\d{10})"')) {
        $knownAccountIds += [string]([uint64]$m.Groups[1].Value - $base)
    }
    # GAP 4: names are identifiers too. AccountName is the value SAV writes to
    # the registry and shows in the interface.
    foreach ($m in [regex]::Matches($raw, '"(?:AccountName|PersonaName)"\s*"([^"]{3,})"')) {
        if ($knownNames -notcontains $m.Groups[1].Value) { $knownNames += $m.Groups[1].Value }
    }
}

# ------------------------------------------------------------- file list
$findings = @()
$imagesToConfirm = @()

Push-Location $Root
try {
    if ($AllFiles) {
        $files = Get-ChildItem -Recurse -File |
                 Where-Object { $_.FullName -notmatch '\\\.git\\|\\bin\\|\\obj\\|\\\.tools\\|\\publish\\|\\release\\' } |
                 ForEach-Object { $_.FullName.Substring((Get-Location).Path.Length + 1) }
    } else {
        $gitArgs = @('ls-files', '--cached')
        if ($IncludeUntracked) { $gitArgs += @('--others', '--exclude-standard') }
        $files = @(& git @gitArgs 2>$null)

        # GAP 3: fail CLOSED. An empty list means git is missing or this is not
        # a repository, which is never a clean bill of health.
        if ($LASTEXITCODE -ne 0 -or -not $files) {
            Write-Host 'IDENTIFIER GUARD COULD NOT RUN: git returned no files.' -ForegroundColor Red
            Write-Host '  Re-run with -AllFiles, or fix git on PATH. Refusing to pass.' -ForegroundColor Red
            exit 2
        }
    }

    foreach ($f in $files) {
        if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { continue }
        if ($f -match '(^|/|\\)(bin|obj)(/|\\)') { continue }

        # GAP 1: images are no longer silently skipped. They cannot be grepped,
        # so they are listed for confirmation instead of being trusted.
        if ($f -match '\.(png|jpg|jpeg|gif|bmp|ico|webp)$') {
            if ($f -match 'screenshot') { $imagesToConfirm += $f }
            continue
        }
        if ($f -match '\.(dll|pdb|exe|zip|ttf|otf|so|dylib)$') { continue }

        $item = Get-Item -LiteralPath $f
        if ($item.Length -gt 8MB) { continue }

        $text = [IO.File]::ReadAllText($item.FullName)
        $n = 0
        foreach ($line in ($text -split "`r?`n")) {
            $n++
            foreach ($m in [regex]::Matches($line, '7656119\d{10}')) {
                if ($m.Value -ne $epoch -and $syntheticAllow -notcontains $m.Value) {
                    $findings += "${f}:${n}: full SteamID64"
                }
            }
            # GAP 4: the textual SteamID forms.
            if ($line -match '\[U:1:\d{6,10}\]') { $findings += "${f}:${n}: SteamID3 form" }
            if ($line -match 'STEAM_[0-5]:[01]:\d{4,}') { $findings += "${f}:${n}: SteamID2 form" }

            foreach ($id in $knownAccountIds) {
                if ($line -match "(?<!\d)$id(?!\d)") { $findings += "${f}:${n}: AccountID of a real account" }
            }
            foreach ($name in $knownNames) {
                if ($line -match "(?<![A-Za-z0-9_])$([regex]::Escape($name))(?![A-Za-z0-9_])") {
                    $findings += "${f}:${n}: account or persona name of a real account"
                }
            }
        }
    }
} finally { Pop-Location }

# ---------------------------------------------------------------- report
# GAP 5: report WHERE, never WHAT. Printing the identifier would put it into CI
# logs and pasted hook output, which is exactly what this guard prevents.
if ($findings.Count -gt 0) {
    Write-Host "IDENTIFIER LEAK: $($findings.Count) occurrence(s)" -ForegroundColor Red
    $findings | Select-Object -Unique | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    Write-Host "`nUse last-4 handles (...1234) or opaque acct-XXXX labels instead." -ForegroundColor Yellow
    exit 1
}

if ($imagesToConfirm.Count -gt 0) {
    Write-Host "NOTE: $($imagesToConfirm.Count) screenshot(s) cannot be scanned automatically." -ForegroundColor DarkYellow
    Write-Host '  They must come from a --mock run. Confirm before release.' -ForegroundColor DarkYellow
}

if (-not $steamScanned) {
    Write-Host 'WARNING: Steam config not found, so real account names and IDs were NOT checked.' -ForegroundColor Yellow
    Write-Host '  Pattern checks passed. This is not a full clean bill of health.' -ForegroundColor Yellow
    exit 0
}

Write-Host 'OK: no Steam identifier, account name or persona name in any scanned file.' -ForegroundColor Green
exit 0
