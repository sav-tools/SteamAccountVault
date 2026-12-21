<#
  Test-PublicPrivacy.ps1 -- the privacy gate for anything that is about to be
  published: the publication folder, its git history, release archives and
  binaries.

  It searches for values that identify the owner or their machine, and for the
  owner's Steam accounts, WITHOUT ever printing a search value. Findings are
  reported as "<label> in <file>", where the label says what kind of value it
  was ("Windows user name", "private term 2"), never the value itself.

  What it looks for:
    - the Windows user name, profile path and computer name of this machine;
    - the git user.name / user.email configured for the source repository and
      globally (the public repository must use a different identity);
    - every line of an optional private terms file, by default
      %USERPROFILE%\.sav-private-terms.txt (for example the owner's real name).
      That file lives outside every repository and is never read into output;
    - last-4 handles ("...1234") that match one of the real SteamID64s in this
      machine's Steam config, read at run time and never printed;
    - any absolute path into a user profile (C:\Users\<name>\...) in text;
    - real Steam identifiers, account names and persona names, by running
      prototype\Check-NoIdentifiers.ps1 over each folder;
    - files that must never ship, by name: databases and their -wal/-shm/
      journal files, backups, account catalogs, logs, Steam .vdf files, SAV
      preference/state files, key and certificate files, crash dumps;
    - secrets by shape, in every file: PEM private keys (with a key body),
      GitHub tokens, JSON web tokens (the form Steam's session tokens take)
      and Steam session cookies.

  How: every file is read as bytes and searched both as UTF-8/Latin-1 and as
  UTF-16LE, so values inside executables and DLLs are found too. Zip files are
  expanded and searched recursively. A folder that is a git repository also
  has its whole history searched (git log -p --all), including author and
  committer names and e-mails.

  A match inside a .dll or .exe with a VALID Microsoft signature is reported
  as a note, not a failure: SAV signs nothing, and a signed file cannot be
  changed without breaking its signature.

  Images cannot be searched for rendered text. They are listed for a person to
  check, and must come from a --mock run.

  -SelfTest plants each kind of value in a temporary folder and fails unless
  every one is found, so the gate is proven to fire, not just to pass.

  Keep this file ASCII (Windows PowerShell 5.1 reads BOM-less scripts as ANSI).
#>
[CmdletBinding()]
param(
    [string[]]$Path,
    [string]$TermsFile,
    [switch]$SelfTest
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if (-not $TermsFile) { $TermsFile = Join-Path $env:USERPROFILE '.sav-private-terms.txt' }

$imageExt = @('.png', '.jpg', '.jpeg', '.gif', '.webp', '.bmp', '.ico', '.tif', '.tiff')
$textExt = @('.md', '.txt', '.cs', '.xaml', '.ps1', '.psm1', '.nsi', '.nsh', '.json', '.xml', '.yml', '.yaml',
    '.csproj', '.props', '.targets', '.slnx', '.config', '.gitignore', '.gitattributes', '.py', '.manifest', '.editorconfig')

# ------------------------------------------------------------------ terms
function Get-Terms {
    $t = New-Object System.Collections.Generic.List[object]
    function Add-Term([string]$label, [string]$value) {
        if ($null -eq $value) { return }
        $v = $value.Trim()
        if ($v.Length -lt 3) { return }
        foreach ($x in $t) { if ($x.Value -eq $v) { return } }
        $t.Add([pscustomobject]@{ Label = $label; Value = $v })
    }
    Add-Term 'Windows user name' $env:USERNAME
    Add-Term 'Windows profile path' $env:USERPROFILE
    if ($env:USERPROFILE) { Add-Term 'Windows profile path (forward slashes)' ($env:USERPROFILE -replace '\\', '/') }
    if ($env:USERPROFILE) { Add-Term 'Windows profile folder name' (Split-Path -Leaf $env:USERPROFILE) }
    Add-Term 'computer name' $env:COMPUTERNAME
    foreach ($scope in @(@('-C', $repoRoot), @('--global'))) {
        foreach ($k in 'user.name', 'user.email') {
            $v = $null
            try { $v = (& git @scope config --get $k 2>$null) } catch { }
            if ($v) { Add-Term ("git $k (" + ($(if ($scope[0] -eq '--global') { 'global' } else { 'source repository' })) + ')') ([string]$v) }
        }
    }
    if (Test-Path -LiteralPath $TermsFile) {
        $i = 0
        foreach ($line in [IO.File]::ReadAllLines($TermsFile)) {
            if ($line.Trim().StartsWith('#')) { continue }
            $i++
            Add-Term "private term $i" $line
        }
    }
    return , $t
}

# Last four digits of every real SteamID64 in this machine's Steam config.
function Get-RealHandleDigits {
    $set = New-Object 'System.Collections.Generic.HashSet[string]'
    $steam = $null
    foreach ($k in 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam') {
        $p = (Get-ItemProperty $k -ErrorAction SilentlyContinue)
        if ($p -and ($p.PSObject.Properties.Name -contains 'InstallPath')) { $steam = $p.InstallPath; break }
    }
    if (-not $steam) {
        $p = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue)
        if ($p -and ($p.PSObject.Properties.Name -contains 'SteamPath')) { $steam = $p.SteamPath }
    }
    if (-not $steam) { return $null }
    # Both files are allowed reads: loginusers.vdf holds no secrets, and only
    # SteamID64-shaped numbers are taken from config.vdf.
    foreach ($f in 'config\loginusers.vdf', 'config\config.vdf') {
        $full = Join-Path $steam $f
        if (-not (Test-Path -LiteralPath $full)) { continue }
        foreach ($m in [regex]::Matches([IO.File]::ReadAllText($full), '(?<!\d)7656119\d{10}(?!\d)')) {
            [void]$set.Add($m.Value.Substring(13))
        }
    }
    return , $set
}

# ------------------------------------------------------------------ scanning
$findings = New-Object System.Collections.Generic.List[string]
$images = New-Object System.Collections.Generic.List[string]
$signedNotes = New-Object System.Collections.Generic.List[string]
$latin1 = [Text.Encoding]::GetEncoding(28591)

# Secrets recognised by their shape. Labels only are ever printed.
$secretShapes = @(
    @{ Label = 'private key (PEM, with a key body)'; Pattern = '-----BEGIN (?:[A-Z]+ )*PRIVATE KEY-----\s*[A-Za-z0-9+/=\r\n]{40,}' },
    @{ Label = 'GitHub token'; Pattern = '(?<![A-Za-z0-9_])(?:gh[pousr]_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{40,})' },
    @{ Label = 'web token (JWT; Steam session tokens have this form)'; Pattern = '(?<![A-Za-z0-9_-])ey[JA][A-Za-z0-9_-]{10,}\.ey[JA][A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}' },
    @{ Label = 'Steam session cookie'; Pattern = '(?i)steamLoginSecure=\d' }
)
# Files that must never ship, recognised by name.
$forbiddenNames = @(
    @{ Label = 'database file'; Pattern = '(?i)\.(db|sqlite|sqlite3|db3)$' },
    @{ Label = 'SQLite log, shared-memory or journal file'; Pattern = '(?i)-(wal|shm|journal)$' },
    @{ Label = 'backup file'; Pattern = '(?i)\.bak(\.\d+)?$|\.before-rekey-|\.kept-' },
    @{ Label = 'account catalog'; Pattern = '(?i)^catalog\.json$' },
    @{ Label = 'log file'; Pattern = '(?i)\.log$' },
    @{ Label = 'Steam data file (.vdf)'; Pattern = '(?i)\.vdf$' },
    @{ Label = 'SAV preferences or state file'; Pattern = '(?i)\.settings\.json$|^update-state\.json$|^e2e-outcome\.txt$' },
    @{ Label = 'key or certificate file'; Pattern = '(?i)\.(pfx|p12|pem|key|snk|pvk|jks|keystore)$' },
    @{ Label = 'credentials file'; Pattern = '(?i)^\.env$|credential' },
    @{ Label = 'crash dump'; Pattern = '(?i)\.(dmp|mdmp)$' }
)

function Add-Finding([string]$label, [string]$where) { $findings.Add(('FAIL  {0}  in  {1}' -f $label, $where)) }

function Test-Content([byte[]]$bytes, [string]$where, [bool]$isText, $terms, $handles) {
    $asLatin = $latin1.GetString($bytes)
    # UTF-16 text inside a binary can start at an odd offset; decode both ways.
    $asUtf16 = [Text.Encoding]::Unicode.GetString($bytes)
    $asUtf16b = if ($bytes.Length -gt 1) { [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1) } else { '' }
    foreach ($term in $terms) {
        $needleLatin = $latin1.GetString([Text.Encoding]::UTF8.GetBytes($term.Value))
        if ($asLatin.IndexOf($needleLatin, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            $asUtf16.IndexOf($term.Value, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
            $asUtf16b.IndexOf($term.Value, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            Add-Finding $term.Label $where
        }
    }
    foreach ($rule in $secretShapes) {
        if ([regex]::IsMatch($asLatin, $rule.Pattern)) { Add-Finding $rule.Label $where }
    }
    if (-not $isText) { return }
    $text = [Text.Encoding]::UTF8.GetString($bytes)
    if ($handles) {
        foreach ($m in [regex]::Matches($text, '(?<![.\w])(?:\.\.\.|\u2026)(\d{4})(?!\d)')) {
            if ($handles.Contains($m.Groups[1].Value)) { Add-Finding 'last-4 handle of a real Steam account' $where; break }
        }
    }
    # Placeholder names used in examples are allowed. The real Windows user
    # name is searched for exactly (above), so a machine whose user really is
    # called "me" is still caught by that search, not missed here.
    if ([regex]::IsMatch($text, '(?i)\b[A-Z]:[\\/]+Users[\\/]+(?![<%$]|Public\b|Default\b|\{|USERNAME\b|you\b|name\b|me\b|someone\b|somebody\b|user\b)[^\\/\s"''<>*?|:]+[\\/]')) {
        Add-Finding 'absolute path into a user profile' $where
    }
}

function Test-Folder([string]$dir, [string]$label, $terms, $handles, [int]$depth) {
    $full = (Resolve-Path -LiteralPath $dir).Path
    $files = Get-ChildItem -LiteralPath $full -Recurse -File -Force |
        Where-Object { $_.FullName -notmatch '[\\/]\.git[\\/]' }
    foreach ($f in $files) {
        $rel = $label + $f.FullName.Substring($full.Length)
        $ext = $f.Extension.ToLowerInvariant()
        if ($imageExt -contains $ext) { $images.Add($rel) }
        foreach ($rule in $forbiddenNames) {
            if ([regex]::IsMatch($f.Name, $rule.Pattern)) { Add-Finding ($rule.Label + ' (must not ship)') $rel }
        }
        $bytes = $null
        try { $bytes = [IO.File]::ReadAllBytes($f.FullName) } catch { Add-Finding 'unreadable file (could not be checked)' $rel; continue }
        $before = $findings.Count
        Test-Content $bytes $rel ($textExt -contains $ext -or $ext -eq '') $terms $handles
        # A match inside a binary that carries a VALID Microsoft signature is
        # not ours: SAV signs nothing, and changing one byte of a signed file
        # breaks its signature. Such matches become notes, not failures.
        # Unsigned, invalidly signed or otherwise-signed files never qualify,
        # and SAV's own executable and libraries are unsigned.
        if ($findings.Count -gt $before -and ($ext -eq '.dll' -or $ext -eq '.exe')) {
            $sig = Get-AuthenticodeSignature -LiteralPath $f.FullName
            if ($sig.Status -eq 'Valid' -and $sig.SignerCertificate -and
                $sig.SignerCertificate.Subject -match '^CN=(Microsoft Corporation|\.NET|Microsoft Windows)(,|$)') {
                for ($i = $findings.Count - 1; $i -ge $before; $i--) {
                    $signedNotes.Add(($findings[$i] -replace '^FAIL  ', '') + '  (Microsoft-signed, signature valid)')
                    $findings.RemoveAt($i)
                }
            }
        }
        if ($ext -eq '.zip' -and $depth -lt 3) {
            $x = Join-Path $env:TEMP ('sav-gate-' + [guid]::NewGuid().ToString('N'))
            try {
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                [IO.Compression.ZipFile]::ExtractToDirectory($f.FullName, $x)
                Test-Folder $x ($rel + '!') $terms $handles ($depth + 1)
            }
            catch { Add-Finding 'archive could not be opened (could not be checked)' $rel }
            finally { Remove-Item -LiteralPath $x -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
    if ($depth -eq 0 -and (Test-Path -LiteralPath (Join-Path $full '.git'))) {
        $log = (& git -C $full log --all -p --binary --format='commit %H%nauthor %an <%ae>%ncommitter %cn <%ce>%n%B' 2>&1 | Out-String)
        if ($LASTEXITCODE -ne 0 -and $log -notmatch 'does not have any commits') { Add-Finding 'git history could not be read (could not be checked)' ($label + '/.git') }
        else { Test-Content ([Text.Encoding]::UTF8.GetBytes($log)) ($label + ' (git history, authors and messages)') $true $terms $handles }
    }
}

function Invoke-Gate([string[]]$targets, $terms, $handles, [bool]$runSteamGuard) {
    foreach ($p in $targets) {
        if (-not (Test-Path -LiteralPath $p)) { Add-Finding 'path does not exist (could not be checked)' $p; continue }
        $item = Get-Item -LiteralPath $p
        if ($item.PSIsContainer) {
            Test-Folder $item.FullName $item.Name $terms $handles 0
            if ($runSteamGuard) {
                $guard = Join-Path $repoRoot 'prototype\Check-NoIdentifiers.ps1'
                $out = & powershell -NoProfile -ExecutionPolicy Bypass -File $guard -Root $item.FullName -AllFiles 2>&1 | Out-String
                if ($LASTEXITCODE -ne 0) { Add-Finding ('Steam identifier guard failed (see its own output, which names files only)') $item.Name; Write-Host $out }
            }
        }
        else {
            $wrap = Join-Path $env:TEMP ('sav-gate-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $wrap | Out-Null
            try { Copy-Item -LiteralPath $item.FullName $wrap; Test-Folder $wrap '' $terms $handles 0 }
            finally { Remove-Item -LiteralPath $wrap -Recurse -Force -ErrorAction SilentlyContinue }
        }
    }
}

# ------------------------------------------------------------------ self-test
if ($SelfTest) {
    $root = Join-Path $env:TEMP ('sav-gate-selftest-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $root | Out-Null
    try {
        $secret = 'zq' + [guid]::NewGuid().ToString('N').Substring(0, 10)
        $terms = New-Object System.Collections.Generic.List[object]
        $terms.Add([pscustomobject]@{ Label = 'planted term'; Value = $secret })
        $handles = New-Object 'System.Collections.Generic.HashSet[string]'
        [void]$handles.Add('4711')
        $enc = New-Object Text.UTF8Encoding $false
        $cases = [ordered]@{
            'utf8.md'      = { [IO.File]::WriteAllText((Join-Path $root 'utf8.md'), "x $($secret.ToUpper()) y", $enc) }
            'utf16.dll'    = { [IO.File]::WriteAllBytes((Join-Path $root 'utf16.dll'), [byte[]](0, 1, 2) + [Text.Encoding]::Unicode.GetBytes($secret)) }
            'inner.zip'    = {
                $z = Join-Path $root 'zipsrc'; New-Item -ItemType Directory -Path $z | Out-Null
                [IO.File]::WriteAllText((Join-Path $z 'deep.txt'), $secret, $enc)
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                [IO.Compression.ZipFile]::CreateFromDirectory($z, (Join-Path $root 'inner.zip'))
                Remove-Item -LiteralPath $z -Recurse -Force }
            'handle.md'    = { [IO.File]::WriteAllText((Join-Path $root 'handle.md'), 'account ...4711 switched', $enc) }
            'profile.md'   = { [IO.File]::WriteAllText((Join-Path $root 'profile.md'), ('see C:\Users\' + 'jdoe7\AppData\x'), $enc) }
            'accounts.db-wal' = { [IO.File]::WriteAllText((Join-Path $root 'accounts.db-wal'), 'x', $enc) }
            'pemkey.txt'   = { [IO.File]::WriteAllText((Join-Path $root 'pemkey.txt'), ('-----BEGIN ' + 'PRIVATE KEY-----' + "`n" + ('M' * 64)), $enc) }
            'token.bin'    = { [IO.File]::WriteAllBytes((Join-Path $root 'token.bin'), [Text.Encoding]::ASCII.GetBytes(('e' + 'yA' + ('a' * 12) + '.e' + 'yJ' + ('b' * 12) + '.' + ('c' * 12)))) }
        }
        foreach ($c in $cases.Values) { & $c }
        # Controls that must NOT be flagged.
        [IO.File]::WriteAllText((Join-Path $root 'clean.md'), 'see %USERPROFILE%\AppData and C:\Users\<you>\x and C:\Users\someone\x and ...4712', $enc)
        & git -C $root init -q 2>$null
        & git -C $root -c user.name=gate -c user.email=gate@example.invalid commit -q --allow-empty -m ("history " + $secret) 2>$null

        Test-Folder $root 'selftest' $terms $handles 0
        $ok = $true
        foreach ($name in @($cases.Keys) + @('git history')) {
            $hit = @($findings | Where-Object { $_ -like "*$name*" }).Count -gt 0
            Write-Host ('{0}  planted value found in {1}' -f $(if ($hit) { 'PASS' } else { 'FAIL' }), $name)
            if (-not $hit) { $ok = $false }
        }
        $clean = @($findings | Where-Object { $_ -like '*clean.md*' }).Count -eq 0
        Write-Host ('{0}  control file not flagged' -f $(if ($clean) { 'PASS' } else { 'FAIL' }))
        if (-not $clean) { $ok = $false }
        $leak = @($findings | Where-Object { $_ -like "*$secret*" }).Count -eq 0
        Write-Host ('{0}  no finding prints the searched value' -f $(if ($leak) { 'PASS' } else { 'FAIL' }))
        if (-not $leak) { $ok = $false }
        if ($ok) { Write-Host 'self-test passed'; exit 0 } else { Write-Host 'self-test FAILED'; exit 1 }
    }
    finally { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
}

# ------------------------------------------------------------------ main
if (-not $Path) { throw 'give -Path <folder or file> ... (or -SelfTest)' }
$terms = Get-Terms
$handles = Get-RealHandleDigits
Write-Host ('searching for {0} identifying value(s) (labels only, values never printed)' -f $terms.Count)
if (Test-Path -LiteralPath $TermsFile) { Write-Host 'private terms file: present' } else { Write-Host 'private terms file: not present (optional; put your real name in it to have it searched)' }
if ($null -eq $handles) { Add-Finding 'Steam config not found, so real account handles could NOT be checked' 'this machine' }
else { Write-Host ('real account handles known: {0}' -f $handles.Count) }

Invoke-Gate $Path $terms $handles $true

if ($signedNotes.Count -gt 0) {
    Write-Host ("NOTE  {0} match(es) inside files with a valid Microsoft signature (not SAV's; not a failure):" -f $signedNotes.Count)
    foreach ($n in $signedNotes) { Write-Host "      $n" }
}
if ($images.Count -gt 0) {
    Write-Host ("NOTE  {0} image(s) cannot be searched for rendered text; each must be a --mock render checked by a person:" -f $images.Count)
    foreach ($i in $images) { Write-Host "      $i" }
}
if ($findings.Count -gt 0) {
    $findings | Sort-Object -Unique | ForEach-Object { Write-Host $_ }
    Write-Host ('privacy gate FAILED: {0} finding(s)' -f @($findings | Sort-Object -Unique).Count)
    exit 1
}
Write-Host 'privacy gate passed: no identifying value found'
exit 0
