using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SAV.Desktop.ViewModels;
using SAV.Localization;

namespace SAV.Desktop.Services;

/// <summary>
/// System tray icon and menu, built on <c>Shell_NotifyIcon</c> directly so the
/// app takes no WinForms dependency.
///
/// <para>The menu is the one in the brief: current account, favourites, recent
/// accounts, quick switch, add account, open, lock and exit. Switching from the
/// tray goes through exactly the same coordinator as the main window, so it is
/// verified the same way and can refuse for the same reasons.</para>
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_TRAYCALLBACK = 0x8000 + 96;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;

    private readonly Window _window;
    private readonly ShellViewModel _shell;
    private readonly HwndSource _source;
    private readonly uint _taskbarCreated;
    private readonly uint _activateMessage;
    private NotifyIconData _data;
    private bool _registered;
    private bool _disposed;

    public TrayIcon(Window window, ShellViewModel shell)
    {
        _window = window;
        _shell = shell;

        var handle = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(handle)!;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        _activateMessage = RegisterWindowMessage(SAV.Diagnostics.AppIdentity.ActivateMessage);

        _data = new NotifyIconData
        {
            Size = Marshal.SizeOf<NotifyIconData>(),
            Window = handle,
            Id = 1,
            Flags = 0x1 | 0x2 | 0x4,      // MESSAGE | ICON | TIP
            Callback = WM_TRAYCALLBACK,
            Icon = LoadAppIcon(),
            Tip = Strings.Get("App.Name"),
            Info = string.Empty,
            Title = string.Empty,
        };

        _registered = Shell_NotifyIcon(0, ref _data);   // NIM_ADD
        _source.AddHook(OnMessage);
        window.Closing += OnWindowClosing;
        Strings.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>Closing the window hides to tray instead of exiting, as a tray app should.</summary>
    public bool HideToTrayOnClose { get; set; } = true;

    private static IntPtr LoadAppIcon()
    {
        // Load the embedded multi-resolution icon at the size the tray wants.
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/sav.ico", UriKind.Absolute);
            var info = Application.GetResourceStream(uri);
            if (info is not null)
            {
                using var stream = info.Stream;
                using var icon = new System.Drawing.Icon(stream,
                    GetSystemMetrics(49) /* SM_CXSMICON */, GetSystemMetrics(50));
                return icon.Handle == IntPtr.Zero ? FallbackIcon() : CopyIcon(icon.Handle);
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            // fall through to the stock icon
        }
        return FallbackIcon();
    }

    private static IntPtr FallbackIcon() => LoadIcon(IntPtr.Zero, (IntPtr)32512 /* IDI_APPLICATION */);

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Explorer restarts drop the icon; re-add it when it tells us so.
        if (_taskbarCreated != 0 && (uint)message == _taskbarCreated)
        {
            _registered = Shell_NotifyIcon(0, ref _data);
            return IntPtr.Zero;
        }

        // A second launch broadcasts this instead of starting a rival copy.
        if (_activateMessage != 0 && (uint)message == _activateMessage)
        {
            ShowWindow();
            return IntPtr.Zero;
        }

        if (message != WM_TRAYCALLBACK || wParam.ToInt64() != _data.Id) return IntPtr.Zero;

        switch (unchecked((int)lParam.ToInt64()) & 0xFFFF)
        {
            case WM_LBUTTONDBLCLK:
            case WM_LBUTTONUP:
                ShowWindow();
                handled = true;
                break;
            case WM_RBUTTONUP:
            case WM_CONTEXTMENU:
                ShowMenu();
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    public void ShowWindow()
    {
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void ShowMenu()
    {
        _shell.Refresh();

        var menu = new ContextMenu
        {
            FlowDirection = Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            Style = Application.Current.TryFindResource("TrayMenu") as Style,
        };

        // Header: which account is active right now.
        var active = _shell.ActiveAccount;
        menu.Items.Add(new MenuItem
        {
            Header = active is null
                ? Strings.Get("Status.Unknown")
                : $"{Strings.Get("Tray.ActivePrefix")} {active.DisplayName}",
            IsEnabled = false,
            FontWeight = FontWeights.SemiBold,
        });
        menu.Items.Add(new Separator());

        // Quick switch: favourites first, then the most recent accounts.
        var switchItem = new MenuItem { Header = Strings.Get("Tray.SwitchAccount") };
        foreach (var account in QuickSwitchCandidates())
        {
            var item = new MenuItem
            {
                Header = account.DisplayName,
                IsEnabled = account.CanSwitch && !_shell.Switching.IsRunning,
                Icon = Swatch(account.AvatarColor),
            };
            var target = account;
            item.Click += (_, _) =>
            {
                ShowWindow();
                if (_shell.SwitchToCommand.CanExecute(target)) _shell.SwitchToCommand.Execute(target);
            };
            switchItem.Items.Add(item);
        }
        if (switchItem.Items.Count == 0)
            switchItem.Items.Add(new MenuItem { Header = Strings.Get("Accounts.None"), IsEnabled = false });
        menu.Items.Add(switchItem);

        var favorites = _shell.Accounts.Where(a => a.IsFavorite).ToList();
        if (favorites.Count > 0)
        {
            var favItem = new MenuItem { Header = Strings.Get("Tray.Favorites") };
            foreach (var account in favorites)
            {
                var item = new MenuItem
                {
                    Header = account.DisplayName,
                    IsEnabled = account.CanSwitch && !_shell.Switching.IsRunning,
                    Icon = Swatch(account.AvatarColor),
                };
                var target = account;
                item.Click += (_, _) =>
                {
                    ShowWindow();
                    if (_shell.SwitchToCommand.CanExecute(target)) _shell.SwitchToCommand.Execute(target);
                };
                favItem.Items.Add(item);
            }
            menu.Items.Add(favItem);
        }

        Add(menu, Strings.Get("Tray.AddAccount"), () => { ShowWindow(); _shell.AddAccountCommand.Execute(null); });
        menu.Items.Add(new Separator());
        Add(menu, Strings.Get("Tray.Open"), ShowWindow);
        Add(menu, Strings.Get("Accounts.OpenSteam"), () => _shell.OpenSteamCommand.Execute(null));
        Add(menu, Strings.Get("Nav.Settings"), () => { ShowWindow(); _shell.NavigateCommand.Execute("Settings"); });
        Add(menu, Strings.Get("Lock.Lock"), () => { ShowWindow(); _shell.LockCommand.Execute(null); });
        menu.Items.Add(new Separator());
        Add(menu, Strings.Get("Tray.Exit"), () =>
        {
            HideToTrayOnClose = false;
            Application.Current.Shutdown();
        });

        // A context menu needs its owner foreground or it will not dismiss.
        SetForegroundWindow(_data.Window);
        menu.IsOpen = true;
    }

    /// <summary>Active account first, then favourites, then most recently seen.</summary>
    private IEnumerable<AccountItemViewModel> QuickSwitchCandidates() =>
        _shell.Accounts
            .OrderByDescending(a => a.IsFavorite)
            .ThenByDescending(a => a.LastSeen ?? DateTimeOffset.MinValue)
            .Take(8);

    private static System.Windows.Shapes.Ellipse Swatch(string hex)
    {
        var brush = Brushes.Gray as Brush;
        try { brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!); }
        catch (FormatException) { /* keep grey */ }
        return new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = brush };
    }

    private static void Add(ContextMenu menu, string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!HideToTrayOnClose || !_registered) return;
        e.Cancel = true;
        _window.Hide();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _data.Tip = Strings.Get("App.Name");
        if (_registered) Shell_NotifyIcon(1, ref _data);   // NIM_MODIFY
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Strings.LanguageChanged -= OnLanguageChanged;
        _window.Closing -= OnWindowClosing;
        if (_registered) Shell_NotifyIcon(2, ref _data);   // NIM_DELETE
        _source.RemoveHook(OnMessage);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Window;
        public uint Id, Flags, Callback;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
        public Guid Item;
        public IntPtr BalloonIcon;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint command, ref NotifyIconData data);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    private static extern IntPtr CopyIcon(IntPtr handle);
}
