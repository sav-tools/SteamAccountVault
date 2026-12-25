# Runs INSIDE Windows Sandbox only; see Start-SecurityTest.ps1. It creates
# Windows users and starts the real program, so it refuses to run elsewhere.
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount' -or -not (Test-Path 'C:\in\sandbox-only.txt')) { throw 'this script runs in Windows Sandbox only' }
$script:passed = 0; $script:failed = 0; $script:shot = 0
function Write-Log([string]$t) { [IO.File]::AppendAllText('C:\out\result.txt', $t + "`r`n") }
function Check([bool]$ok, [string]$what) { if ($ok) { $script:passed++; Write-Log "PASS  $what" } else { $script:failed++; Write-Log "FAIL  $what" } }
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class Ui {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindowW(string c, string t);
  [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr h, int id);
  [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
  [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] static extern void mouse_event(int f, int x, int y, int d, IntPtr e);
  // A real mouse click on a message box's Yes button (its id is 6).
  public static bool ClickYes(IntPtr box) {
    IntPtr b = GetDlgItem(box, 6); if (b == IntPtr.Zero) return false;
    Rect r; SetForegroundWindow(box); System.Threading.Thread.Sleep(200); GetWindowRect(b, out r);
    SetCursorPos((r.L + r.R) / 2, (r.T + r.B) / 2); System.Threading.Thread.Sleep(100);
    mouse_event(2, 0, 0, 0, IntPtr.Zero); System.Threading.Thread.Sleep(50); mouse_event(4, 0, 0, 0, IntPtr.Zero); return true;
  }
}
'@
[void][Ui]::SetProcessDPIAware()
function Save-Screen([string]$name) {
    $script:shot++
    $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object Drawing.Bitmap $b.Width, $b.Height
    $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size); $g.Dispose()
    $bmp.Save(('C:\out\{0:00}-{1}.png' -f $script:shot, $name)); $bmp.Dispose()
}
# The test program prints PASS and FAIL lines; its exit code must agree.
function Invoke-Checks([string]$mode, [string]$dir, [string]$user, [Security.SecureString]$password, [int]$seconds = 300) {
    $i = New-Object Diagnostics.ProcessStartInfo 'C:\sec\payload\SavSecurityTest.exe', "$mode $dir"
    $i.UseShellExecute = $false; $i.CreateNoWindow = $true; $i.RedirectStandardOutput = $true; $i.WorkingDirectory = 'C:\sec'
    $i.StandardOutputEncoding = [Text.Encoding]::UTF8
    if ($user) { $i.UserName = $user; $i.Domain = $env:COMPUTERNAME; $i.Password = $password; $i.LoadUserProfile = $true }
    $p = [Diagnostics.Process]::Start($i)
    $text = $p.StandardOutput.ReadToEndAsync()
    if (-not $p.WaitForExit($seconds * 1000)) { $p.Kill(); Check $false "$mode did not finish in $seconds s"; return }
    $lines = $text.Result -split "`r?`n" | Where-Object { $_ }
    foreach ($l in $lines) { Write-Log $l }
    $ok = @($lines | Where-Object { $_ -like 'PASS *' }).Count; $bad = @($lines | Where-Object { $_ -like 'FAIL *' }).Count
    $script:passed += $ok; $script:failed += $bad
    Write-Log "      $mode exit code $($p.ExitCode)"
    if (($p.ExitCode -eq 0) -ne ($bad -eq 0) -or $ok -eq 0) { Check $false "$mode ended normally" }
}
function Wait-Window($p, [int]$seconds = 25) {
    for ($n = 0; $n -lt $seconds * 4; $n++) {
        $p.Refresh()
        if ($p.HasExited) { return $false }
        if ($p.MainWindowHandle -ne 0 -and $p.Responding) { return $true }
        Start-Sleep -Milliseconds 250
    }
    return $false
}
function Get-Digest([string]$dir) { (@(Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Sort-Object FullName | ForEach-Object { $_.Name + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join '|') }
$verdict = 'ABORTED'
try {
    $os = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    Write-Log "Windows $($os.EditionID) build $($os.CurrentBuildNumber).$($os.UBR), $(Get-Date -Format 'yyyy-MM-dd HH:mm')"
    $ci = 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy'
    $sac = (Get-ItemProperty $ci -ErrorAction SilentlyContinue).VerifiedAndReputablePolicyState
    Write-Log "Smart App Control state in this sandbox: $sac (1 is on)"
    if ($sac -eq 1 -and (Test-Path 'C:\in\smart-app-control-off.txt')) {
        Set-ItemProperty $ci VerifiedAndReputablePolicyState 0
        & "$env:WINDIR\System32\CiTool.exe" --refresh -json | Out-Null
        Write-Log '      turned off inside this sandbox for the rest of the test'
        Start-Sleep -Seconds 2
    }
    New-Item -ItemType Directory 'C:\sec', 'C:\sec\work', 'C:\sec\shared', 'C:\sec\steam' | Out-Null
    Copy-Item 'C:\payload' 'C:\sec\payload' -Recurse
    # Both users may read the program and write the shared folder.
    & icacls 'C:\sec\payload' /inheritance:r /grant '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' /q | Out-Null
    & icacls 'C:\sec\shared' /grant '*S-1-5-32-545:(OI)(CI)M' /q | Out-Null

    Write-Log '--- 1. hostile input'
    Invoke-Checks 'input' 'C:\sec\work'

    Write-Log '--- 2. a process killed 20 times while old text is being removed'
    Invoke-Checks 'kill' 'C:\sec\work\kill'

    Write-Log '--- 3. two Windows users'
    $pw = @{}
    foreach ($u in 'savtest-a', 'savtest-b') {
        $b = New-Object byte[] 24; $rng = [Security.Cryptography.RandomNumberGenerator]::Create(); $rng.GetBytes($b); $rng.Dispose()
        $pw[$u] = ConvertTo-SecureString ('Aa1!' + [Convert]::ToBase64String($b)) -AsPlainText -Force   # never written anywhere
        New-LocalUser -Name $u -Password $pw[$u] -AccountNeverExpires | Out-Null
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $u -ErrorAction SilentlyContinue
    }
    Invoke-Checks 'a-create' 'C:\sec\shared' 'savtest-a' $pw['savtest-a']
    Invoke-Checks 'b-check' 'C:\sec\shared' 'savtest-b' $pw['savtest-b']
    Invoke-Checks 'a-return' 'C:\sec\shared' 'savtest-a' $pw['savtest-a']

    # The real program, as B, over a copy of A's data.
    $i = New-Object Diagnostics.ProcessStartInfo 'C:\sec\payload\SteamAccountVault.exe'
    $i.UseShellExecute = $false; $i.WorkingDirectory = 'C:\sec'; $i.UserName = 'savtest-b'; $i.Domain = $env:COMPUTERNAME; $i.Password = $pw['savtest-b']; $i.LoadUserProfile = $true
    $p = [Diagnostics.Process]::Start($i)
    Check (Wait-Window $p) 'the program opens as B over A''s data'
    Start-Sleep -Seconds 3; Save-Screen 'as-user-b'
    if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }

    Write-Log '--- 4. the program window over hostile files'
    Invoke-Checks 'app-variants' 'C:\sec\steam'
    Invoke-Checks 'app-seed' 'C:\sec\work'
    $data = Join-Path $env:LOCALAPPDATA 'SteamAccountVault'
    New-Item 'HKCU:\Software\Valve\Steam' -Force | Out-Null
    foreach ($v in Get-ChildItem 'C:\sec\steam' -Directory | Sort-Object Name) {
        Set-ItemProperty 'HKCU:\Software\Valve\Steam' SteamPath $v.FullName
        $before = Get-Digest $v.FullName
        $p = Start-Process 'C:\sec\payload\SteamAccountVault.exe' -PassThru
        $shown = Wait-Window $p
        Start-Sleep -Seconds 7   # past the first five-second check
        $p.Refresh()
        $alive = -not $p.HasExited -and $p.Responding
        Save-Screen "app-$($v.Name)"
        Check ($shown -and $alive) "the window opens and keeps responding over $($v.Name)"
        if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }
        Check ((Get-Digest $v.FullName) -eq $before) "Steam's files unchanged over $($v.Name)"
    }
    Invoke-Checks 'app-scan' 'C:\sec\steam'

    Set-ItemProperty 'HKCU:\Software\Valve\Steam' SteamPath 'C:\sec\steam\1-normal'
    # SAV's folder replaced by a link to somebody else's.
    $theirs = 'C:\sec\theirs'; New-Item -ItemType Directory $theirs | Out-Null
    Get-ChildItem $data -Filter 'accounts.db*' -File | Copy-Item -Destination $theirs
    [IO.File]::WriteAllBytes("$theirs\accounts.db", (New-Object byte[] 700))   # damaged, with a good backup beside it
    Rename-Item $data 'SteamAccountVault-kept'
    New-Item -ItemType Junction -Path $data -Target $theirs | Out-Null
    $before = Get-Digest $theirs
    $p = Start-Process 'C:\sec\payload\SteamAccountVault.exe' -PassThru
    [void](Wait-Window $p); Start-Sleep -Seconds 2; Save-Screen 'app-data-folder-is-a-link'
    if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }
    $same = (Get-ChildItem $theirs -File | Where-Object Name -ne 'errors.log' | Sort-Object Name | ForEach-Object { $_.Name + (Get-FileHash $_.FullName).Hash }) -join '|'
    Check ($same -eq $before) 'data folder is a link: no database or backup behind it changes'
    [IO.Directory]::Delete($data)
    # A damaged database and no backup at all.
    New-Item -ItemType Directory $data | Out-Null
    $junk = New-Object byte[] 9000; (New-Object Random 5).NextBytes($junk); [IO.File]::WriteAllBytes("$data\accounts.db", $junk)
    $h = (Get-FileHash "$data\accounts.db").Hash
    $p = Start-Process 'C:\sec\payload\SteamAccountVault.exe' -PassThru
    Check (Wait-Window $p) 'damaged database, no backup: the program says something'
    Start-Sleep -Seconds 2; Save-Screen 'app-damaged-no-backup'
    if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }
    Check ((Get-FileHash "$data\accounts.db").Hash -eq $h) 'damaged database, no backup: the file is left as it was'
    # Started anyway over a database that cannot be opened: SAV writes a note.
    [IO.Directory]::Delete($data, $true)
    Invoke-Checks 'app-badschema' 'C:\sec\work'
    $h = (Get-FileHash "$data\accounts.db").Hash
    $p = Start-Process 'C:\sec\payload\SteamAccountVault.exe' -PassThru
    Check (Wait-Window $p) 'database that cannot be opened: the program asks first'
    Start-Sleep -Seconds 1; Save-Screen 'app-bad-schema'
    Check ([Ui]::ClickYes($p.MainWindowHandle)) 'start anyway was chosen'
    Start-Sleep -Seconds 6; Save-Screen 'app-bad-schema-started-anyway'
    if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() }
    Check ((Get-FileHash "$data\accounts.db").Hash -eq $h) 'database that cannot be opened: the file is left as it was'
    Invoke-Checks 'app-log' 'C:\sec\work'
    $verdict = if ($script:failed -eq 0) { 'ALL PASS' } else { "$($script:failed) FAILED" }
} catch { Write-Log "ABORTED  $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"; try { Save-Screen 'aborted' } catch { } }
Write-Log "$($script:passed) passed, $($script:failed) failed"
[IO.File]::WriteAllText('C:\out\done.txt', $verdict)
Start-Sleep -Seconds 2
Stop-Computer -Force
