using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using SAV.Desktop.ViewModels;
using SAV.Localization;

namespace SAV.Desktop.Views;

/// <summary>
/// Editing an account's own details: the name the user calls it, which group
/// it belongs to, its colour, and their notes.
///
/// <para>None of this is Steam's data and none of it leaves the machine. The
/// dialog has no credential field, exactly like the add-account flow: SAV
/// never asks for a Steam password, and a notes box is not an exception to
/// that, which is why the hint under it says so.</para>
/// </summary>
public partial class EditAccountWindow : Window
{
    private readonly ShellViewModel _shell;
    private readonly AccountItemViewModel _account;
    private readonly ObservableCollection<Swatch> _swatches = [];

    // What each box held when the dialog opened. Saving compares against
    // these and sends back only the fields the user actually changed.
    //
    // Sending back everything on display looks harmless and is not: for a row
    // with no stored record the alias box starts out holding Steam's PERSONA
    // name, which is not unique, so a user who changed only the group had
    // their save refused as a duplicate name they never typed -- and the
    // account was left with no record and no group at all.
    private readonly string _openedWithAlias;
    private readonly string _openedWithNotes;
    private string _openedWithGroup = "";

    public EditAccountWindow(ShellViewModel shell, AccountItemViewModel account)
    {
        InitializeComponent();
        _shell = shell;
        _account = account;
        DataContext = shell;

        SubjectLine.Text = account.AccountName.Length > 0
            ? account.AccountName
            : account.DisplayName;

        _openedWithAlias = account.DisplayName;
        _openedWithNotes = account.Record?.Notes ?? "";

        AliasBox.Text = _openedWithAlias;
        NotesBox.Text = _openedWithNotes;

        // Every group that exists, so the user picks rather than retypes --
        // a typo here would silently create a second group that looks the
        // same. Still editable, because naming a new group has to be possible
        // from the same box.
        foreach (var g in shell.Groups.Skip(1)) GroupBox.Items.Add(g);

        BuildSwatches(account.Record?.Color);

        ArchiveButton.Content = Strings.Get(
            account.IsArchived ? "Edit.Unarchive" : "Edit.Archive");

        Loaded += (_, _) =>
        {
            // Assigned here rather than in the constructor. An editable
            // ComboBox keeps its Text in a part of its template, which does
            // not exist until the control is loaded, so an earlier assignment
            // is silently discarded -- the box came up empty for an account
            // that already had a group, and saving then cleared it.
            _openedWithGroup = account.Group ?? "";
            GroupBox.Text = _openedWithGroup;

            AliasBox.Focus();
            AliasBox.SelectAll();
        };
    }

    private void BuildSwatches(string? current)
    {
        string[] palette =
        [
            "", "#2F8FF0", "#7C5CFF", "#18A999", "#35C759",
            "#D8A23C", "#E0724A", "#C44D9B", "#61779B",
        ];

        foreach (var hex in palette)
        {
            _swatches.Add(new Swatch
            {
                Hex = hex,
                Name = hex.Length == 0 ? Strings.Get("Edit.ColorDefault") : hex,
                Brush = hex.Length == 0
                    ? new SolidColorBrush(Color.FromArgb(0x55, 0x8F, 0xA6, 0xC6))
                    : new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                Chosen = string.Equals(hex, current ?? "", StringComparison.OrdinalIgnoreCase),
            });
        }

        // A stored colour the palette cannot show gets its own swatch at the
        // end, so it round-trips. It used to fall back to selecting "Default",
        // which meant opening the dialog to add a note and pressing Save
        // CLEARED a colour the user had set and the dialog had never offered
        // to change.
        if (!_swatches.Any(s => s.Chosen) && current is { Length: > 0 })
        {
            _swatches.Add(new Swatch
            {
                Hex = current,
                Name = current,
                Brush = ParseBrush(current) ?? new SolidColorBrush(Color.FromArgb(0x55, 0x8F, 0xA6, 0xC6)),
                Chosen = true,
            });
        }

        if (!_swatches.Any(s => s.Chosen)) _swatches[0].Chosen = true;

        Swatches.ItemsSource = _swatches;
    }

    private static SolidColorBrush? ParseBrush(string hex)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch (FormatException) { return null; }
    }

    private void OnSave(object sender, RoutedEventArgs e) => Apply(archived: null);

    /// <summary>
    /// Archives or unarchives, and saves the rest of the dialog with it.
    ///
    /// <para>One save, not two. The button used to fire the archive command
    /// and then close claiming success whatever happened -- the command
    /// reports a storage failure by setting a property, this dialog never read
    /// it, and closing also threw away anything else the user had typed. So a
    /// full disk or a locked database looked exactly like a completed
    /// archive.</para>
    /// </summary>
    private void OnArchive(object sender, RoutedEventArgs e) => Apply(archived: !_account.IsArchived);

    private void Apply(bool? archived)
    {
        var chosen = _swatches.FirstOrDefault(s => s.Chosen)?.Hex ?? "";

        var ok = _shell.EditAccount(
            _account,
            alias: Same(AliasBox.Text, _openedWithAlias),
            group: Same(GroupBox.Text, _openedWithGroup),
            notes: Same(NotesBox.Text, _openedWithNotes),
            color: chosen,
            archived: archived);

        if (ok)
        {
            DialogResult = true;
            Close();
            return;
        }

        // The save failed, so the dialog stays open with the user's text still
        // in it. Closing here would throw away what they typed and leave them
        // looking at the old values with no idea the change had not landed.
        ErrorLine.Text = _shell.StorageMessage ?? Strings.Get("Edit.SaveFailed");
        ErrorLine.Visibility = Visibility.Visible;
    }

    /// <summary>Null when the box still holds what it opened with, which the
    /// view model reads as "the user did not touch this field".</summary>
    private static string? Same(string now, string opened) =>
        string.Equals(now, opened, StringComparison.Ordinal) ? null : now;

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private sealed class Swatch : INotifyPropertyChanged
    {
        private bool _chosen;

        public required string Hex { get; init; }
        public required string Name { get; init; }
        public required Brush Brush { get; init; }

        public bool Chosen
        {
            get => _chosen;
            set
            {
                if (_chosen == value) return;
                _chosen = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Chosen)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
