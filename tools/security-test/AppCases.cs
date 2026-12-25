using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SAV.Core;
using SAV.Diagnostics;
using SAV.Infrastructure;
using SAV.Steam;

namespace SavSecurityTest;

/// <summary>Files for the real program window, which Test-Security.ps1 starts in the Sandbox.</summary>
internal static class AppCases
{
    private const string C = InputCases.Canary;

    public static void Variants(string dir)
    {
        var good = InputCases.User(InputCases.Sid(1001), C + "one") + InputCases.User(InputCases.Sid(1002), C + "two");
        void Put(string name, string login, string? config = null, Encoding? enc = null)
        {
            var d = Path.Combine(dir, name, "config");
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "loginusers.vdf"), login, enc ?? new UTF8Encoding(false));
            if (config is not null) File.WriteAllText(Path.Combine(d, "config.vdf"), config);
        }
        var nameless = InputCases.Users($"\t\"{InputCases.Sid(1001)}\"\n\t{{\n\t\t\"PersonaName\"\t\t\"p\"\n\t}}\n");
        Put("1-normal", InputCases.Users(good));
        Put("2-malformed", "\"users\"\n{\n" + good + "\t" + C + " not vdf\n}\n");
        Put("3-deep", string.Concat(Enumerable.Repeat("\"a\"\n{\n", 100_000)));
        Put("4-users-is-a-value", "\"users\"\t\t\"x\"\n");
        Put("5-odd-names", InputCases.Users(InputCases.User(InputCases.Sid(1001), new string('n', 5000), "\u202E" + C + "\u2066\u0007"), InputCases.User(InputCases.Sid(1002), C + "\0two", "a\\nb\\tc")));
        Put("6-utf16-no-mark", InputCases.Users(good), enc: new UnicodeEncoding(false, false));
        Put("7-blank-lines", nameless, InputCases.Config(InputCases.Entry(C, InputCases.Sid(1001), beforeBrace: new string('\n', 480_000)).Replace("SteamID", "Other")));
        T.Check("variants written", Directory.GetDirectories(dir).Length == 7);
    }

    /// <summary>SAV's own data with markers in every detail and one damaged row of each kind.</summary>
    public static void Seed(string dir)
    {
        var db = Path.Combine(AppIdentity.DataRoot, "accounts.db");
        using (var s = new AccountStore(db))
        {
            for (var i = 0; i < 4; i++) s.Save(InputCases.Rec($"{C}label{i}", $"{C}group{i}", $"{C}note{i}", (uint)(1001 + i), "acct" + i));
            s.RecordSwitch(null, SwitchOutcome.Completed, true);
        }
        SqliteConnection.ClearAllPools();
        InputCases.Sql(db, "UPDATE accounts SET created='zzz' WHERE rowid=3; UPDATE accounts SET notes=substr(notes,1,60) WHERE rowid=4; UPDATE switch_history SET at='zzz'");
        T.Check("data written", File.Exists(db));
    }

    /// <summary>
    /// A database whose own error text carries a SteamID: SQLite quotes the
    /// broken entry's name. Starting anyway makes SAV write a crash note.
    /// </summary>
    public static void BadSchema(string dir)
    {
        var db = Path.Combine(AppIdentity.DataRoot, "accounts.db");
        using (var s = new AccountStore(db)) s.Save(InputCases.Rec($"{C}label", $"{C}group", $"{C}note", 1001, C + "one"));
        SqliteConnection.ClearAllPools();
        InputCases.Sql(db, $"PRAGMA writable_schema=ON; INSERT INTO sqlite_master VALUES('table','t{InputCases.Sid(1001)}','t{InputCases.Sid(1001)}',0,'CREATE TABLE broken(')");
        T.Check("control, SQLite's own message does carry the number", T.Throws<SqliteException>(() => InputCases.Sql(db, "SELECT * FROM accounts")) is null);
        try { InputCases.Sql(db, "SELECT * FROM accounts"); }
        catch (SqliteException ex) { T.Check("control, and it is the full SteamID", ex.Message.Contains(InputCases.Sid(1001))); }
    }

    public static void ScanLog(string dir)
    {
        var there = File.Exists(ErrorLog.FilePath);
        var text = there ? File.ReadAllText(ErrorLog.FilePath) : "";
        foreach (var l in text.Split('\n').Where(l => l.Trim().Length > 0).Take(12)) T.Note("errors.log: " + (l.Length > 300 ? l[..300] : l).TrimEnd());
        T.Check("errors.log was written", text.Length > 40);
        T.Check("errors.log: no label, group, note or account name", !text.Contains("CANARY", StringComparison.OrdinalIgnoreCase));
        T.Check("errors.log: no full SteamID", !text.Contains(InputCases.Sid(1001)));
        T.Check("errors.log: no Windows user name", !text.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>After the program ran over all of it: what is in its log, its files and its diagnostic report?</summary>
    public static void Scan(string dir)
    {
        var files = Directory.GetFiles(AppIdentity.DataRoot, "*", SearchOption.AllDirectories);
        T.Note("files in SAV's data folder: " + string.Join(", ", files.Select(Path.GetFileName)));
        var log = ErrorLog.FilePath;
        T.Note(File.Exists(log) ? $"errors.log has {File.ReadAllLines(log).Length} line(s)" : "no errors.log was written");
        T.Check("no label, group, note or account name in any file SAV wrote", T.FilesHolding(files, [C]).Count == 0, string.Join(", ", T.FilesHolding(files, [C])));

        // The report the Diagnostics page builds, from the same parts.
        foreach (var v in Directory.GetDirectories(dir).Order())
        {
            var steam = new WindowsSteamAdapter(v);
            var accounts = steam.GetRememberedAccounts();
            using var s = new AccountStore(Path.Combine(AppIdentity.DataRoot, "accounts.db"));
            var text = DiagnosticReport.Build(new DiagnosticReport.Input
            {
                Install = steam.GetInstall(), ActiveState = steam.GetActiveState(), SteamProcessCount = 0, HelperProcessCount = 0,
                RunningAppId = 0, Accounts = accounts, DatabaseHealth = s.CheckHealth(),
                RecentErrors = ErrorLog.Tail(20, accounts.Select(a => a.Identity.AccountId)),
            });
            T.Check($"diagnostic report over {Path.GetFileName(v)}: no name and no full SteamID",
                !text.Contains("CANARY", StringComparison.OrdinalIgnoreCase) && !text.Contains("7656119"), "found");
        }
        File.WriteAllText(Path.Combine(AppIdentity.DataRoot, "scan-control.txt"), C);
        T.Check("control, the same search finds a readable marker", T.FilesHolding(Directory.GetFiles(AppIdentity.DataRoot), [C]).Count == 1);
    }
}
