<#
  Test-ShippedDependencies.ps1 -- what does a finished build really contain?

  Reads a publish folder (not the project files) and fails when:
    - the .NET or Windows Desktop runtime inside is older than the floor;
    - the SQLite engine in e_sqlite3.dll, asked by calling it, is older than
      the floor;
    - GitHub's advisory database lists any shipped NuGet package or runtime
      pack at the shipped version.
  The advisory request holds public package names and versions, nothing else.
  No answer from GitHub is a failure, not a pass.

  Not covered: SQLite's own advisories name no NuGet package, so the floor is
  the only check on it. Before a release, read https://www.sqlite.org/cves.html
  and raise the floors here.

  Keep this file ASCII (Windows PowerShell 5.1 reads BOM-less scripts as ANSI).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [version]$MinRuntime = '10.0.16',
    [version]$MinSqlite = '3.54.0'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$dir = (Resolve-Path -LiteralPath $Path).Path
$script:bad = $false
function Check([bool]$ok, [string]$what) {
    if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what" -ForegroundColor Red; $script:bad = $true }
}
Write-Host 'checking what the build ships...' -ForegroundColor Cyan

$rc = Get-Content -LiteralPath (Join-Path $dir 'SteamAccountVault.runtimeconfig.json') -Raw | ConvertFrom-Json
$frameworks = @($rc.runtimeOptions.includedFrameworks)
foreach ($name in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App') {
    $f = @($frameworks | Where-Object { $_.name -eq $name })
    Check ($f.Count -eq 1 -and [version]$f[0].version -ge $MinRuntime) "$name $(if ($f.Count) { $f[0].version } else { 'missing' }) (at least $MinRuntime)"
}

if (-not [Environment]::Is64BitProcess) { throw 'run this from a 64-bit PowerShell: it loads the x64 SQLite library' }
Add-Type -Namespace SavCheck -Name Native -MemberDefinition @'
[DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr LoadLibraryW(string path);
[DllImport("kernel32", CharSet = CharSet.Ansi)] public static extern IntPtr GetProcAddress(IntPtr module, string name);
[DllImport("kernel32")] public static extern bool FreeLibrary(IntPtr module);
[UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr TextFn();
public static string Text(IntPtr module, string name) {
    IntPtr p = GetProcAddress(module, name);
    if (p == IntPtr.Zero) return null;
    TextFn f = (TextFn)Marshal.GetDelegateForFunctionPointer(p, typeof(TextFn));
    return Marshal.PtrToStringAnsi(f());
}
'@
$lib = [SavCheck.Native]::LoadLibraryW((Join-Path $dir 'e_sqlite3.dll'))
if ($lib -eq [IntPtr]::Zero) { throw 'e_sqlite3.dll is missing or does not load' }
try {
    $engine = [SavCheck.Native]::Text($lib, 'sqlite3_libversion')
    $source = [SavCheck.Native]::Text($lib, 'sqlite3_sourceid')
} finally { [void][SavCheck.Native]::FreeLibrary($lib) }
Check ($engine -and [version]$engine -ge $MinSqlite) "SQLite engine $engine (at least $MinSqlite)"
Write-Host "        $source"

$deps = Get-Content -LiteralPath (Join-Path $dir 'SteamAccountVault.deps.json') -Raw | ConvertFrom-Json
$packages = @($deps.libraries.PSObject.Properties | Where-Object { $_.Value.type -ne 'project' } |
    ForEach-Object { ($_.Name -replace '^runtimepack\.', '') -replace '/', '@' } | Sort-Object -Unique)
if ($packages.Count -lt 5) { throw "only $($packages.Count) packages found in deps.json; the check would mean nothing" }
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$hits = @()
foreach ($type in 'reviewed', 'unreviewed') {
    $uri = 'https://api.github.com/advisories?ecosystem=nuget&per_page=100&type=' + $type + '&affects=' + [Uri]::EscapeDataString($packages -join ',')
    $answer = Invoke-WebRequest -UseBasicParsing -Uri $uri -TimeoutSec 60 -Headers @{ 'User-Agent' = 'dependency-check'; 'Accept' = 'application/vnd.github+json' }
    foreach ($a in (ConvertFrom-Json $answer.Content)) { $hits += $a }
}
$hits = @($hits | Where-Object { $_ -and -not $_.withdrawn_at })
foreach ($h in $hits) { Write-Host ('        {0} {1} {2}' -f $h.ghsa_id, $h.severity, $h.summary) -ForegroundColor Red }
Check ($hits.Count -eq 0) "$($packages.Count) shipped packages and runtime packs: $($hits.Count) published advisories"
$packages | ForEach-Object { Write-Host "        $_" }

if ($script:bad) { exit 1 } else { exit 0 }
