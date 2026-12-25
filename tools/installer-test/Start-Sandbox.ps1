# Runs Test-InSandbox.ps1 inside Windows Sandbox: the real installers, driven
# through their real pages, on a clean Windows with no network that is thrown
# away afterwards. Nothing on this computer is installed or changed.
#
# The sandbox sees three folders: a read-only one holding only the two setups,
# the portable zip and the test script, a read-only one with SAV's files and the
# test program, and an empty one for results.
# A clean Windows 11 may have Smart App Control on, which blocks SAV because it
# has no Authenticode signature. -SmartAppControlOff turns it off INSIDE the
# sandbox, after recording that it blocked the setups. This computer's own
# setting is never read or changed. Without the switch the test stops there.
# Needs the Windows Sandbox feature to be on already; this script does not
# turn it on.
param(
    [Parameter(Mandatory = $true)][string]$Work,
    [Parameter(Mandatory = $true)][string]$OldSetup,
    [Parameter(Mandatory = $true)][string]$NewSetup,
    [Parameter(Mandatory = $true)][string]$NewZip,
    # The payload folder tools\security-test\Build-SecurityTest.ps1 makes from
    # the same zip: SAV's shipped files plus the test program that has them
    # leave their real recovery files behind.
    [Parameter(Mandatory = $true)][string]$Harness,
    [switch]$SmartAppControlOff,
    [switch]$SecondPartOnly,
    [switch]$RollbackOnly,
    [int]$TimeoutMinutes = 25
)
$ErrorActionPreference = 'Stop'
$W = [IO.Path]::GetFullPath($Work)
if (Test-Path -LiteralPath $W) { throw "$W exists; remove it first" }
$exe = Join-Path $env:WINDIR 'System32\WindowsSandbox.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'Windows Sandbox is not turned on' }
if (Get-Process -Name 'WindowsSandbox*' -ErrorAction SilentlyContinue) { throw 'a Windows Sandbox is already open; close it first' }
$in = Join-Path $W 'in'; $out = Join-Path $W 'out'
New-Item -ItemType Directory -Path $in, $out | Out-Null
Copy-Item -LiteralPath $OldSetup -Destination (Join-Path $in 'old-setup.exe')
Copy-Item -LiteralPath $NewSetup -Destination (Join-Path $in 'new-setup.exe')
Copy-Item -LiteralPath $NewZip -Destination (Join-Path $in 'new-portable.zip')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-InSandbox.ps1') -Destination $in
$Harness = (Resolve-Path -LiteralPath $Harness).Path
if (-not (Test-Path -LiteralPath (Join-Path $Harness 'SavSecurityTest.exe'))) { throw "no test program in $Harness" }
[IO.File]::WriteAllText((Join-Path $in 'sandbox-only.txt'), 'the test program runs only where this file is')
if ($SmartAppControlOff) { [IO.File]::WriteAllText((Join-Path $in 'smart-app-control-off.txt'), 'approved for this sandbox') }
if ($RollbackOnly) { [IO.File]::WriteAllText((Join-Path $in 'rollback-only.txt'), 'not a full run') }
if ($SecondPartOnly) { [IO.File]::WriteAllText((Join-Path $in 'second-part-only.txt'), 'not a full run') }
$wsb = Join-Path $W 'test.wsb'
[IO.File]::WriteAllText($wsb, @"
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <AudioInput>Disable</AudioInput>
  <VideoInput>Disable</VideoInput>
  <PrinterRedirection>Disable</PrinterRedirection>
  <MappedFolders>
    <MappedFolder><HostFolder>$in</HostFolder><SandboxFolder>C:\in</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$Harness</HostFolder><SandboxFolder>C:\harness</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$out</HostFolder><SandboxFolder>C:\out</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Minimized -File C:\in\Test-InSandbox.ps1</Command></LogonCommand>
</Configuration>
"@)
Start-Process -FilePath $exe -ArgumentList ('"' + $wsb + '"')
$log = Join-Path $out 'result.txt'; $done = Join-Path $out 'done.txt'
$until = (Get-Date).AddMinutes($TimeoutMinutes)
while (-not (Test-Path -LiteralPath $done) -and (Get-Date) -lt $until) { Start-Sleep -Seconds 2 }
# The sandbox shuts itself down; its viewer window stays open and says so.
if (Test-Path -LiteralPath $done) {
    Start-Sleep -Seconds 8
    Get-Process -Name 'WindowsSandboxRemoteSession', 'WindowsSandboxClient' -ErrorAction SilentlyContinue | Stop-Process -ErrorAction SilentlyContinue
}
if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log }
if (-not (Test-Path -LiteralPath $done)) { Write-Host 'SANDBOX TEST: NO RESULT in time'; exit 2 }
$v = (Get-Content -LiteralPath $done -Raw).Trim()
Write-Host "SANDBOX TEST: $v"
if ($v -eq 'ALL PASS') { exit 0 } else { exit 1 }
