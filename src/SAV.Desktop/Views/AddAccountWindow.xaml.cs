using System.Windows;
using SAV.Desktop.ViewModels;

namespace SAV.Desktop.Views;

/// <summary>
/// The add-account flow. It deliberately has no credential field of any kind:
/// the user signs in through the official Steam client, and SAV then rescans
/// and picks the account up from Steam's own remembered list.
/// </summary>
public partial class AddAccountWindow : Window
{
    public AddAccountWindow(ShellViewModel shell)
    {
        InitializeComponent();
        DataContext = shell;
        UpdateFound(shell);
    }

    private void UpdateFound(ShellViewModel shell)
    {
        var names = shell.SteamAccountNames();
        FoundNames.Text = names.Count == 0
            ? SAV.Localization.Strings.Get("Accounts.None")
            : string.Join("  ·  ", names);
    }

    private void OnRescan(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel shell) return;
        shell.Refresh();
        UpdateFound(shell);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
