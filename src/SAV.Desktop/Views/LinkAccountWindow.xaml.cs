using System.Windows;
using System.Windows.Controls;
using SAV.Core;
using SAV.Desktop.ViewModels;
using SAV.Localization;

namespace SAV.Desktop.Views;

/// <summary>
/// Links a record that names no Steam account to one, or merges it into the
/// record that account already has (1.0.1).
///
/// <para>Three rules this window keeps, because they are the whole of what
/// the user asked for:</para>
/// <list type="bullet">
/// <item>It opens with <b>nothing selected</b>. Suggestions are labels on
/// rows, ranked first, never a pre-selection a stray Enter could confirm.</item>
/// <item>Every field the two records disagree on is a question with <b>no
/// default answer</b>; the confirm button stays disabled until each one is
/// answered.</item>
/// <item>Nothing is written until the confirm button, and a failed write
/// keeps the dialog open with the reason, the way the edit dialog does.</item>
/// </list>
/// </summary>
public partial class LinkAccountWindow : Window
{
    private readonly ShellViewModel _shell;
    private readonly AccountItemViewModel _unlinked;
    private readonly Dictionary<MergeField, MergeChoice> _choices = [];
    private RecordMergePlan? _plan;

    public LinkAccountWindow(ShellViewModel shell, AccountItemViewModel unlinked)
    {
        InitializeComponent();
        _shell = shell;
        _unlinked = unlinked;
        DataContext = shell;

        SubjectLine.Text = unlinked.DisplayName;

        Targets.ItemsSource = shell.LinkTargetsFor(unlinked)
            .Select(t => new TargetRow(t))
            .ToList();
        Targets.SelectedIndex = -1;
    }

    private TargetRow? Chosen => Targets.SelectedItem as TargetRow;

    private void OnTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        _choices.Clear();
        ConflictPanel.Children.Clear();
        ErrorLine.Visibility = Visibility.Collapsed;
        _plan = null;

        if (Chosen is not { } row)
        {
            OutcomeLine.Visibility = Visibility.Collapsed;
            UpdateConfirm();
            return;
        }

        try
        {
            _plan = _shell.PlanFor(_unlinked, row.Target.Account);
        }
        catch (InvalidOperationException)
        {
            // Build refuses a record whose details will not decrypt here.
            ShowError(Strings.Get("Unlinked.Locked"));
            OutcomeLine.Visibility = Visibility.Collapsed;
            ConfirmButton.IsEnabled = false;
            return;
        }

        OutcomeLine.Visibility = Visibility.Visible;
        if (_plan is null)
        {
            OutcomeLine.Text = Strings.Get("Link.WillLink");
            ConfirmButton.Content = Strings.Get("Link.Confirm");
        }
        else
        {
            OutcomeLine.Text = Strings.Get("Link.WillMerge") + " " + Strings.Get(
                _plan.Conflicts.Count == 0 ? "Link.NoConflicts" : "Link.Conflicts");
            ConfirmButton.Content = Strings.Get("Link.ConfirmMerge");
            foreach (var field in _plan.Conflicts) ConflictPanel.Children.Add(BuildQuestion(field, _plan));
        }

        UpdateConfirm();
    }

    /// <summary>One conflicting field: its name and a radio button per value, none checked.</summary>
    private UIElement BuildQuestion(MergeField field, RecordMergePlan plan)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(new TextBlock
        {
            Text = Strings.Get("Merge.Field." + field),
            FontWeight = FontWeights.SemiBold,
            Style = (Style)FindResource("Body"),
        });

        var group = "merge-" + field;
        void Option(MergeChoice choice, string label, string value)
        {
            var radio = new RadioButton
            {
                GroupName = group,
                Margin = new Thickness(0, 4, 0, 0),
                Content = new TextBlock
                {
                    Text = $"{label}: {value}",
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)FindResource("Body"),
                },
            };
            radio.Checked += (_, _) =>
            {
                _choices[field] = choice;
                UpdateConfirm();
            };
            panel.Children.Add(radio);
        }

        Option(MergeChoice.Linked, Strings.Get("Link.KeepAccount"), Show(field, plan.Linked));
        Option(MergeChoice.Unlinked, Strings.Get("Link.KeepThis"), Show(field, plan.Unlinked));
        if (field == MergeField.Notes) Option(MergeChoice.Both, Strings.Get("Link.KeepBoth"), "");

        return panel;
    }

    private static string Show(MergeField field, AccountRecord r)
    {
        string Text(string? v)
        {
            if (string.IsNullOrWhiteSpace(v)) return Strings.Get("Link.Empty");
            var flat = v.ReplaceLineEndings(" ").Trim();
            return flat.Length > 80 ? flat[..80] + "…" : flat;
        }

        return field switch
        {
            MergeField.Alias => Text(r.Alias),
            MergeField.Group => Text(r.Group),
            MergeField.Notes => Text(r.Notes),
            MergeField.Color => Text(r.Color),
            MergeField.Favorite => Strings.Get(r.Favorite ? "Common.Yes" : "Common.No"),
            MergeField.Archived => Strings.Get(r.Archived ? "Common.Yes" : "Common.No"),
            _ => "",
        };
    }

    private void UpdateConfirm()
    {
        ConfirmButton.IsEnabled = Chosen is not null
            && (_plan is null || _plan.Conflicts.All(_choices.ContainsKey));
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (Chosen is not { } row) return;

        if (_shell.LinkOrMerge(_unlinked, row.Target.Account, _choices))
        {
            DialogResult = true;
            Close();
            return;
        }

        ShowError(_shell.StorageMessage ?? Strings.Get("Edit.SaveFailed"));
    }

    private void ShowError(string text)
    {
        ErrorLine.Text = text;
        ErrorLine.Visibility = Visibility.Visible;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    /// <summary>What one row of the target list shows.</summary>
    private sealed class TargetRow(ShellViewModel.LinkTarget target)
    {
        public ShellViewModel.LinkTarget Target { get; } = target;

        public string Title => Target.Account.DisplayName;

        public string Detail => Target.Account.AccountName + "  ·  " + Target.Account.HandleDisplay;

        public bool HasSuggestion => Target.Suggested is not null;

        public string SuggestionText => Target.Suggested is { } why
            ? Strings.Get("Link.Suggested") + " — " + Strings.Get("Link.Reason." + why)
            : "";
    }
}
