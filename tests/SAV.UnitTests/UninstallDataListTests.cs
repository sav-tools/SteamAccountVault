using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using SavSecurityTest;
using Xunit;

namespace SAV.UnitTests;

/// <summary>
/// "Delete my SAV data" must delete every file SAV makes, and nothing else. The
/// uninstaller works from a list of names, and an outside review found two real
/// ones missing: the hand-written list in the installer test had the same gap,
/// so that test could not see it. Here the names come from the code that makes
/// the files.
/// </summary>
public sealed class UninstallDataListTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sav-uninstall-list-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    private static string Installer(string file, [CallerFilePath] string here = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "installer", file));

    /// <summary>The names the uninstaller deletes, as SAV_Setup.nsi puts them together.</summary>
    private static List<Regex> Listed()
    {
        var list = Installer("data-files.nsh");
        var script = Installer("SAV_Setup.nsi");
        var names = Exact(script).Append("^accounts\\.db$").ToList();
        foreach (Match include in Regex.Matches(script, @"!define BASE (\w+)\r?\n\s*!include ""data-files\.nsh"""))
            names.AddRange(Exact(list.Replace("${BASE}", include.Groups[1].Value, StringComparison.Ordinal)));
        Assert.True(names.Count > 80, "the list was not read");
        return [.. names.Select(n => new Regex(n, RegexOptions.IgnoreCase))];
    }

    private static IEnumerable<string> Exact(string text)
    {
        // Only the packages in updates\ have a wildcard, where SAV itself
        // removes the same names at every start.
        foreach (Match m in Regex.Matches(text, @"^\s*!insertmacro DeleteOwned ""([^""]+)""", RegexOptions.Multiline))
        {
            var name = m.Groups[1].Value;
            Assert.DoesNotContain("?", name, StringComparison.Ordinal);
            Assert.True(!name.Contains('*') || name.StartsWith("updates\\SAV_v*_", StringComparison.Ordinal), "a wildcard: " + name);
            yield return "^" + Regex.Escape(name).Replace(@"\*", ".*") + "$";
        }
        // What un.DeleteDated does, whose own test is in Windows Sandbox.
        foreach (Match m in Regex.Matches(text, @"^\s*!insertmacro DeleteDated ""([^""]+)"" ""([^""]*)""", RegexOptions.Multiline))
            yield return "^" + Regex.Escape(m.Groups[1].Value) + @"\d{8}-\d{6}" + Regex.Escape(m.Groups[2].Value) + "(-[0-9a-f]+)?(-(wal|shm|journal))?$";
    }

    [Theory]
    [InlineData("accounts")]
    [InlineData("demo")]
    public void Every_file_the_store_and_the_recovery_code_leave_is_on_the_list(string name)
    {
        RecoveryArtifacts.Make(_dir, name, 4001);
        var made = Directory.GetFiles(_dir).Select(p => Path.GetFileName(p)!).ToList();

        // The control: the scenario did reach the states it is for.
        foreach (var family in new[]
                 {
                     ".db", ".db.owed", ".db.bak", ".db.bak.1", ".db.bak.new", ".db.bak.tmp", ".settings.json",
                     ".db.damaged-", ".db.bak.kept-", ".db.bak.1.kept-", ".db.bak.new.kept-", ".db.bak.tmp.kept-",
                     ".db.bak.new.tmp.kept-", ".db.bak.1.tmp.kept-",
                 })
            Assert.True(made.Any(m => family.EndsWith('-')
                ? m.StartsWith(name + family, StringComparison.Ordinal)
                : m == name + family), $"the scenario made no {name}{family}");

        // One name for both databases: the shell has always written it so.
        Assert.Contains(made, m => m.StartsWith("accounts.before-rekey-", StringComparison.Ordinal));

        var listed = Listed();
        var missed = made.Where(m => !listed.Any(l => l.IsMatch(m))).ToList();
        Assert.True(missed.Count == 0, "the uninstaller would leave: " + string.Join(", ", missed));
    }

    [Theory]
    [InlineData("accounts.db-wal")]
    [InlineData("accounts.db-journal")]
    [InlineData("accounts.db.bak-wal")]
    [InlineData("accounts.db.bak.new-shm")]
    [InlineData("accounts.db.bak.new.tmp-journal")]
    [InlineData("accounts.db.bak.1-wal")]
    [InlineData("accounts.db.damaged-20260101-000000-2-wal")]
    [InlineData("accounts.db.bak.kept-20260101-000000-0123456789abcdef0123456789abcdef")]
    [InlineData("accounts.db.bak.new.kept-20260101-000000-shm")]
    [InlineData("accounts.before-rekey-20260101-000000.db")]
    [InlineData("accounts.before-rekey-20260101-000000.db.tmp-journal")]
    [InlineData("accounts.db.bak.1.owed")]
    [InlineData("accounts.settings.json.tmp")]
    [InlineData("updates\\update-state.json")]
    public void What_a_killed_process_or_an_older_version_leaves_is_on_the_list(string file) =>
        Assert.Contains(Listed(), l => l.IsMatch(file));

    [Theory]
    [InlineData("accounts.db.my own copy")]
    [InlineData("accounts.db.bak.old")]
    [InlineData("accounts.db.bak2")]
    [InlineData("accounts.db.bak - Copy")]
    [InlineData("accounts.db.kept-safe")]
    [InlineData("accounts.db.bak.kept-by me.txt")]
    [InlineData("accounts.db.damaged-ask Sam")]
    [InlineData("accounts.db.bak.kept-personal-backup.txt")]
    [InlineData("accounts.db.bak.kept-20260101-000000 - Copy")]
    [InlineData("accounts.db.bak.kept-20260101-000000-copy")]
    [InlineData("accounts.db.bak.kept-20260101-000000.txt")]
    [InlineData("accounts.before-rekey-20260101-000000.db.txt")]
    [InlineData("accounts.before-rekey-personal-backup.db")]
    [InlineData("accounts - Copy.db")]
    [InlineData("accounts.xlsx")]
    [InlineData("my accounts.db")]
    [InlineData("notes.txt")]
    [InlineData("updates\\my installer.exe")]
    public void A_file_of_the_users_is_not_on_the_list(string file) =>
        Assert.DoesNotContain(Listed(), l => l.IsMatch(file));
}
