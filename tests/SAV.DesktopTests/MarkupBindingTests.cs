using Xunit;
using System.Text.RegularExpressions;

namespace SAV.DesktopTests;

/// <summary>
/// Asserts that properties which carry a FAILURE to the user are actually
/// referenced in the markup.
///
/// <para>This is a weak test on purpose, and it is honest about what it
/// checks: that the XAML mentions the binding, not that the binding
/// resolves or that the control is visible. It exists because the
/// alternative was nothing at all. <c>AccountStore.ProtectionProblem</c> was
/// set by three separate paths and bound in no markup anywhere in the
/// application, for the whole life of the feature -- the one place that said
/// WHICH thing had gone wrong reached nobody. CLAUDE.md's rule for that trap
/// is literally "grep the markup for a property before trusting it as the
/// way a failure reaches the user". This is that grep, run by the suite
/// instead of by a person who remembers to.</para>
///
/// <para>A real rendering test would need the window loaded with its
/// resources and converters, which <c>ShellHarness</c> deliberately does not
/// do. If one is ever added, delete this.</para>
/// </summary>
public sealed class MarkupBindingTests
{
    private static string Markup(string relativePath)
    {
        var dir = AppContext.BaseDirectory;
        for (var i = 0; i < 10 && dir is not null; i++)
        {
            var candidate = Path.Combine(dir, "src", "SAV.Desktop", relativePath);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = Path.GetDirectoryName(dir);
        }

        throw new FileNotFoundException(
            $"Could not find src/SAV.Desktop/{relativePath} above {AppContext.BaseDirectory}");
    }

    [Theory]
    [InlineData(@"Views\ShellWindow.xaml", "ProtectionProblem")]
    [InlineData(@"Views\ShellWindow.xaml", "ProtectionBadge")]
    [InlineData(@"Views\ShellWindow.xaml", "ProtectionDetail")]
    [InlineData(@"Views\ShellWindow.xaml", "AccountListErrorTitle")]
    [InlineData(@"Views\AllAccountsView.xaml", "ActiveAccount.StatusText")]
    [InlineData(@"Views\AllAccountsView.xaml", "ActiveAccount.StatusColor")]
    [InlineData(@"Views\AllAccountsView.xaml", "IsAnyActive")]
    [InlineData(@"Views\AllAccountsView.xaml", "StorageMessage")]
    [InlineData(@"Views\AllAccountsView.xaml", "IsLocked")]

    // The re-key lives on the Settings page and speaks ONLY through
    // StorageMessage: first press "press again to go ahead", second press the
    // result with the backup path, failure the warning. That property was
    // bound in AllAccountsView.xaml and nowhere else, and the command never
    // changes Page -- so on the page with the button, the confirmation, the
    // result and the backup path were all invisible, and a safeguard
    // described as "deliberately two presses" became "double-click and your
    // names, groups and notes are replaced". This theory had the same blind
    // spot: it only ever asked about two of the four view files.
    [InlineData(@"Views\SettingsView.xaml", "StorageMessage")]
    [InlineData(@"Views\SettingsView.xaml", "KeyBelongsToAnotherUser")]
    public void A_property_that_reports_a_failure_is_bound_somewhere(string file, string property)
    {
        var markup = Markup(file);

        Assert.Matches(
            new Regex(@"\{\s*Binding\s+(Path\s*=\s*)?" + Regex.Escape(property) + @"\b"),
            markup);
    }

    /// <summary>
    /// 1.0.1. The counts and actions for records that name no Steam account
    /// must actually be on screen -- a property nothing binds is a feature
    /// nobody can reach -- and the first tile must no longer show every ROW as
    /// if it were an account, which is how nine Steam accounts read as twelve.
    /// </summary>
    [Fact]
    public void The_account_list_binds_the_separate_counts_and_the_unlinked_actions_in_every_view()
    {
        var markup = Markup(@"Views\AllAccountsView.xaml");

        Assert.Contains("{Binding SteamAccountCount}", markup, StringComparison.Ordinal);
        Assert.Contains("{Binding UnlinkedCount}", markup, StringComparison.Ordinal);
        Assert.Contains("{Binding ForgottenCount}", markup, StringComparison.Ordinal);
        Assert.DoesNotContain("{Binding TotalAccounts}", markup, StringComparison.Ordinal);

        // Card, compact row and table row: three templates, each needs both.
        Assert.Equal(3, Count(markup, "LinkUnlinkedCommand"));
        Assert.Equal(3, Count(markup, "DeleteUnlinkedCommand"));
        Assert.Equal(3, Count(markup, "{Binding HasNoSession,"));
    }

    private static int Count(string text, string what)
    {
        var n = 0;
        for (var i = text.IndexOf(what, StringComparison.Ordinal); i >= 0;
             i = text.IndexOf(what, i + what.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    [Fact]
    public void The_locked_badge_is_in_a_grid_cell_not_a_horizontal_stackpanel()
    {
        // Measured, not styled: a StackPanel gives each child its full
        // desired width, so the trimmed account name claimed the whole row
        // and pushed the badge off-screen -- drawn, present in the visual
        // tree, and invisible. All three views now put it in its own Grid
        // column. If a fourth site is added, this count must go up with it.
        var markup = Markup(@"Views\AllAccountsView.xaml");

        // Account.LockedHint does not match this: \b after "Locked" fails
        // between two word characters. So this counts the badge TEXT only.
        var badges = Regex.Matches(markup, @"Account\.Locked\b").Count;
        var hints = Regex.Matches(markup, @"Account\.LockedHint\b").Count;

        Assert.Equal(3, badges);   // card, list and table
        Assert.Equal(3, hints);    // each one has its tooltip

        // Every badge sits in its own Grid column. In a horizontal
        // StackPanel the trimmed account name takes the full width and the
        // badge is pushed off-screen: drawn, present in the visual tree,
        // and invisible. Measured at 221 px against a 148 px column before
        // the third view was converted.
        var inGridColumn = Regex.Matches(
            markup,
            @"<Border[^>]*Grid\.Column=""\d+""[^>]*ToolTip=""\{svc:Loc Account\.LockedHint\}""")
            .Count;

        Assert.Equal(2, inGridColumn);   // list and table

        // Since 1.0.2 the card puts it on the badge row beside the status, a
        // row the name is not on, so the two no longer compete for width.
        Assert.Matches(
            new Regex(@"<WrapPanel Grid\.Row=""1""(?:(?!</WrapPanel>).)*\{Binding StatusText\}(?:(?!</WrapPanel>).)*Account\.LockedHint",
                RegexOptions.Singleline),
            CardTemplate(markup));
    }

    private static string CardTemplate(string markup)
    {
        var start = markup.IndexOf("account cards (view mode 0)", StringComparison.Ordinal);
        var end = markup.IndexOf("</ListBox.ItemTemplate>", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "card template not found");
        return markup[start..end];
    }

    [Fact]
    public void The_card_gives_the_name_two_lines_a_tooltip_and_its_own_direction()
    {
        // 1.0.2: names were 14.5 DIP, cut at one line, and shared their row
        // with the status badge, so "Mount and Blade II: Bannerlord" read
        // "Mount and Bla...". These pin what replaced that.
        var markup = Markup(@"Views\AllAccountsView.xaml");
        var card = CardTemplate(markup);

        // The visible name, not the copy inside the tooltip (which sets no size).
        var name = Regex.Matches(card, @"<TextBlock Text=""\{Binding DisplayName\}""[^>]*/>")
            .Select(m => m.Value).Single(v => v.Contains("FontSize=", StringComparison.Ordinal));
        Assert.Contains(@"FontSize=""17""", name);
        Assert.Contains(@"FontWeight=""SemiBold""", name);
        Assert.Contains(@"TextWrapping=""Wrap""", name);
        Assert.Contains(@"MaxHeight=""46""", name);            // two 23-DIP lines
        Assert.Contains(@"Style=""{StaticResource NameText}""", name);

        var account = Regex.Matches(card, @"<TextBlock Text=""\{Binding AccountName\}""[^>]*/>")
            .Select(m => m.Value).Single(v => v.Contains("FontSize=", StringComparison.Ordinal));
        Assert.Contains(@"FontSize=""12.5""", account);
        Assert.Contains(@"Style=""{StaticResource SubNameText}""", account);

        // The full name and the Steam account name on hover.
        Assert.Matches(new Regex(@"<ToolTip>(?:(?!</ToolTip>).)*\{Binding DisplayName\}(?:(?!</ToolTip>).)*\{Binding AccountName\}",
            RegexOptions.Singleline), card);

        // The status badge lives on row 1, not on the name's row.
        Assert.Matches(new Regex(@"<WrapPanel Grid\.Row=""1""(?:(?!</WrapPanel>).)*\{Binding StatusText\}",
            RegexOptions.Singleline), card);
        Assert.Single(Regex.Matches(card, @"\{Binding StatusText\}"));

        // Room for two-line names and the badge row, and no fixed height that
        // could cut a taller card off; CardLayoutTests measures the result.
        Assert.Contains(@"ItemWidth=""360"" />", markup);
        Assert.DoesNotContain("ItemHeight=", markup);
    }
}
