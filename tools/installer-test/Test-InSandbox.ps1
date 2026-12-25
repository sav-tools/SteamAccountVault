# Runs INSIDE Windows Sandbox only; see Start-Sandbox.ps1. It installs,
# upgrades and uninstalls the real SAV and deletes its data, so it refuses to
# run anywhere else. Pages are driven through their real controls.
$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ne 'WDAGUtilityAccount' -or -not (Test-Path 'C:\in\new-setup.exe')) { throw 'this script runs in Windows Sandbox only' }
$app = 'Steam Account Vault'
$old = 'C:\in\old-setup.exe'; $new = 'C:\in\new-setup.exe'
$inst = Join-Path $env:LOCALAPPDATA 'Programs\SteamAccountVault'
$exe = Join-Path $inst 'SteamAccountVault.exe'
$data = Join-Path $env:LOCALAPPDATA 'SteamAccountVault'
$un = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SteamAccountVault'
$reg = 'HKCU:\Software\SteamAccountVault'
$link = Join-Path ([Environment]::GetFolderPath('Desktop')) "$app.lnk"
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) $app
$steam = 'C:\Program Files (x86)\Steam'
$script:failed = 0; $script:passed = 0; $script:shot = 0
function Write-Log([string]$t) { [IO.File]::AppendAllText('C:\out\result.txt', $t + "`r`n") }
function Check([bool]$ok, [string]$what) {
    if ($ok) { $script:passed++; Write-Log "PASS  $what" } else { $script:failed++; Write-Log "FAIL  $what"; Save-Screen "fail" }
}
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, System.IO.Compression.FileSystem
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class Ui {
  delegate bool Cb(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(Cb c, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, Cb c, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr h, int m, IntPtr w, StringBuilder l);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [StructLayout(LayoutKind.Sequential)] public struct Rect { public int L, T, R, B; }
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] static extern void mouse_event(int f, int x, int y, int d, IntPtr e);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, int f);
  // A real mouse click, x and y from the control's corner; -1 is its middle.
  public static void Click(IntPtr h, int x, int y) {
    Rect r; SetForegroundWindow(GetAncestor(h, 2)); System.Threading.Thread.Sleep(120); GetWindowRect(h, out r);
    SetCursorPos(x < 0 ? (r.L + r.R) / 2 : r.L + x, y < 0 ? (r.T + r.B) / 2 : r.T + y);
    System.Threading.Thread.Sleep(80); mouse_event(2, 0, 0, 0, IntPtr.Zero); System.Threading.Thread.Sleep(40); mouse_event(4, 0, 0, 0, IntPtr.Zero);
  }
  static string Str(Func<StringBuilder,int> f) { var s = new StringBuilder(2048); f(s); return s.ToString(); }
  public static string Class(IntPtr h) { return Str(s => GetClassNameW(h, s, 200)); }
  public static string Title(IntPtr h) { return Str(s => GetWindowTextW(h, s, 2000)); }
  public static string Text(IntPtr h) { return Str(s => (int)SendMessageW(h, 0x000D, (IntPtr)2000, s)); }
  // Installer and message-box windows of the program under test.
  public static List<IntPtr> Dialogs(string title) {
    var r = new List<IntPtr>();
    EnumWindows((h, l) => { if (IsWindowVisible(h) && Class(h) == "#32770" && Title(h).Contains(title)) r.Add(h); return true; }, IntPtr.Zero);
    return r;
  }
  public static List<IntPtr> Children(IntPtr p) {
    var r = new List<IntPtr>(); EnumChildWindows(p, (h, l) => { if (IsWindowVisible(h)) r.Add(h); return true; }, IntPtr.Zero); return r;
  }
}
'@
[void][Ui]::SetProcessDPIAware()
function Save-Screen([string]$name) {
    try {
        $script:shot++
        $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
        $bmp = New-Object Drawing.Bitmap $b.Width, $b.Height
        $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size); $g.Dispose()
        $bmp.Save(('C:\out\{0:00}-{1}.png' -f $script:shot, $name)); $bmp.Dispose()
    } catch { Write-Log "      (no screenshot: $($_.Exception.Message))" }
}
function Find-Control([string]$text, [string]$class = 'Button') {
    foreach ($d in [Ui]::Dialogs($app)) {
        foreach ($c in [Ui]::Children($d)) {
            if ([Ui]::Class($c) -ne $class) { continue }
            if ($text -and ([Ui]::Text($c) -replace '&', '') -notlike $text) { continue }
            return $c
        }
    }
    return [IntPtr]::Zero
}
function Wait-Control([string]$text, [string]$class = 'Button', [int]$seconds = 90) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) {
        $c = Find-Control $text $class
        if ($c -ne [IntPtr]::Zero -and [Ui]::IsWindowEnabled($c)) { Start-Sleep -Milliseconds 150; return $c }
        Start-Sleep -Milliseconds 100
    }
    Save-Screen 'timeout'
    $seen = foreach ($d in [Ui]::Dialogs($app)) { foreach ($c in [Ui]::Children($d)) { [Ui]::Class($c) + ':' + [Ui]::Text($c) } }
    throw "no control '$text' ($class) in time; on screen: $($seen -join ' | ')"
}
# Real mouse clicks: posted button messages can be dropped by Windows, and a
# click is what a user does.
function Push-Button([string]$text) { [Ui]::Click((Wait-Control $text), -1, -1); Start-Sleep -Milliseconds 400 }
function Test-Checked([IntPtr]$c) { return [int][Ui]::SendMessageW($c, 0x00F0, [IntPtr]::Zero, [IntPtr]::Zero) -eq 1 }
function Get-BoxText {   # the text of the message box on top of the installer
    foreach ($d in [Ui]::Dialogs($app)) {
        $k = [Ui]::Children($d)
        if (@($k | Where-Object { [Ui]::Class($_) -eq 'Button' }).Count -le 2 -and $k.Count -le 5) {
            return (@($k | Where-Object { [Ui]::Class($_) -eq 'Static' } | ForEach-Object { [Ui]::Text($_) }) -join ' ')
        }
    }
    return ''
}
# The second item of the components tree is "Desktop shortcut".
function Get-DesktopItem {
    $t = Wait-Control '' 'SysTreeView32'
    $first = [Ui]::SendMessageW($t, 0x110A, [IntPtr]0, [IntPtr]::Zero)
    return @($t, [Ui]::SendMessageW($t, 0x110A, [IntPtr]1, $first))
}
function Test-DesktopTicked {
    $i = Get-DesktopItem
    $state = [int][Ui]::SendMessageW($i[0], 0x1127, $i[1], [IntPtr]0xF000)
    return (($state -shr 12) -band 15) -eq 2
}
function Switch-DesktopItem {
    $i = Get-DesktopItem
    $row = [int][Ui]::SendMessageW($i[0], 0x111C, [IntPtr]::Zero, [IntPtr]::Zero)
    [Ui]::Click($i[0], [int]($row * 0.55), [int]($row * 1.6))
    Start-Sleep -Milliseconds 300
}
function Get-Digest([string]$dir) {
    if (-not (Test-Path -LiteralPath $dir)) { return 'absent' }
    (@(Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Sort-Object FullName | ForEach-Object { $_.FullName + '|' + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join "`n").GetHashCode()
}
function Get-SteamState { (Get-Digest $steam).ToString() + '|' + ((Get-ItemProperty 'HKCU:\Software\Valve\Steam' | Select-Object AutoLoginUser, RememberPassword, SteamPath) -join '') }
function Get-LinkTarget([string]$p) { (New-Object -ComObject WScript.Shell).CreateShortcut($p) }
function Stop-Sav { Get-Process SteamAccountVault -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 800 }
function Wait-Sav([int]$seconds = 40) {
    for ($i = 0; $i -lt $seconds * 2; $i++) {
        $p = Get-Process SteamAccountVault -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
        if ($p) { Start-Sleep -Seconds 3; return $p }
        Start-Sleep -Milliseconds 500
    }
    return $null
}
# Not Start-Process -Wait: that also waits for what the setup starts, and after
# an update the setup starts SAV.
function Invoke-Setup([string]$file, [string[]]$options) {
    $p = Start-Process -FilePath $file -ArgumentList $options -PassThru
    [void]$p.Handle   # or ExitCode is empty afterwards
    if (-not $p.WaitForExit(120000)) { throw "$(Split-Path $file -Leaf) $options did not finish in two minutes" }
    return $p.ExitCode
}
# Walks the setup's pages. $tick: $null leaves the desktop box as offered.
function Install-ByHand([string]$tag, $tick, [bool]$launch, [switch]$Shots) {
    Start-Process -FilePath $new
    Push-Button 'I Agree'
    $script:offered = Test-DesktopTicked
    if ($null -ne $tick -and $script:offered -ne $tick) {
        Switch-DesktopItem
        if ((Test-DesktopTicked) -ne $tick) { throw 'the click did not change the desktop shortcut box' }
    }
    if ($Shots) { Save-Screen "$tag-options" }
    Push-Button 'Next >'
    Push-Button 'Install'
    $c = Wait-Control "Start $app"
    $script:launchOffered = Test-Checked $c
    if ($Shots) { Save-Screen "$tag-finish" }
    if ($script:launchOffered -ne $launch) { Push-Button "Start $app" }
    Push-Button 'Finish'
    for ($i = 0; $i -lt 60 -and [Ui]::Dialogs($app).Count; $i++) { Start-Sleep -Milliseconds 250 }
}
# Opens the uninstaller and stops on the data page.
function Open-Uninstaller { Start-Process -FilePath (Join-Path $inst 'Uninstall.exe'); Push-Button 'Next >'; [void](Wait-Control 'Keep my SAV data*') }
function Complete-Uninstall([string]$tag) {   # from the closing message on
    [void](Wait-Control 'OK'); $t = Get-BoxText
    if ($tag) { Save-Screen $tag }
    Push-Button 'OK'; Push-Button 'Close'
    for ($i = 0; $i -lt 60 -and [Ui]::Dialogs($app).Count; $i++) { Start-Sleep -Milliseconds 250 }
    return $t
}
function Uninstall-Silently {
    [void](Invoke-Setup (Join-Path $inst 'Uninstall.exe') @('/S'))
    for ($i = 0; $i -lt 60 -and (Test-Path -LiteralPath $inst); $i++) { Start-Sleep -Milliseconds 500 }
    Start-Sleep -Milliseconds 500
}
# Names SAV uses in its data folder, as stand-ins: the ones only a killed process
# or an older version leaves. The rest are made by SAV's own shipped code, see
# Add-RealFiles. UninstallDataListTests compares the uninstaller's list with it.
$names = @('accounts.db', 'accounts.db-wal', 'accounts.db-shm', 'accounts.db-journal', 'accounts.db.tmp', 'accounts.db.bak', 'accounts.db.bak.1',
    'accounts.db.bak.new', 'accounts.db.bak.tmp', 'accounts.db.owed', 'accounts.db.bak-wal', 'accounts.db.bak.kept-20260101-000000-2', 'accounts.db.bak.kept-20260101-000000-0123456789abcdef0123456789abcdef', 'accounts.db.bak.kept-20260101-000000-wal', 'accounts.db.damaged-20260101-000000-3-journal', 'accounts.before-rekey-20260101-000000.db', 'accounts.before-rekey-20260101-000000.db.tmp', 'accounts.db.bak.new.tmp', 'accounts.db.bak.new.tmp-journal', 'accounts.db.bak.new.kept-20260101-000000', 'demo.db.owed', 'demo.db.bak.new.kept-20260101-000000', 'accounts.db.bak.1.tmp', 'accounts.db.bak.1.owed', 'accounts.db.bak.kept-20260101-000000', 'accounts.db.bak.1.kept-20260101-000000-2',
    'accounts.db.damaged-20260101-000000', 'accounts.db.damaged-20260101-000000-wal', 'accounts.before-rekey-20260101-000000.db', 'accounts.settings.json', 'accounts.settings.json.tmp',
    'demo.db', 'demo.db.bak', 'demo.db.bak.1', 'demo.settings.json', 'errors.log', 'errors.log.1', 'catalog.json', 'catalog.json.bak', 'catalog.json.lock', 'appearance.txt', 'appearance.txt.lock',
    'updates\update-state.json', 'updates\pending-update.json', 'updates\SAV_v1.0.4_Setup.exe', 'updates\SAV_v1.0.4_Setup.exe.partial', 'updates\SAV_v1.0.4_Portable_win-x64.zip')
function Add-SeedData([string[]]$extra) {
    foreach ($n in $names + $extra) {
        if (-not $n) { continue }
        $f = Join-Path $data $n
        if (Test-Path -LiteralPath $f) { continue }   # SAV's own, possibly in use
        New-Item -ItemType Directory -Force -Path (Split-Path $f) | Out-Null
        [IO.File]::WriteAllText($f, "stand-in $n")
    }
}
# SAV's shipped store and recovery code fill the data folder with the files they
# really leave (tools\security-test\RecoveryArtifacts.cs).
function Add-RealFiles {
    $o = & 'C:\harness\SavSecurityTest.exe' 'recovery-files' $data
    if ($LASTEXITCODE -ne 0) { throw "the test program failed: $($o -join ' | ')" }
    return @($o | Where-Object { $_ -like 'INFO  made *' } | ForEach-Object { $_.Substring(11) })
}
function Get-Left { @(Get-ChildItem -LiteralPath $data -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($data.Length + 1) } | Sort-Object) }
# The program folder, the registration, both shortcuts and the data.
function Get-Everything {
    $r = foreach ($k in $un, $reg) { if (Test-Path $k) { $i = Get-Item $k; $i.GetValueNames() | Where-Object { $_ -ne 'UpdateResult' } | Sort-Object | ForEach-Object { "$k|$_|$($i.GetValue($_))" } } else { "$k absent" } }
    return (@((Get-Digest $inst), ($r -join "`n").GetHashCode(), (Get-Digest $menu), $(if (Test-Path -LiteralPath $link) { (Get-FileHash -LiteralPath $link).Hash } else { 'none' }), (Get-Digest $data)) -join ' ')
}
# The button in the box on top, not the one of the same name behind it.
function Push-BoxButton([string]$text, [int]$seconds = 90) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) {
        foreach ($d in [Ui]::Dialogs($app)) {
            $k = [Ui]::Children($d)
            if ($k.Count -gt 5) { continue }
            foreach ($c in $k) {
                if ([Ui]::Class($c) -eq 'Button' -and ([Ui]::Text($c) -replace '&', '') -eq $text) { $t = Get-BoxText; Start-Sleep -Milliseconds 200; [Ui]::Click($c, -1, -1); Start-Sleep -Milliseconds 500; return $t }
            }
        }
        Start-Sleep -Milliseconds 100
    }
    Save-Screen 'timeout'; throw "no box with '$text' in time"
}
function Wait-NoWindow { for ($i = 0; $i -lt 120 -and [Ui]::Dialogs($app).Count; $i++) { Start-Sleep -Milliseconds 250 } }
# Set-Acl opens the key for writing, which the rule itself then forbids.
function Set-RegistryDeny([bool]$on) {
    $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($un.Substring(6), [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Security.AccessControl.RegistryRights]'ReadPermissions, ChangePermissions')
    $acl = $k.GetAccessControl(); $rule = New-Object Security.AccessControl.RegistryAccessRule('Everyone', 'SetValue', 'Deny')
    if ($on) { $acl.AddAccessRule($rule) } else { [void]$acl.RemoveAccessRule($rule) }
    $k.SetAccessControl($acl); $k.Close()
}
function Remove-AllData { if (Test-Path -LiteralPath $data) { cmd /c rd /s /q "$data" } }

try {
    Write-Log ("Windows " + [Environment]::OSVersion.Version + ", Windows Sandbox, no network")
    # Smart App Control, if this Windows has it on. Only ever changed here, in a
    # machine that is erased when it closes, and only when asked for.
    $ci = 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy'
    $sac = (Get-ItemProperty $ci -ErrorAction SilentlyContinue).VerifiedAndReputablePolicyState
    Write-Log "Smart App Control state in this sandbox: $sac (1 is on)"
    if ($sac -eq 1) {
        foreach ($f in $old, $new) {
            $blocked = $false
            try { $p = Start-Process -FilePath $f -PassThru; Start-Sleep -Seconds 2; Stop-Process $p -Force -ErrorAction SilentlyContinue } catch { $blocked = $_.Exception.Message -like '*Application Control*' }
            Write-Log "      $(Split-Path $f -Leaf) with it on: $(if ($blocked) { 'BLOCKED' } else { 'started' })"
        }
        if (-not (Test-Path 'C:\in\smart-app-control-off.txt')) { throw 'Smart App Control is on; see Start-Sandbox.ps1 -SmartAppControlOff' }
        Set-ItemProperty $ci VerifiedAndReputablePolicyState 0 -Type DWord
        & CiTool.exe --refresh -json | Out-Null
        Start-Sleep -Seconds 3
        Write-Log '      turned off inside this sandbox for the rest of the test'
    }

    # A decoy Steam: files and settings that nothing here may change.
    New-Item -ItemType Directory -Force -Path "$steam\config", "$steam\userdata\decoy" | Out-Null
    [IO.File]::WriteAllText("$steam\config\loginusers.vdf", "`"users`"`n{`n}`n")
    [IO.File]::WriteAllText("$steam\config\config.vdf", "`"InstallConfigStore`"`n{`n}`n")
    [IO.File]::WriteAllText("$steam\userdata\decoy\keep.txt", 'decoy')
    New-Item -Force 'HKCU:\Software\Valve\Steam' | Out-Null
    Set-ItemProperty 'HKCU:\Software\Valve\Steam' AutoLoginUser 'decoy'
    Set-ItemProperty 'HKCU:\Software\Valve\Steam' RememberPassword 1 -Type DWord
    Set-ItemProperty 'HKCU:\Software\Valve\Steam' SteamPath 'c:/program files (x86)/steam'
    $steamBefore = Get-SteamState

    # -SecondPartOnly, while working on the later cases. Never a full result.
    $rollbackOnly = Test-Path 'C:\in\rollback-only.txt'
    $part = $rollbackOnly -or (Test-Path 'C:\in\second-part-only.txt')
    if (-not $part) {
    # ---- 1. the released 1.0.3, used once, then a failed and a clean update
    Check ((Invoke-Setup $old @('/S')) -eq 0) '1  released 1.0.3 installs'
    Start-Process $exe; $p = Wait-Sav
    Check ($null -ne $p) '1  1.0.3 starts'
    Stop-Sav
    Check (Test-Path -LiteralPath "$data\accounts.db") '1  1.0.3 made its data'
    $dataBefore = Get-Digest $data; $progBefore = Get-Digest $inst
    $h = [IO.File]::Open("$inst\zh-Hant\WindowsBase.resources.dll", 'Open', 'Read', 'Read')
    $code = Invoke-Setup $new @('/S', '/UPDATE'); $h.Dispose()
    Check ($code -eq 5) "1  an update that cannot finish says so (exit $code, 5 expected)"
    $p = Wait-Sav
    Check ($null -ne $p -and $p.MainModule.FileVersionInfo.FileVersion -like '1.0.3*') '1  1.0.3 is started again after the failed update'
    Stop-Sav
    Check ((Get-Digest $inst) -eq $progBefore) '1  every 1.0.3 program file is back'
    Check (-not (Test-Path -LiteralPath $link)) '1  the failed update put nothing on the desktop'
    $code = Invoke-Setup $new @('/S', '/UPDATE')
    Check ($code -eq 0) "1  the update installs (exit $code)"
    $p = Wait-Sav
    Check ($null -ne $p -and $p.MainModule.FileVersionInfo.FileVersion -like '1.0.4*') '1  1.0.4 starts by itself after the update, with the 1.0.3 data'
    Save-Screen 'app-after-update'
    Stop-Sav
    Check (-not (Test-Path -LiteralPath $link)) '1  an update from inside SAV adds no desktop shortcut'

    # ---- 2. an upgrade by hand: ticked, because 1.0.3 never asked
    $dataBefore = Get-Digest $data
    Install-ByHand 'upgrade' $null $false -Shots
    Check $script:offered '2  upgrade by hand over an install that was never asked: box ticked'
    Check $script:launchOffered '2  "Start" box ticked by default'
    Check ($null -eq (Get-Process SteamAccountVault -ErrorAction SilentlyContinue)) '2  unticked "Start": SAV does not start'
    Check (Test-Path -LiteralPath $link) '2  desktop shortcut created'
    Check ((Get-Digest $data) -eq $dataBefore) '2  SAV data unchanged by the upgrade'
    $linkBefore = (Get-FileHash -LiteralPath $link).Hash
    $h = [IO.File]::Open("$inst\cs\WindowsBase.resources.dll", 'Open', 'Read', 'Read')
    $code = Invoke-Setup $new @('/S', '/UPDATE'); $h.Dispose(); [void](Wait-Sav); Stop-Sav
    Check ($code -eq 5 -and (Get-FileHash -LiteralPath $link).Hash -eq $linkBefore) '2  a failed update leaves the shortcuts alone'
    $code = Invoke-Setup $new @('/S', '/UPDATE'); [void](Wait-Sav); Stop-Sav
    Check ($code -eq 0 -and (Get-FileHash -LiteralPath $link).Hash -eq $linkBefore) '2  an update leaves the desktop shortcut byte for byte'
    Check ((Get-LinkTarget "$menu\$app.lnk").TargetPath -eq $exe) '2  Start menu shortcut still there after the update'

    # ---- 3. the user's earlier answer is respected
    Remove-Item -LiteralPath $link
    Install-ByHand 'again' $null $false
    Check (-not $script:offered -and -not (Test-Path -LiteralPath $link)) '3  a deleted icon does not come back: box unticked, none created'
    Install-ByHand 'again' $true $false
    Check (Test-Path -LiteralPath $link) '3  ticking the box again creates it'
    Install-ByHand 'again' $false $false
    Check ($script:offered -and -not (Test-Path -LiteralPath $link)) '3  unticking it on an upgrade removes it'

    # ---- 4. uninstall, default answer: the data stays
    Install-ByHand 'again' $true $false
    $dataBefore = Get-Digest $data
    Open-Uninstaller
    Check (Test-Checked (Wait-Control 'Keep my SAV data*')) '4  "Keep" is selected by default'
    Check (-not (Test-Checked (Wait-Control 'Delete my SAV data*'))) '4  "Delete" is not'
    Save-Screen 'uninstall-data-page'
    Push-Button 'Uninstall'
    $t = Complete-Uninstall 'uninstall-kept'
    Check ($t -like '*were kept at*') '4  the closing message says the data was kept'
    Check ((Get-Digest $data) -eq $dataBefore) '4  SAV data unchanged'
    Check (-not (Test-Path -LiteralPath $inst)) '4  program folder removed'
    Check (-not (Test-Path -LiteralPath $link) -and -not (Test-Path -LiteralPath $menu)) '4  desktop and Start menu shortcuts removed'
    Check (-not (Test-Path $un) -and -not (Test-Path $reg)) '4  registry entries removed'

    # ---- 5. a new install, every default, started from the last page
    Install-ByHand 'fresh' $null $true
    Check ($script:offered -and $script:launchOffered) '5  new install: both boxes ticked by default'
    $p = Wait-Sav
    Check ($null -ne $p -and $p.Path -eq $exe) '5  SAV starts from the last page'
    Save-Screen 'app-from-finish-page'
    Stop-Sav
    $l = Get-LinkTarget $link
    Check ($l.TargetPath -eq $exe -and $l.WorkingDirectory -eq $inst -and $l.IconLocation -like "$exe*") '5  desktop shortcut: target, folder and icon'
    Check ((Get-LinkTarget "$menu\$app.lnk").TargetPath -eq $exe) '5  Start menu shortcut opens SAV'
    Check ((Get-LinkTarget "$menu\Uninstall $app.lnk").TargetPath -eq "$inst\Uninstall.exe") '5  Start menu shortcut opens the uninstaller'
    Start-Process -FilePath $link; $p = Wait-Sav
    Check ($null -ne $p -and $p.Path -eq $exe) '5  the desktop shortcut starts SAV'
    Stop-Sav
    $u = Get-ItemProperty $un
    Check ($u.DisplayName -eq $app -and $u.DisplayVersion -eq '1.0.4' -and $u.Publisher -eq 'sav-tools') '5  Installed apps: name, version, publisher'
    Check ($u.DisplayIcon -eq $exe -and $null -ne [Drawing.Icon]::ExtractAssociatedIcon($exe)) '5  Installed apps: icon'
    Check ($u.UninstallString -eq "`"$inst\Uninstall.exe`"" -and $u.InstallLocation -eq $inst -and $u.EstimatedSize -gt 100000) '5  Installed apps: uninstall command, folder, size'
    Start-Process 'ms-settings:appsfeatures'; Start-Sleep -Seconds 12; Save-Screen 'installed-apps'
    Get-Process SystemSettings -ErrorAction SilentlyContinue | Stop-Process -Force

    # ---- 6. "Delete" while a portable copy is using the data
    [IO.Compression.ZipFile]::ExtractToDirectory('C:\in\new-portable.zip', 'C:\portable')
    Start-Process (Get-ChildItem 'C:\portable' -Recurse -Filter SteamAccountVault.exe | Select-Object -First 1).FullName
    Check ($null -ne (Wait-Sav)) '6  portable copy running'
    # Names of the user's own that come close to SAV's dated ones.
    $mine = @('accounts.db.my own copy', 'my notes.txt', 'my folder\accounts.db', 'accounts.db.bak.kept-personal-backup.txt', 'accounts.db.bak.kept-20260101-000000 - Copy',
              'accounts.db.bak.kept-20260101-000000-copy', 'accounts.db.damaged-20260101-000000.txt', 'accounts.before-rekey-personal-backup.db', 'accounts.before-rekey-20260101-000000.db.txt')
    Add-SeedData $mine
    $count = @(Get-ChildItem -LiteralPath $data -Recurse -File).Count
    Open-Uninstaller; Push-Button 'Delete my SAV data'
    Push-Button 'Uninstall'; [void](Wait-Control 'OK'); $t = Get-BoxText; Save-Screen 'delete-refused-running'; Push-Button 'OK'
    Check ($t -like '*is running and is using this data*') '6  deleting is refused while a portable copy runs'
    Check (@(Get-ChildItem -LiteralPath $data -Recurse -File).Count -ge $count -and (Test-Path -LiteralPath $exe)) '6  nothing deleted, nothing uninstalled'
    Stop-Sav

    # ---- 7. "Delete", first answered No, then Yes
    Push-Button 'Uninstall'; [void](Wait-Control 'No'); $t = Get-BoxText; Save-Screen 'delete-confirm'; Push-Button 'No'
    Check ($t -like '*cannot be undone*') '7  deleting asks again and says it cannot be undone'
    Check ((Test-Path -LiteralPath "$data\accounts.db") -and (Test-Path -LiteralPath $exe)) '7  "No" goes back: nothing deleted, nothing uninstalled'
    Push-Button 'Uninstall'; Push-Button 'Yes'
    $t = Complete-Uninstall 'uninstall-deleted-with-own-files'
    $left = Get-Left
    Check (($left -join '|') -eq (($mine | Sort-Object) -join '|')) "7  only the user's own files are left ($($left -join ', '))"
    Check ($t -like '*Your SAV data was deleted.*other files*SAV did not create*') '7  the closing message says whose files are left'
    Check (-not (Test-Path -LiteralPath $inst)) '7  program folder removed'

    # ---- 8. "Delete" with nothing but SAV's files
    Remove-AllData; [void](Invoke-Setup $new @('/S'))
    Check (Test-Path -LiteralPath $link) '8  a new silent install creates the desktop shortcut'
    $made = Add-RealFiles
    foreach ($m in $made) { Write-Log "      left by the shipped code: $m" }
    Check (($made -contains 'accounts.db.owed') -and @($made -like 'accounts.db.bak.new.kept-*').Count -gt 0 -and @($made -like 'demo.db.bak.new.kept-*').Count -gt 0) "8  the shipped recovery code left its real files ($($made.Count))"
    Add-SeedData @()
    Open-Uninstaller; Push-Button 'Delete my SAV data'; Push-Button 'Uninstall'; Push-Button 'Yes'
    $t = Complete-Uninstall 'uninstall-deleted'
    Check (-not (Test-Path -LiteralPath $data)) '8  every file SAV creates is deleted, and the folder'
    Check ($t -like '*Your SAV data was deleted.*') '8  the closing message says so'

    # ---- 9. links: nothing is deleted through one
    [void](Invoke-Setup $new @('/S')); New-Item -ItemType Directory -Force 'C:\elsewhere', $data | Out-Null
    [IO.File]::WriteAllText('C:\elsewhere\update-state.json', 'not SAV data')
    [IO.File]::WriteAllText("$data\accounts.db", 'stand-in')
    cmd /c mklink /J "$data\updates" 'C:\elsewhere' | Out-Null
    Open-Uninstaller; Push-Button 'Delete my SAV data'; Push-Button 'Uninstall'; Push-Button 'Yes'; $script:closing = Complete-Uninstall ''
    Check ((Test-Path 'C:\elsewhere\update-state.json') -and -not (Test-Path -LiteralPath "$data\accounts.db")) '9  "updates" is a link: its target is untouched'
    Check ($script:closing -like '*NOT all of your SAV data*') '9  and the closing message says that not all of it was deleted'
    Remove-AllData; [void](Invoke-Setup $new @('/S'))
    [IO.File]::WriteAllText('C:\elsewhere\accounts.db', 'not SAV data')
    cmd /c mklink /J "$data" 'C:\elsewhere' | Out-Null
    Open-Uninstaller; Push-Button 'Delete my SAV data'; Push-Button 'Uninstall'; Push-Button 'Yes'; $t = Complete-Uninstall ''
    Check ((Test-Path 'C:\elsewhere\accounts.db') -and $t -like '*NOT deleted*link*') '9  the data folder is a link: nothing deleted, and it says so'
    cmd /c rd "$data"

    # ---- 10. a database another program holds: the backups stay too
    [void](Invoke-Setup $new @('/S')); Add-SeedData @()
    $h = [IO.File]::Open("$data\accounts.db", 'Open', 'Read', 'Read'); $count = @(Get-ChildItem -LiteralPath $data -Recurse -File).Count
    Open-Uninstaller; Push-Button 'Delete my SAV data'; Push-Button 'Uninstall'; Push-Button 'Yes'; $t = Complete-Uninstall ''; $h.Dispose()
    Check (@(Get-ChildItem -LiteralPath $data -Recurse -File).Count -eq $count -and $t -like '*NOT deleted*another program*') '10 database in use: no backup deleted, and it says so'

    # ---- 10b. a backup another program holds, then a file Windows protects
    [void](Invoke-Setup $new @('/S')); Remove-AllData; [void](Add-RealFiles); [IO.File]::WriteAllText("$data\my notes.txt", 'mine')
    $kept = @(Get-ChildItem -LiteralPath $data -Filter 'accounts.db.bak.new.kept-*')[0].FullName
    $h = [IO.File]::Open($kept, 'Open', 'Read', 'Read')
    Open-Uninstaller; Push-Button 'Delete my SAV data'; Push-Button 'Uninstall'; Push-Button 'Yes'; $t = Complete-Uninstall 'uninstall-partial'; $h.Dispose()
    $left = Get-Left
    Check (($left -join '|') -eq ((@((Split-Path $kept -Leaf), 'my notes.txt') | Sort-Object) -join '|')) "10 a backup in use: only that and the user's file are left ($($left -join ', '))"
    Check ($t -like '*NOT all of your SAV data*copy of your account list*' -and $t -cnotlike '*Your SAV data was deleted*') '10 the closing message does not claim that everything was deleted'
    [void](Invoke-Setup $new @('/S')); Remove-AllData; [void](Add-RealFiles)
    cmd /c icacls "$data" /deny "*S-1-1-0:(DC)" | Out-Null; cmd /c icacls "$data\accounts.db.owed" /deny "*S-1-1-0:(D)" | Out-Null
    Open-Uninstaller; Push-Button 'Delete my SAV data'; Push-Button 'Uninstall'; Push-Button 'Yes'; $t = Complete-Uninstall ''
    cmd /c icacls "$data" /remove:d "*S-1-1-0" | Out-Null; cmd /c icacls "$data\accounts.db.owed" /remove:d "*S-1-1-0" | Out-Null
    Check (((Get-Left) -join '|') -eq 'accounts.db.owed' -and $t -like '*NOT all of your SAV data*') '10 a file Windows does not allow to be deleted: reported the same way'
    Remove-AllData

    # ---- 11. silent uninstall, and a shortcut of the user's own
    [IO.File]::WriteAllText($link, 'the user made this')
    [void](Invoke-Setup $new @('/S')); $dataBefore = Get-Digest $data
    Check ([IO.File]::ReadAllText($link) -eq 'the user made this') "11 the user's own shortcut of the same name is not replaced"
    Uninstall-Silently
    Check (-not (Test-Path -LiteralPath $inst) -and (Get-Digest $data) -eq $dataBefore) '11 a silent uninstall keeps the data'
    Check ((Test-Path -LiteralPath $link)) "11 the user's own shortcut survives the uninstall"
    Remove-Item -LiteralPath $link; Remove-AllData
    [void](Invoke-Setup $new @('/S')); Start-Process -FilePath (Join-Path $inst 'Uninstall.exe'); Push-Button 'Next >'
    $t = Complete-Uninstall ''
    Check ($t -notlike '*kept*' -and $t -notlike '*deleted*') '11 no SAV data: no question, and no claim about data'

    }

    if (-not $rollbackOnly) {
    # ---- 13. upgrades by hand that fail or are cancelled: 1.0.3 stays whole
    Remove-AllData
    [void](Invoke-Setup $old @('/S')); Start-Process $exe; [void](Wait-Sav); Stop-Sav
    $before = Get-Everything
    Start-Process -FilePath $new; Push-Button 'I Agree'; Push-Button 'Next >'; Push-Button 'Cancel'; [void](Push-BoxButton 'Yes'); Wait-NoWindow
    Check ((Get-Everything) -eq $before) '13 cancelled before installing: nothing changed'
    foreach ($at in 'cs', 'zh-Hant') {
        $h = [IO.File]::Open("$inst\$at\WindowsBase.resources.dll", 'Open', 'Read', 'Read')
        Start-Process -FilePath $new; Push-Button 'I Agree'; Push-Button 'Next >'; Push-Button 'Install'
        [void](Push-BoxButton 'Cancel'); Start-Sleep -Seconds 1
        if ($at -eq 'cs') { Save-Screen 'upgrade-cancelled' }
        $mixed = (Get-Digest $inst)
        Push-Button 'Cancel'; $t = Push-BoxButton 'OK'; $h.Dispose(); Wait-NoWindow
        Check ($mixed -ne $before.Split(' ')[0]) "13 $at in use, Cancel pressed: new files had been written"
        Check ($t -like '*was not upgraded*back in place*') "13 $at in use: the setup says the old version is back"
        Check ((Get-Everything) -eq $before) "13 $at in use: files, registration, shortcuts and data are as before"
        Check ($null -eq (Get-Process SteamAccountVault -ErrorAction SilentlyContinue)) "13 $at in use: SAV was not started"
    }
    Start-Process $exe; $p = Wait-Sav
    Check ($null -ne $p -and $p.MainModule.FileVersionInfo.FileVersion -like '1.0.3*') '13 the old version still starts'
    Stop-Sav; $before = Get-Everything
    # No copy of the old version can be made (one file cannot be read).
    cmd /c icacls "$inst\SAV.Core.dll" /deny "*S-1-1-0:(RD)" | Out-Null
    $code = Invoke-Setup $new @('/S')
    cmd /c icacls "$inst\SAV.Core.dll" /remove:d "*S-1-1-0" | Out-Null
    Check ($code -eq 4 -and (Get-Everything) -eq $before) "13 no copy of the old version can be made: refused, nothing changed (exit $code, 4 expected)"
    # The registration cannot be written: the files are already in by then.
    Set-RegistryDeny $true
    $code = Invoke-Setup $new @('/S')
    Set-RegistryDeny $false
    Check ($code -eq 5 -and (Get-Everything) -eq $before) "13 registration refused by Windows: everything is as before (exit $code, 5 expected)"
    Check ((Invoke-Setup $new @('/S')) -eq 0 -and (Get-ItemProperty $un).DisplayVersion -eq '1.0.4') '13 with nothing in the way the same upgrade works'
    Uninstall-Silently; Remove-AllData

    # ---- 14. a first install that fails leaves nothing
    New-Item -ItemType Directory -Force $inst | Out-Null
    cmd /c icacls "$inst" /deny "*S-1-1-0:(AD)" | Out-Null
    $code = Invoke-Setup $new @('/S')
    cmd /c icacls "$inst" /remove:d "*S-1-1-0" | Out-Null
    Check ($code -eq 5 -and @(Get-ChildItem -LiteralPath $inst -Recurse -Force).Count -eq 0) "14 a first install that fails removes what it wrote (exit $code, 5 expected)"
    Check (-not (Test-Path $un) -and -not (Test-Path $reg) -and -not (Test-Path -LiteralPath $menu) -and -not (Test-Path -LiteralPath $link)) '14 and registers nothing'
    Check ((Invoke-Setup $new @('/S')) -eq 0) '14 a second try in the same folder works'

    # ---- 15. links inside the program folder: nothing is written or deleted
    $far = 'C:\far'; New-Item -ItemType Directory -Force $far | Out-Null
    [IO.File]::WriteAllText("$far\WindowsBase.resources.dll", 'not SAV''s'); [IO.File]::WriteAllText("$far\other.txt", 'not SAV''s'); $farBefore = Get-Digest $far
    Move-Item -LiteralPath "$inst\cs" 'C:\cs-away'; cmd /c mklink /J "$inst\cs" $far | Out-Null
    $before = Get-Digest $inst
    $code = Invoke-Setup $new @('/S'); Check ($code -eq 2 -and (Get-Digest $far) -eq $farBefore -and (Get-Digest $inst) -eq $before) "15 a language folder is a link: the upgrade refuses, nothing changed (exit $code, 2 expected)"
    $code = Invoke-Setup $new @('/S', '/UPDATE'); $p = Wait-Sav; Stop-Sav
    Check ($code -eq 2 -and $null -ne $p -and (Get-Digest $far) -eq $farBefore -and (Get-Digest $inst) -eq $before) "15 so does an update, and SAV is started again (exit $code)"
    [void](Invoke-Setup "$inst\Uninstall.exe" @('/S')); Start-Sleep -Seconds 4
    Check ((Test-Path -LiteralPath $exe) -and (Test-Path $un) -and (Get-Digest $far) -eq $farBefore) '15 so does a silent uninstall'
    Start-Process -FilePath "$inst\Uninstall.exe"; Push-Button 'Next >'; Push-Button 'Uninstall'; [void](Wait-Control 'OK'); $t = Get-BoxText; Save-Screen 'uninstall-refused-link'; Push-Button 'OK'; Push-Button 'Close'; Wait-NoWindow
    Check ($t -like '*NOT removed*link*\cs*' -and (Test-Path -LiteralPath $exe)) '15 with pages, the uninstaller names the link'
    cmd /c rd "$inst\cs"; Move-Item -LiteralPath 'C:\cs-away' "$inst\cs"
    [IO.File]::WriteAllText("$far\target.dll", 'not SAV''s'); $farBefore = Get-Digest $far
    # A program file; one only an older version had; and the program itself, as a
    # link to nothing, which opening it to see whether SAV runs would create.
    foreach ($l in @('SAV.Core.dll', 'target.dll'), @('mscordaccore_amd64_amd64_10.0.1526.53008.dll', 'target.dll'), @('SteamAccountVault.exe', 'nothing.exe')) {
        $f = "$inst\$($l[0])"; $had = Test-Path -LiteralPath $f
        if ($had) { Move-Item -LiteralPath $f 'C:\file-away' }
        cmd /c mklink "$f" "$far\$($l[1])" | Out-Null
        Check ([bool]((Get-Item -LiteralPath $f -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) "15 ($($l[0]) is now a link)"
        $code = Invoke-Setup $new @('/S'); Check ($code -eq 2 -and (Get-Digest $far) -eq $farBefore) "15 $($l[0]) is a link: setup refuses, its target untouched (exit $code)"
        [void](Invoke-Setup "$inst\Uninstall.exe" @('/S')); Start-Sleep -Seconds 4
        Check ((Test-Path -LiteralPath "$inst\SAV.Steam.dll") -and (Test-Path $un) -and (Get-Digest $far) -eq $farBefore) "15 $($l[0]) is a link: so does a silent uninstall"
        cmd /c del "$f"
        if ($had) { Move-Item -LiteralPath 'C:\file-away' $f }
    }
    # A link of the user's own, under a name SAV does not use, is not its business.
    cmd /c mklink /J "$inst\my link" $far | Out-Null
    $h = [IO.File]::Open("$inst\zh-Hant\WindowsBase.resources.dll", 'Open', 'Read', 'Read'); $code = Invoke-Setup $new @('/S'); $h.Dispose()
    Check ($code -eq 5 -and (Get-Digest $far) -eq $farBefore) "15 the user's own link: a failed upgrade does not follow it (exit $code)"
    $code = Invoke-Setup $new @('/S'); Check ($code -eq 0 -and (Get-Digest $far) -eq $farBefore) '15 nor does one that works'
    [void](Invoke-Setup "$inst\Uninstall.exe" @('/S')); for ($i = 0; $i -lt 40 -and (Test-Path -LiteralPath $exe); $i++) { Start-Sleep -Milliseconds 500 }; Start-Sleep -Seconds 1
    Check ((@(Get-ChildItem -LiteralPath $inst -Force | ForEach-Object Name) -join '|') -eq 'my link' -and (Get-Digest $far) -eq $farBefore) '15 nor does the uninstall, which leaves only that link'
    cmd /c rd "$inst\my link"; cmd /c rd "$inst"

    # ---- 16. the program folder itself: a link, unreadable, or below a link
    cmd /c mklink /J "$inst" $far | Out-Null
    $code = Invoke-Setup $new @('/S'); Check ($code -eq 2 -and (Get-Digest $far) -eq $farBefore) "16 the program folder is a link: refused (exit $code)"
    cmd /c rd "$inst"
    New-Item -ItemType Directory $inst | Out-Null; [IO.File]::WriteAllText("$inst\mine.txt", 'mine')
    cmd /c icacls "$inst" /deny "*S-1-1-0:(RD)" | Out-Null
    $code = Invoke-Setup $new @('/S')
    cmd /c icacls "$inst" /remove:d "*S-1-1-0" | Out-Null
    Check ($code -eq 2 -and (@(Get-ChildItem -LiteralPath $inst -Recurse -Force | ForEach-Object Name) -join '|') -eq 'mine.txt') "16 a folder that will not be listed is not taken for an empty one (exit $code)"
    cmd /c rd /s /q "$inst"
    $parent = Split-Path $inst; Move-Item -LiteralPath $parent 'C:\programs-moved'; cmd /c mklink /J "$parent" 'C:\programs-moved' | Out-Null
    Check ((Invoke-Setup $new @('/S')) -eq 0 -and (Test-Path -LiteralPath $exe)) '16 a linked folder above it is a normal setup: installs'
    Uninstall-Silently
    Check (-not (Test-Path -LiteralPath $inst)) '16 and uninstalls'
    cmd /c rd "$parent"; Move-Item -LiteralPath 'C:\programs-moved' $parent
    }

    # ---- 17. the folder changes AFTER the setup failed, BEFORE it puts 1.0.3 back
    # With pages that happens when the failed window is closed, so there is time.
    # A link here leads to a folder of somebody else's, with SAV's file names in it.
    $canary = 'C:\canary'; $culture = 'UIAutomationTypes.resources.dll'
    function New-Canary {
        if (Test-Path -LiteralPath $canary) { cmd /c rd /s /q $canary }; New-Item -ItemType Directory $canary | Out-Null
        foreach ($n in @(Get-ChildItem -LiteralPath 'C:\cs-names' -File).Name + 'target.dll') { [IO.File]::WriteAllText("$canary\$n", "somebody else's $n") }
        return (Get-Digest $canary)
    }
    function Install-Old { Uninstall-Silently; $c = Invoke-Setup $old @('/S'); if ($c -ne 0) { throw "1.0.3 did not install ($c)" } }
    # Leaves the failed setup's window open; "Cancel" on it starts the rollback.
    # It fails in the second language folder: the setup's own current folder cannot
    # be moved, and "cs", the first one, is complete by then.
    function Stop-InTheMiddle([string]$option) {
        $h = [IO.File]::Open("$inst\de\WindowsBase.resources.dll", 'Open', 'Read', 'Read')
        if ($option) { Start-Process -FilePath $new -ArgumentList $option } else { Start-Process -FilePath $new }
        Push-Button 'I Agree'; Push-Button 'Next >'; Push-Button 'Install'
        [void](Push-BoxButton 'Cancel'); Start-Sleep -Seconds 1; $h.Dispose()
    }
    function Close-Failed([string]$shot) {
        Push-Button 'Cancel'; $t = ''
        try { if ($shot) { [void](Wait-Control 'OK' 'Button' 30); Save-Screen $shot }; $t = Push-BoxButton 'OK' 30 } catch { Write-Log "      no closing message: $($_.Exception.Message)" }
        Wait-NoWindow; return $t
    }
    function Test-SavStarts { for ($i = 0; $i -lt 12; $i++) { if (Get-Process SteamAccountVault -ErrorAction SilentlyContinue) { Start-Sleep 2; Stop-Sav; return $true }; Start-Sleep -Milliseconds 500 }; return $false }
    function Test-Repaired { return ((Invoke-Setup $new @('/S')) -eq 0 -and (Get-ItemProperty $un).DisplayVersion -eq '1.0.4' -and (Get-FileHash "$inst\cs\$culture").Hash -eq $script:newHash -and (Get-FileHash "$inst\SAV.Core.dll").Hash -eq $script:newCore) }
    if (Test-Path -LiteralPath $inst) { Uninstall-Silently }
    if ((Invoke-Setup $new @('/S')) -ne 0) { throw '1.0.4 did not install' }
    $script:newHash = (Get-FileHash "$inst\cs\$culture").Hash; $script:newCore = (Get-FileHash "$inst\SAV.Core.dll").Hash
    Copy-Item -LiteralPath "$inst\cs" 'C:\cs-names' -Recurse

    # a. a language folder becomes a link; upgrade by hand
    Install-Old; Stop-InTheMiddle ''
    $c = New-Canary; Move-Item -LiteralPath "$inst\cs" 'C:\cs-away'; cmd /c mklink /J "$inst\cs" $canary | Out-Null
    $mid = Get-Digest $inst; $t = Close-Failed 'rollback-refused-link'; $after = Get-Digest $inst; $started = Test-SavStarts
    Check ((Get-Digest $canary) -eq $c) '17a a folder became a link: the files behind it are untouched'
    Check ($after -eq $mid) '17a and no program file is changed any more'
    Check ($t -clike '*was not upgraded*NOT completely back in place*link*\cs*' -and $t -like "*before you start SAV*$new*" -and $t -notlike '*is back in place*') '17a the message says so and names the link'
    Check ((Get-ItemProperty $un).DisplayVersion -eq '1.0.3' -and -not $started) '17a 1.0.3 is still the registered version, and nothing is started'
    cmd /c rd "$inst\cs"; Move-Item -LiteralPath 'C:\cs-away' "$inst\cs"
    Check (Test-Repaired) '17a without the link, running the setup again repairs it'

    # b. one program file becomes a link; update started by SAV
    Install-Old; Stop-InTheMiddle '/UPDATE'
    $c = New-Canary; Move-Item -LiteralPath "$inst\SAV.Core.dll" 'C:\file-away'; cmd /c mklink "$inst\SAV.Core.dll" "$canary\target.dll" | Out-Null
    $t = Close-Failed ''; $started = Test-SavStarts
    Check ((Get-Digest $canary) -eq $c) '17b a file became a link: the file behind it is untouched'
    Check ((Get-ItemProperty $reg).UpdateResult -eq 'restore-failed') '17b the update is recorded as "restore-failed"'
    Check ($t -clike '*NOT completely back in place*link*\SAV.Core.dll*' -and $t -like "*before you start SAV*$new*" -and -not $started) '17b the message names it, and SAV is not started'
    cmd /c del "$inst\SAV.Core.dll"; Move-Item -LiteralPath 'C:\file-away' "$inst\SAV.Core.dll"
    Check (Test-Repaired) '17b without the link, running the setup again repairs it'

    # c. a silent update; the link appears between two tries of the rollback
    # One replaced file is held open, so the first try cannot finish.
    Install-Old; $c = New-Canary
    $steam103 = (Get-FileHash "$inst\SAV.Steam.dll").Hash; $h2 = $null; $second = $false
    $h = [IO.File]::Open("$inst\zh-Hant\WindowsBase.resources.dll", 'Open', 'Read', 'Read')
    $p = Start-Process -FilePath $new -ArgumentList '/S', '/UPDATE' -PassThru; [void]$p.Handle
    while (-not $p.HasExited -and -not $h2) {
        try { $x = [IO.File]::Open("$inst\SAV.Core.dll", 'Open', 'Read', 'Read'); if ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($x)).Replace('-', '') -eq $script:newCore) { $h2 = $x } else { $x.Dispose() } } catch { }
        Start-Sleep -Milliseconds 5
    }
    # Uninstall.exe is not reached, so SAV.Steam.dll back at 1.0.3 means: rolling back.
    $wasNew = $false
    while (-not $p.HasExited -and -not $second) {
        try { $now = (Get-FileHash "$inst\SAV.Steam.dll" -ErrorAction Stop).Hash; if ($now -ne $steam103) { $wasNew = $true } elseif ($wasNew) { $second = $true } } catch { }
        Start-Sleep -Milliseconds 5
    }
    Start-Sleep -Milliseconds 400   # the rest of the first try; one second lies between tries
    Move-Item -LiteralPath "$inst\cs" 'C:\cs-away'; cmd /c mklink /J "$inst\cs" $canary | Out-Null
    $swapped = -not $p.HasExited
    $t = ''; try { $t = Push-BoxButton 'OK' 30 } catch { Write-Log '      no closing message' }
    [void]$p.WaitForExit(60000); if ($h2) { $h2.Dispose() }; $h.Dispose(); $started = Test-SavStarts
    Check ($null -ne $h2 -and $second -and $swapped) '17c the link appeared while the rollback was trying again'
    Check ((Get-Digest $canary) -eq $c) '17c the files behind it are untouched'
    Check ($p.ExitCode -eq 5 -and (Get-ItemProperty $reg).UpdateResult -eq 'restore-failed') "17c exit $($p.ExitCode) (5 expected), recorded as ""restore-failed"""
    Check ($t -clike '*NOT completely back in place*link*\cs*' -and $t -like "*before you start SAV*$new*" -and -not $started) '17c the silent update tells the user, and SAV is not started'
    cmd /c rd "$inst\cs"; Move-Item -LiteralPath 'C:\cs-away' "$inst\cs"
    Check (Test-Repaired) '17c without the link, running the setup again repairs it'

    # d. a folder that Windows will not describe any more
    Install-Old; Stop-InTheMiddle ''
    cmd /c icacls "$inst\cs" /deny "*S-1-1-0:(RA)" | Out-Null; cmd /c icacls "$inst" /deny "*S-1-1-0:(RD)" | Out-Null
    $t = Close-Failed ''
    cmd /c icacls "$inst" /remove:d "*S-1-1-0" | Out-Null; cmd /c icacls "$inst\cs" /remove:d "*S-1-1-0" | Out-Null
    Check ($t -clike '*NOT completely back in place*does not let*\cs*' -and (Get-FileHash "$inst\SAV.Core.dll").Hash -eq $script:newCore) '17d a folder that cannot be examined: no file is touched, and the message says why'
    Check (Test-Repaired) '17d with access allowed, running the setup again repairs it'

    # e. a FIRST install fails; rolling back means deleting, here through a link
    Uninstall-Silently; New-Item -ItemType Directory -Force $inst | Out-Null
    cmd /c icacls "$inst" /deny "*S-1-1-0:(AD)" | Out-Null
    Start-Process -FilePath $new; Push-Button 'I Agree'; Push-Button 'Next >'; Push-Button 'Install'
    [void](Push-BoxButton 'Cancel'); Start-Sleep -Seconds 1
    cmd /c icacls "$inst" /remove:d "*S-1-1-0" | Out-Null
    $c = New-Canary; cmd /c mklink /J "$inst\cs" $canary | Out-Null
    $t = Close-Failed ''
    Check ((Get-Digest $canary) -eq $c) '17e first install: nothing is deleted behind the link'
    Check ($t -like '*was not installed*still there*link*\cs*' -and -not (Test-Path $un)) '17e the message says so, and nothing is registered'
    cmd /c rd "$inst\cs"
    Check (Test-Repaired) '17e without the link, running the setup again works'

    # f. a replaced file with 1.0.3's size and date but other bytes, held open so
    #    that it cannot be put back. Size and date must not pass for the content.
    # g. 1.0.3's own bytes, held so that nobody can read them: unknown, not "back".
    # h. the right bytes under another date, held but readable: that is 1.0.3's file.
    foreach ($case in 'f', 'g', 'h') {
        Install-Old; $v = "$inst\cs\$culture"
        $bytes = [IO.File]::ReadAllBytes($v); $time = [IO.File]::GetLastWriteTimeUtc($v); $hash = (Get-FileHash $v).Hash
        Stop-InTheMiddle '/UPDATE'
        $replaced = (Get-FileHash $v).Hash -ne $hash
        if ($case -eq 'f') { $bytes[$bytes.Length - 1] = $bytes[$bytes.Length - 1] -bxor 1 }
        [IO.File]::WriteAllBytes($v, $bytes)
        [IO.File]::SetLastWriteTimeUtc($v, $(if ($case -eq 'h') { $time.AddHours(1) } else { $time }))
        $same = (Get-Item $v).Length -eq $bytes.Length -and ([IO.File]::GetLastWriteTimeUtc($v) -eq $time) -eq ($case -ne 'h') -and ((Get-FileHash $v).Hash -eq $hash) -eq ($case -ne 'f')
        Check ($replaced -and $same) "17$case (the file had been replaced and is now as this case needs it)"
        $h = [IO.File]::Open($v, 'Open', 'Read', $(if ($case -eq 'g') { 'None' } else { 'Read' }))
        $t = Close-Failed ''; $h.Dispose()
        $said = (Get-ItemProperty $reg).UpdateResult
        $started = Test-SavStarts
        if ($case -eq 'h') {
            Check ($t -like '*is back in place*' -and $said -eq 'restored') "17h the same content counts as put back, whatever its date (""$said"")"
            Check $started '17h everything is back, so SAV is started again'
        }
        else {
            $what = $(if ($case -eq 'f') { 'other content with the same size and date' } else { 'content that cannot be read' })
            Check ($t -like '*1 item(s)*could not be put back*' -and $said -eq 'restore-failed') "17$case $($what): one item is reported as not put back (""$said"")"
            Check ($t -like "*so it was not started*To repair it*$new*" -and -not $started) "17$case the message says how to repair it, and SAV is not started"
            Check (Test-Repaired) "17$case running the setup again repairs it"
        }
    }

    # i. all copies of 1.0.3 are gone (a clean-up of the temporary folder, say)
    # j. one copy is gone, of a file that had been replaced
    # A file that was there before must not be deleted then, nor called put back.
    foreach ($case in 'i', 'j') {
        Install-Old; $oldNames = @(Get-ChildItem -LiteralPath $inst -Recurse -File -Force | ForEach-Object FullName)
        $core103 = (Get-FileHash "$inst\SAV.Core.dll").Hash
        Stop-InTheMiddle '/UPDATE'
        $kept = @(Get-ChildItem -LiteralPath $env:TEMP -Directory -Filter 'ns*.tmp' | ForEach-Object { "$($_.FullName)\rollback" } | Where-Object { Test-Path -LiteralPath $_ })
        $there = @($oldNames | Where-Object { Test-Path -LiteralPath $_ })
        $copies = $(if ($kept.Count -eq 1) { @(Get-ChildItem -LiteralPath $kept[0] -Recurse -File -Force).Count } else { 0 })
        if ($case -eq 'i') { cmd /c rd /s /q $kept[0] } else { Remove-Item -LiteralPath "$($kept[0])\cs\$culture" -Force }
        $gone = -not (Test-Path -LiteralPath $(if ($case -eq 'i') { $kept[0] } else { "$($kept[0])\cs\$culture" }))
        Check ($kept.Count -eq 1 -and $copies -eq $oldNames.Count -and $gone) "17$case (there were $copies copies for $($oldNames.Count) files, and now $(if ($case -eq 'i') { 'there is none' } else { 'one is missing' }))"
        $t = Close-Failed ''
        $said = (Get-ItemProperty $reg).UpdateResult
        $started = Test-SavStarts
        $lost = @($there | Where-Object { -not (Test-Path -LiteralPath $_) }).Count
        Check ($lost -eq 0) "17$case no file that was there before is deleted ($lost deleted)"
        $n = $(if ($case -eq 'i') { $oldNames.Count } else { 1 })
        Check ($t -like "*not upgraded, and $n item(s)*could not be put back*" -and $said -eq 'restore-failed') "17$case $n item(s) reported as not put back (""$said"")"
        Check ($t -like "*so it was not started*To repair it*$new*" -and -not $started) "17$case the message says how to repair it, and SAV is not started"
        if ($case -eq 'j') { Check ((Get-FileHash "$inst\SAV.Core.dll").Hash -eq $core103) '17j the other files are put back' }
        Check (Test-Repaired) "17$case running the setup again repairs it"
    }

    # k. a silent update, as SAV runs it, from the folder SAV downloads to; no link.
    # A file is held once it has been replaced, so the old one cannot be put back.
    Install-Old; $staged = "$data\updates\SAV_v1.0.4_Setup.exe"
    New-Item -ItemType Directory -Force (Split-Path $staged) | Out-Null; Copy-Item -LiteralPath $new $staged
    $h2 = $null; $h = [IO.File]::Open("$inst\zh-Hant\WindowsBase.resources.dll", 'Open', 'Read', 'Read')
    $p = Start-Process -FilePath $staged -ArgumentList '/S', '/UPDATE' -PassThru; [void]$p.Handle
    while (-not $p.HasExited -and -not $h2) {
        try { $x = [IO.File]::Open("$inst\SAV.Core.dll", 'Open', 'Read', 'Read'); if ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($x)).Replace('-', '') -eq $script:newCore) { $h2 = $x } else { $x.Dispose() } } catch { }
        Start-Sleep -Milliseconds 5
    }
    $t = ''; try { [void](Wait-Control 'OK' 'Button' 30); Save-Screen 'silent-update-needs-repair'; $t = Push-BoxButton 'OK' 30 } catch { Write-Log '      no message' }
    [void]$p.WaitForExit(60000); if ($h2) { $h2.Dispose() }; $h.Dispose(); $started = Test-SavStarts
    $said = (Get-ItemProperty $reg).UpdateResult
    Check ($null -ne $h2 -and $p.ExitCode -eq 5 -and $said -eq 'restore-failed') "17k silent update, a replaced file held open: exit $($p.ExitCode), recorded as $said"
    Check ($t -like "*1 item(s)*could not be put back*so it was not started*To repair it*$staged*") '17k the silent update says so, and names the setup file'
    Check (-not $started) '17k SAV is not started'
    if (Test-Path -LiteralPath $staged) { $code = Invoke-Setup $staged @('/S') } else { $code = 'gone' }
    Check ($code -eq 0 -and (Get-FileHash "$inst\SAV.Core.dll").Hash -eq $script:newCore -and (Get-ItemProperty $un).DisplayVersion -eq '1.0.4') "17k that file repairs it (exit $code)"
    Start-Process -FilePath $exe; Check ($null -ne (Wait-Sav)) '17k and SAV starts'; Stop-Sav
    Uninstall-Silently; Remove-AllData

    Check ((Get-SteamState) -eq $steamBefore) '12 the decoy Steam folder and Steam settings are unchanged'
}
catch { $script:failed++; Write-Log "ABORTED  $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"; Save-Screen 'aborted' }
finally {
    Write-Log "$($script:passed) passed, $($script:failed) failed"
    [IO.File]::WriteAllText('C:\out\done.txt', $(if ($script:failed) { 'FAILED' } elseif ($part) { 'THIS PART PASSES, NOT A FULL RUN' } else { 'ALL PASS' }))
    Start-Sleep -Seconds 2
    shutdown.exe /s /t 0
}
