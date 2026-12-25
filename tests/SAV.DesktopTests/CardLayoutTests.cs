using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using SAV.Core;
using SAV.Desktop.ViewModels;
using SAV.Desktop.Views;
using SAV.Localization;
using SAV.Steam;
using Xunit;

namespace SAV.DesktopTests;

/// <summary>
/// Lays out the REAL account cards and measures them. A card with a long group
/// name lost the lower edge of its button in every release up to 1.0.3, and no
/// test could see it because none ever arranged a card.
/// </summary>
[Collection("alone")]
public class CardLayoutTests
{
    private static readonly string LongGroup = "A group name that is much longer than one line " + new string('g', 50);

    [Theory]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Arabic)]
    public void Nothing_on_a_card_is_cut_off_whatever_the_names_are(AppLanguage language) => OnCards(language, cards =>
    {
        Assert.Equal(8, cards.Count);
        Assert.Equal(2, cards.Count(c => ((AccountItemViewModel)c.DataContext).IsLocked));   // three badges in the row
        foreach (var card in cards)
        {
            var item = (AccountItemViewModel)card.DataContext;
            var buttons = Under<ButtonBase>(card).Where(b => b.IsVisibleIn(card)).ToList();
            Assert.True(buttons.Count >= 3, $"{item.DisplayName}: only {buttons.Count} buttons");

            foreach (var b in buttons)
            {
                Assert.True(LayoutInformation.GetLayoutClip(b) is null, $"{item.DisplayName}: a button is clipped");
                var box = b.BoxIn(card);
                Assert.True(new Rect(0, 0, card.ActualWidth, card.ActualHeight - 16).Contains(box),
                    $"{item.DisplayName}: a button at {box} leaves a card of {card.ActualWidth} x {card.ActualHeight}");
                Assert.True(b.ActualWidth >= b.DesiredSize.Width - b.Margin.Left - b.Margin.Right - 0.5, "a button is squeezed");
            }

            for (var i = 0; i < buttons.Count; i++)
                for (var j = i + 1; j < buttons.Count; j++)
                {
                    var shared = Rect.Intersect(buttons[i].BoxIn(card), buttons[j].BoxIn(card));
                    Assert.True(shared.IsEmpty || shared.Width < 0.5 || shared.Height < 0.5, $"{item.DisplayName}: two buttons overlap");
                }

            // The group chip keeps its text on the card and its full name in the tooltip.
            if (item.Group is null) continue;
            var group = Under<TextBlock>(card).Single(t => t.IsVisibleIn(card) && t.Text == item.Group && t.FontSize == 11);
            Assert.True(new Rect(0, 0, card.ActualWidth, card.ActualHeight).Contains(group.BoxIn(card)), "the group leaves the card");
            Assert.True(group.ActualHeight > 10, "the group is squeezed to a bar");
            Assert.Equal(item.Group, group.ToolTip);

            // An English group in the Arabic interface is trimmed at its own end.
            Assert.Equal(item.Group[0] < 0x590 ? FlowDirection.LeftToRight : FlowDirection.RightToLeft, group.FlowDirection);
        }
    });

    [Theory]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Arabic)]
    public void An_ordinary_card_keeps_its_size(AppLanguage language) => OnCards(language, cards =>
    {
        Assert.Equal(5, cards.Count);
        Assert.All(cards, c => Assert.Equal(172, c.ActualHeight));
    }, ordinary: true);

    private static void OnCards(AppLanguage language, Action<List<Border>> check, bool ordinary = false)
    {
        ShellHarness.Run(
            (steam, _) =>
            {
                for (uint n = 1; n <= (ordinary ? 3 : 4); n++) steam.AddAccount(MockSteamAdapter.Account(1000 + n, "acct-" + n));
            },
            seedUnder: store =>
            {
                if (ordinary)
                {
                    store.Save(ShellHarness.Record(1001, "acct-1", "Plain", "Main"));
                    store.Save(ShellHarness.Record(1002, "acct-2", "Second", "Primary"));
                    store.Save(ShellHarness.Record(1005, "acct-5", "Forgotten", "Primary"));
                    store.Save(ShellHarness.Record(0, null!, "Unlinked", "Legacy"));
                    return;
                }
                const string two = "A long account name that needs both of its two lines";
                store.Save(ShellHarness.Record(1001, "acct-1", "Plain", "Main"));
                store.Save(ShellHarness.Record(1002, "acct-2", "Long group", LongGroup));
                store.Save(ShellHarness.Record(1003, "acct-3", two, LongGroup[..60]));
                store.Save(ShellHarness.Record(1004, "acct-4", "No group"));
                store.Save(ShellHarness.Record(1005, "acct-5", "Forgotten", "Seventeen letters"));   // the reported case
                store.Save(ShellHarness.Record(1006, "acct-6", two + " again", LongGroup));
                store.Save(ShellHarness.Record(0, null!, "Unlinked", LongGroup[..70]));
                store.Save(ShellHarness.Record(0, null!, two + " x",
                    "\u062D\u0633\u0627\u0628\u0627\u062A \u0627\u0644\u0639\u0627\u0626\u0644\u0629 \u0627\u0644\u0645\u0634\u062A\u0631\u0643\u0629 \u0627\u0644\u0642\u062F\u064A\u0645\u0629"));
            },
            body: c =>
            {
                var was = Strings.Current;
                Alone.SetLanguageQuietly(language);
                try
                {
                    // The views find their styles through the application object.
                    // It is never run, so no start-up code executes.
                    if (Application.Current is null) new Desktop.App().InitializeComponent();
                    c.Shell.ViewMode = 0;
                    var view = new AllAccountsView
                    {
                        DataContext = c.Shell,
                        FlowDirection = language == AppLanguage.Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    };
                    view.Measure(new Size(1180, 2400));
                    view.Arrange(new Rect(0, 0, 1180, 2400));
                    view.UpdateLayout();
                    check([.. Under<Border>(view).Where(b => b.Name == "card")]);
                }
                finally { Alone.SetLanguageQuietly(was); }
            },
            // Notes that will not decrypt give a card its Locked badge while
            // the group beside it stays readable.
            tamperWith: path =>
            {
                if (ordinary) return;
                using var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = "UPDATE accounts SET notes = 'dpapi1:AAAA' WHERE account_name IN ('acct-2', 'acct-6')";
                Assert.Equal(2, cmd.ExecuteNonQuery());
            });
    }

    private static IEnumerable<T> Under<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var deeper in Under<T>(child)) yield return deeper;
        }
    }
}

/// <summary>Tests that change the process-wide language run after all others, one at a time.</summary>
[CollectionDefinition("alone", DisableParallelization = true)]
public class Alone
{
    /// <summary>
    /// Without the event: view models left over from other tests still listen
    /// to it, on threads that have ended.
    /// </summary>
    internal static void SetLanguageQuietly(AppLanguage language) =>
        typeof(Strings).GetProperty(nameof(Strings.Current))!.SetValue(null, language);
}

internal static class LayoutHelp
{
    /// <summary>IsVisible needs a window; this asks the same of the elements between.</summary>
    public static bool IsVisibleIn(this FrameworkElement e, Visual root)
    {
        for (DependencyObject? d = e; d is not null && !ReferenceEquals(d, root); d = VisualTreeHelper.GetParent(d))
            if (d is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    public static Rect BoxIn(this FrameworkElement e, Visual root) =>
        e.TransformToAncestor(root).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
}
