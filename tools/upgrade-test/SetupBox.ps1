# Reads and closes the message box of ONE process, a setup this test started.
# Dot-sourced by Run.ps1 and ..\E2E-Update.ps1. No other window is touched.
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class SetupBox {
    delegate bool Each(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(Each f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, Each f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    public static IntPtr Find(int pid) {
        IntPtr r = IntPtr.Zero;
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); var c = new StringBuilder(64); GetClassName(h, c, 64);
            if (p == pid && c.ToString() == "#32770" && IsWindowVisible(h)) { r = h; return false; } return true; }, IntPtr.Zero);
        return r;
    }
    public static string Text(IntPtr box) {
        var t = new List<string>();
        EnumChildWindows(box, (h, l) => { var s = new StringBuilder(4096); GetWindowText(h, s, 4096); if (s.Length > 0) t.Add(s.ToString()); return true; }, IntPtr.Zero);
        return string.Join(" ", t.ToArray());
    }
    public static void Close(IntPtr box) { PostMessage(box, 0x10, IntPtr.Zero, IntPtr.Zero); }
}
'@
# Waits for the box, closes it (it has only "OK") and returns its text; '' if none came.
function Close-SetupBox([Diagnostics.Process]$process, [int]$seconds = 60) {
    $until = (Get-Date).AddSeconds($seconds); $text = ''
    while ((Get-Date) -lt $until -and -not $process.HasExited) {
        $box = [SetupBox]::Find($process.Id)
        if ($box -ne [IntPtr]::Zero) { if (-not $text) { Start-Sleep -Milliseconds 300; $text = [SetupBox]::Text($box) }; [SetupBox]::Close($box) }
        elseif ($text) { break }
        Start-Sleep -Milliseconds 200
    }
    return $text
}
# Holds a program file open as soon as the setup has replaced it, so that the old one
# cannot be put back. The setup lets nobody read a file it is still writing.
function Wait-Replaced([scriptblock]$ended, [string]$file, [string]$oldHash) {
    while (-not (& $ended)) {
        try {
            $s = [IO.File]::Open($file, 'Open', 'Read', 'Read')
            if ($s.Length -gt 0 -and [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($s)).Replace('-', '') -ne $oldHash) { return $s }
            $s.Dispose()
        } catch { }
        Start-Sleep -Milliseconds 5
    }
    return $null
}
