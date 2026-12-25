# Runs Test-Security.ps1 inside Windows Sandbox: hostile input against the
# shipped files, two real Windows users, and the real program window. No
# network, synthetic data only; the users and everything else vanish with it.
# -Payload is the folder made by Build-SecurityTest.ps1.
# -SmartAppControlOff turns that off INSIDE the sandbox only: without an
# Authenticode signature nothing here could start. This computer's own setting
# is never read or changed.
param(
    [Parameter(Mandatory = $true)][string]$Payload,
    [Parameter(Mandatory = $true)][string]$Work,
    [switch]$SmartAppControlOff,
    [int]$TimeoutMinutes = 12
)
$ErrorActionPreference = 'Stop'
$W = [IO.Path]::GetFullPath($Work); $P = [IO.Path]::GetFullPath($Payload)
if (Test-Path -LiteralPath $W) { throw "$W exists; remove it first" }
if (-not (Test-Path -LiteralPath (Join-Path $P 'SavSecurityTest.exe'))) { throw 'run Build-SecurityTest.ps1 first' }
if (Get-Process -Name 'WindowsSandbox*' -ErrorAction SilentlyContinue) { throw 'a Windows Sandbox is already open; close it first' }
$in = Join-Path $W 'in'; $out = Join-Path $W 'out'
New-Item -ItemType Directory -Path $in, $out | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Test-Security.ps1') -Destination $in
[IO.File]::WriteAllText((Join-Path $in 'sandbox-only.txt'), 'the test program looks for this file')
if ($SmartAppControlOff) { [IO.File]::WriteAllText((Join-Path $in 'smart-app-control-off.txt'), 'approved for this sandbox') }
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
    <MappedFolder><HostFolder>$P</HostFolder><SandboxFolder>C:\payload</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$out</HostFolder><SandboxFolder>C:\out</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Minimized -File C:\in\Test-Security.ps1</Command></LogonCommand>
</Configuration>
"@)
Start-Process -FilePath (Join-Path $env:WINDIR 'System32\WindowsSandbox.exe') -ArgumentList ('"' + $wsb + '"')
$done = Join-Path $out 'done.txt'
$until = (Get-Date).AddMinutes($TimeoutMinutes)
while (-not (Test-Path -LiteralPath $done) -and (Get-Date) -lt $until) { Start-Sleep -Seconds 2 }
if (-not (Test-Path -LiteralPath $done)) { Write-Host 'SECURITY TEST: NO RESULT in time'; exit 2 }
Start-Sleep -Seconds 8
Get-Process -Name 'WindowsSandboxRemoteSession', 'WindowsSandboxClient' -ErrorAction SilentlyContinue | Stop-Process -ErrorAction SilentlyContinue
$v = (Get-Content -LiteralPath $done -Raw).Trim()
Write-Host "SECURITY TEST: $v"
if ($v -eq 'ALL PASS') { exit 0 } else { exit 1 }
