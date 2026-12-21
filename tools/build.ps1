# dotnet is installed user-local with -NoPath, so it is NOT on PATH.
# Always go through this script (or the explicit path) to build or test.
[CmdletBinding()]
param([string]$Task = 'build', [string[]]$Rest)
# On a CI runner (or any machine with dotnet on PATH) fall back to that.
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) {
    $onPath = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $onPath) { throw "dotnet not found at $dotnet or on PATH" }
    $dotnet = $onPath.Source
}
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Push-Location $root
try {
    # The recovery acceptance grid. Its own task because it is not a dotnet
    # verb and not part of the solution: 960 rows of real SQLite files take
    # about seven minutes, which belongs in a gate rather than in the
    # fifteen-second test loop.
    #
    # It lived in a scratch folder under %TEMP% for three rounds of this work
    # while being the thing that found the real defects in the recovery path --
    # one reboot from gone, and invisible to anyone else reading the repo.
    #
    # Exits non-zero when a row loses data, when SAV names a file it cannot
    # vouch for, or when a whole pass stops reaching the state it exists for.
    # Optional argument: one pass name, for a revert-check. That is NOT the
    # gate; the gate is all five.
    if ($Task -eq 'grid') {
        & $dotnet run --project 'tools/recovery-grid/recovery-grid.csproj' -c Release -- @Rest
        exit $LASTEXITCODE
    }

    # Locked mode for the tasks that restore. packages.lock.json pins the whole
    # transitive graph; without this flag a restore would silently UPDATE the
    # lock file when the graph drifts, which defeats the point of having one.
    # Here drift is an error, so it has to be looked at and committed on purpose.
    $locked = @()
    if ($Task -in @('build', 'test', 'publish', 'restore', 'pack')) {
        $locked = @('-p:RestoreLockedMode=true')
    }
    & $dotnet $Task 'SteamAccountVault.slnx' --nologo @locked @Rest
    exit $LASTEXITCODE
}
finally { Pop-Location }
