using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using SAV.Core;
using SAV.Desktop.ViewModels;
using SAV.Localization;

namespace SAV.Desktop.Views;

/// <summary>
/// Renaming and deleting groups across every account that carries one.
///
/// <para>A group in SAV is not a stored object: it exists exactly as long as
/// some account carries its name. So "create a group" means typing a new name
/// on an account, which the edit dialog does, and "delete a group" means
/// clearing that name from every account that has it — the accounts
/// themselves are untouched. Deleting a label must never delete what it
/// labelled, which is why there is no confirmation here beyond the sentence
/// at the top saying so.</para>
/// </summary>
public partial class ManageGroupsWindow : Window
{
    private readonly ShellViewModel _shell;
    private readonly ObservableCollection<GroupRow> _rows = [];

    public ManageGroupsWindow(ShellViewModel shell)
    {
        InitializeComponent();
        _shell = shell;
        DataContext = shell;

        foreach (var name in shell.Groups.Skip(1))
        {
            var count = shell.Accounts.Count(
                a => string.Equals(a.Group, name, StringComparison.OrdinalIgnoreCase));

            _rows.Add(new GroupRow
            {
                Original = name,
                Name = name,
                CountText = Strings.AccountCount(count),
            });
        }

        GroupList.ItemsSource = _rows;
        if (_rows.Count == 0) EmptyLine.Visibility = Visibility.Visible;
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: GroupRow row }) return;

        // Marked rather than applied, so Cancel still means cancel.
        row.Deleted = true;
        _rows.Remove(row);
        _pendingDeletes.Add(row);
        if (_rows.Count == 0) EmptyLine.Visibility = Visibility.Visible;
    }

    private readonly List<GroupRow> _pendingDeletes = [];

    private void OnSave(object sender, RoutedEventArgs e)
    {
        // Collected first and applied as ONE batch, which is the fix for a
        // defect that lost data silently. Applying them one at a time asked
        // the live list who was in each group, so a second rename picked up
        // the accounts the first had just moved: renaming A to B and B to C in
        // one session put every account in C, and swapping two names merged
        // them. Every save returned true, so the dialog closed saying it had
        // worked, and which account had been in which group was gone.
        var renames = new List<GroupRenamePlan.Rename>();

        foreach (var row in _pendingDeletes)
            renames.Add(new GroupRenamePlan.Rename(row.Original, null));

        foreach (var row in _rows)
        {
            var wanted = row.Name.Trim();

            // An emptied box reads as "take this group away", which is the
            // same operation as the delete button.
            if (wanted.Length == 0)
                renames.Add(new GroupRenamePlan.Rename(row.Original, null));
            else if (!string.Equals(wanted, row.Original, StringComparison.Ordinal))
                renames.Add(new GroupRenamePlan.Rename(row.Original, wanted));
        }

        if (renames.Count == 0)
        {
            Close();
            return;
        }

        if (_shell.ApplyGroupChanges(renames) is not null)
        {
            DialogResult = true;
            Close();
            return;
        }

        // Some of it did land. Say so rather than closing on a half-done job
        // and leaving the user to notice later.
        ErrorLine.Text = _shell.StorageMessage ?? Strings.Get("Edit.SaveFailed");
        ErrorLine.Visibility = Visibility.Visible;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private sealed class GroupRow
    {
        public required string Original { get; init; }
        public required string Name { get; set; }
        public required string CountText { get; init; }
        public bool Deleted { get; set; }
    }
}
