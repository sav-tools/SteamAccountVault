# Compiles the test program against the unpacked portable zip and puts it
# beside those files, so it runs on SAV's own shipped runtime and libraries.
param([Parameter(Mandatory = $true)][string]$Zip, [Parameter(Mandatory = $true)][string]$Out)
$ErrorActionPreference = 'Stop'
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path -LiteralPath $Out) { throw "$Out exists; remove it first" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$payload = Join-Path $Out 'payload'
[IO.Compression.ZipFile]::ExtractToDirectory([IO.Path]::GetFullPath($Zip), $payload)
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
$src = Join-Path $Out 'src'; New-Item -ItemType Directory -Path $src | Out-Null
Copy-Item (Join-Path $PSScriptRoot '*.cs'), (Join-Path $PSScriptRoot 'SecurityTest.csproj') $src
Copy-Item (Join-Path $PSScriptRoot '..\..\Directory.Build.props'), (Join-Path $PSScriptRoot '..\..\global.json') $src
Push-Location $src
try { & $dotnet build SecurityTest.csproj -c Release -v q --nologo "-p:SavPayload=$payload" -o (Join-Path $Out 'bin') } finally { Pop-Location }
if ($LASTEXITCODE -ne 0) { throw 'the test program did not build' }
Copy-Item (Join-Path $Out 'bin\SavSecurityTest.exe'), (Join-Path $Out 'bin\SavSecurityTest.dll') $payload
# The shipped runtime description, with only the program's own name changed.
Copy-Item (Join-Path $payload 'SteamAccountVault.runtimeconfig.json') (Join-Path $payload 'SavSecurityTest.runtimeconfig.json')
$deps = [IO.File]::ReadAllText((Join-Path $payload 'SteamAccountVault.deps.json')).Replace('SteamAccountVault.dll', 'SavSecurityTest.dll').Replace('"SteamAccountVault/', '"SavSecurityTest/')
[IO.File]::WriteAllText((Join-Path $payload 'SavSecurityTest.deps.json'), $deps)
Write-Host "ready: $payload\SavSecurityTest.exe"
