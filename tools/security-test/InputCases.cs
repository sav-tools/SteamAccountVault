using System.Diagnostics;
using System.Text;
using Microsoft.Data.Sqlite;
using SAV.Core;
using SAV.Infrastructure;
using SAV.Recovery;
using SAV.Steam;
using SAV.Updates;

namespace SavSecurityTest;

/// <summary>Hostile files and values. Everything lives under one new folder.</summary>
internal static class InputCases
{
    internal const string Canary = "CANARYk3v9";
    internal const string DepotKey = "DEPOTKEYz7q1";

    // Valid individual SteamIDs with made-up account numbers.
    internal static string Sid(uint n) => (SteamIdentity.SteamId64Base + n).ToString();

    internal static string User(string sid, string name, string persona = "p", string time = "1760000000") =>
        $"\t\"{sid}\"\n\t{{\n\t\t\"AccountName\"\t\t\"{name}\"\n\t\t\"PersonaName\"\t\t\"{persona}\"\n\t\t\"RememberPassword\"\t\t\"1\"\n\t\t\"Timestamp\"\t\t\"{time}\"\n\t}}\n";

    internal static string Users(params string[] blocks) => "\"users\"\n{\n" + string.Concat(blocks) + "}\n";

    internal static string Config(string accounts) =>
        "\"InstallConfigStore\"\n{\n\t\"Accounts\"\n\t{\n" + accounts + "\t}\n\t\"depots\"\n\t{\n\t\t\"1\"\n\t\t{\n\t\t\t\"DecryptionKey\"\t\t\"" + DepotKey + "\"\n\t\t}\n\t}\n}\n";

    internal static string Entry(string name, string sid, string beforeBrace = "", string afterBrace = "") =>
        $"\t\t\"{name}\"\n{beforeBrace}\t\t{{\n{afterBrace}\t\t\t\"SteamID\"\t\t\"{sid}\"\n\t\t}}\n";

    private static string _root = "";
    private static int _n;

    private static string New()
    {
        var d = Path.Combine(_root, "c" + ++_n);
        Directory.CreateDirectory(d);
        return d;
    }

    private static WindowsSteamAdapter Steam(byte[]? login, byte[]? config = null)
    {
        var d = New();
        Directory.CreateDirectory(Path.Combine(d, "config"));
        if (login is not null) File.WriteAllBytes(Path.Combine(d, "config", "loginusers.vdf"), login);
        if (config is not null) File.WriteAllBytes(Path.Combine(d, "config", "config.vdf"), config);
        return new WindowsSteamAdapter(d);
    }

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    /// <summary>Reads a bad list. It must not throw, must say why when nothing was read, and must quote nothing.</summary>
    private static string? BadList(byte[] login, bool mustExplain = true)
    {
        var s = Steam(login);
        var list = s.GetRememberedAccounts();
        _ = s.GetSelectedAccount();
        if (s.AccountListError?.Contains("CANARY", StringComparison.OrdinalIgnoreCase) == true) return "the message quotes the file";
        if (mustExplain && list.Count == 0 && string.IsNullOrEmpty(s.AccountListError)) return "an empty list with no reason given";
        return null;
    }

    public static void Run(string root)
    {
        _root = Path.Combine(root, "input-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        SteamFiles();
        SteamFuzz();
        Records();
        Databases();
        SmallFiles();
        Links();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void SteamFiles()
    {
        var good = User(Sid(1001), "alpha") + User(Sid(1002), "beta");
        T.Case("VDF control: a normal file lists both accounts", () =>
            Steam(B(Users(good))).GetRememberedAccounts().Count == 2 ? null : "not 2 accounts");
        T.Case("VDF control: names missing from the list come from config.vdf", () =>
        {
            var login = Users($"\t\"{Sid(1001)}\"\n\t{{\n\t\t\"PersonaName\"\t\t\"p\"\n\t}}\n");
            var l = Steam(B(login), B(Config(Entry("alpha", Sid(1001))))).GetRememberedAccounts();
            return l.Count == 1 && l[0].AccountName == "alpha" ? null : $"{l.Count} accounts";
        });

        T.Case("VDF 100,000 levels deep is refused", () => BadList(B(string.Concat(Enumerable.Repeat("\"a\"\n{\n", 100_000)))));
        T.Case("VDF over the 32 MB limit is refused", () => BadList(new byte[WindowsLimit + 1]));
        T.Case("VDF 31 MB on one line", () => BadList(B("\"" + new string('x', 31 << 20))), 30);
        T.Case("VDF 31 MB of blank lines", () => BadList(B(new string('\n', 31 << 20))), 30);
        T.Case("VDF 50,000 accounts are read", () =>
        {
            var sb = new StringBuilder();
            for (uint i = 1; i <= 50_000; i++) sb.Append(User(Sid(i), "u" + i));
            var c = Steam(B(Users(sb.ToString()))).GetRememberedAccounts().Count;
            return c == 50_000 ? null : c.ToString();
        }, 30);

        foreach (var (name, bad) in new (string, string)[]
        {
            ("unterminated value", "\t\t\"AccountName\"\t\t\"" + Canary + "\n"),
            ("unquoted words", "\t\t" + Canary + " word\n"),
            ("three strings on a line", $"\t\t\"a\"\t\t\"b\"\t\t\"{Canary}\"\n"),
            ("trailing backslash", "\t\t\"a\"\t\t\"" + Canary + "\\\n"),
            ("block comment", "\t\t/* " + Canary + " */\n"),
            ("brace on the key line", "\t\t\"" + Canary + "\" {\n"),
            ("lone closing braces", "}\n}\n}\n}\n"),
            ("vertical tab", "\t\t\"a\"\v\"" + Canary + "\"\n"),
        })
            T.Case($"VDF {name}: refused, explained, not quoted", () =>
            {
                var s = Steam(B("\"users\"\n{\n" + User(Sid(1001), "alpha") + bad + "}\n"));
                var c = s.GetRememberedAccounts().Count;
                if (c != 0) return $"{c} accounts from a file that is not valid";
                return s.AccountListError is not { Length: > 0 } e ? "no reason given" : e.Contains("CANARY") ? "quoted" : null;
            });
        T.Case("VDF comment after a value is accepted", () =>
            Steam(B(Users(User(Sid(1001), "alpha").Replace("\"p\"\n", "\"p\" // note { }\n")))).GetRememberedAccounts().Count == 1 ? null : "lost");

        T.Case("VDF the same account twice is listed once", () =>
        {
            var l = Steam(B(Users(User(Sid(1001), "alpha"), User(Sid(1001), "gamma")))).GetRememberedAccounts();
            return l.Count == 1 ? null : $"{l.Count}";
        });
        T.Case("VDF repeated name inside one account", () =>
            Steam(B(Users(User(Sid(1001), "alpha").Replace("\t}\n", "\t\t\"AccountName\"\t\t\"second\"\n\t}\n")))).GetRememberedAccounts().Count == 1 ? null : "lost");
        T.Case("VDF \"users\" given twice does not crash", () => BadList(B(Users(good) + Users()), mustExplain: false));
        T.Case("VDF \"users\" as a value, not a block, is explained", () => BadList(B("\"users\"\t\t\"x\"\n")));
        T.Case("VDF no \"users\" is explained", () => BadList(B("\"other\"\n{\n}\n")));
        T.Case("VDF an account given as a value is skipped, the other kept", () =>
            Steam(B(Users($"\t\"{Sid(1003)}\"\t\t\"x\"\n", good))).GetRememberedAccounts().Count == 2 ? null : "not 2");
        T.Case("VDF bad account numbers are skipped, the good ones kept", () =>
        {
            var bad = new[] { "0", "-1", "99999999999999999999999", "18446744073709551615", "abc", " ", "\u0667\u0666\u0665", "76561197960265728", "1e17" };
            var l = Steam(B(Users([.. bad.Select(b => User(b, "bad")), good]))).GetRememberedAccounts();
            return l.Count(a => a.AccountName is "alpha" or "beta") == 2 ? (l.Count == 2 ? null : $"{l.Count} listed") : "a good account was lost";
        });
        T.Case("VDF control, bidi and null characters in names do not crash", () =>
        {
            var l = Steam(B(Users(User(Sid(1001), "al\0pha", "\u202Eevil\u2066\u0007"), User(Sid(1002), "beta")))).GetRememberedAccounts();
            return l.Any(a => a.AccountName == "beta") ? null : "the good account was lost";
        });
        T.Case("VDF 1 MB name does not crash", () => Steam(B(Users(User(Sid(1001), new string('n', 1 << 20)), User(Sid(1002), "beta")))).GetRememberedAccounts().Count == 2 ? null : "lost");

        var text = Users(User(Sid(1001), Canary));
        foreach (var (name, bytes) in new (string, byte[])[]
        {
            ("UTF-8 with a mark", [0xEF, 0xBB, 0xBF, .. B(text)]),
            ("UTF-16 LE", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)]),
            ("UTF-16 BE", [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(text)]),
            ("UTF-16 with no mark", Encoding.Unicode.GetBytes(text)),
            ("UTF-16 mark, UTF-8 text", [0xFF, 0xFE, .. B(text)]),
            ("invalid UTF-8 bytes", [.. B("\"users\"\n{\n"), 0xC0, 0xAF, 0xED, 0xA0, 0x80, 0xFF, 0xFE, (byte)'\n', (byte)'}', (byte)'\n']),
            ("only null bytes", new byte[4096]),
            ("empty file", []),
        })
            T.Case($"VDF encoding, {name}: no crash, no silent empty list", () => BadList(bytes));

        // The name map in config.vdf. The keys after it must never come back.
        T.Case("config.vdf: the depot key is not in the block that is read", () =>
            VdfBlocks.ReadBlock(new StringReader(Config(Entry("alpha", Sid(1001)))), "Accounts", 2) is var b
            && b.Contains("alpha") && !b.Contains(DepotKey) ? null : "wrong block");
        var nameless = B(Users($"\t\"{Sid(1001)}\"\n\t{{\n\t\t\"PersonaName\"\t\t\"p\"\n\t}}\n"));
        foreach (var lines in new[] { 5_000, 200_000, 480_000 })
        {
            var gap = new string('\n', lines);
            T.Case($"config.vdf: {lines:N0} blank lines before an account's brace", () => Quick(() =>
                Steam(nameless, B(Config(Entry("alpha", Sid(1001), beforeBrace: gap)))).GetRememberedAccounts()));
            T.Case($"config.vdf: {lines:N0} blank lines after an account's brace", () => Quick(() =>
                Steam(nameless, B(Config(Entry("alpha", Sid(1001), afterBrace: gap)))).GetRememberedAccounts()));
        }
        T.Case("config.vdf: blank lines before and after the brace", () => Quick(() =>
            Steam(nameless, B(Config(Entry("alpha", Sid(9), new string('\n', 200_000), new string('\n', 200_000)).Replace("SteamID", "Other")))).GetRememberedAccounts()));
        T.Case("config.vdf: 20,000 half-finished entries", () => Quick(() =>
            Steam(nameless, B(Config(string.Concat(Enumerable.Repeat("\t\t\"a\"\n\n\n\n\n\n\n\n\n\n", 20_000))))).GetRememberedAccounts()));
    }

    private const int WindowsLimit = 32 * 1024 * 1024;

    /// <summary>SAV reads these files on its window's own thread, so slow is a fault.</summary>
    private static string? Quick(Action a)
    {
        var c = Stopwatch.StartNew();
        a();
        return c.ElapsedMilliseconds < 3000 ? null : $"took {c.ElapsedMilliseconds} ms";
    }

    private static void SteamFuzz()
    {
        const int seed = 20261225, files = 4000, texts = 150_000;
        var login = Users(User(Sid(1001), Canary + "a", "\u0645\u0631\u062D\u0628\u0627"), User(Sid(1002), Canary + "b", "q\\\"q"));
        var config = Config(Entry(Canary + "a", Sid(1001)) + Entry(Canary + "b", Sid(1002)));
        string[] bits = ["\"", "{", "}", "\n", "\r", "\\", "\t", "//", "\0", "\u2028", "\"\n{\n", "}\n}\n", "\"Accounts\"\n{\n", "\"users\"\n{\n", "\"a\"\t\t\"b\"\n"];
        string Mutate(string s, Random r)
        {
            var sb = new StringBuilder(s);
            for (var k = r.Next(1, 6); k > 0; k--)
            {
                var at = r.Next(sb.Length);
                switch (r.Next(4))
                {
                    case 0: sb.Insert(at, bits[r.Next(bits.Length)]); break;
                    case 1: sb.Remove(at, Math.Min(r.Next(1, 40), sb.Length - at)); break;
                    case 2: sb[at] = (char)r.Next(0, 256); break;
                    default: sb.Insert(at, s.AsSpan(r.Next(s.Length / 2), r.Next(1, s.Length / 2))); break;
                }
                if (sb.Length == 0) sb.Append('x');
            }
            return sb.ToString();
        }

        T.Case($"fuzz: {texts:N0} damaged texts, parser throws only FormatException and quotes nothing", () =>
        {
            var r = new Random(seed);
            for (var i = 0; i < texts; i++)
            {
                try { Vdf.Parse(Mutate(i % 2 == 0 ? login : config, r)); }
                catch (FormatException ex) when (!ex.Message.Contains("CANARY")) { }
                catch (Exception ex) { return $"case {i}: {ex.GetType().Name}"; }
            }
            return null;
        }, 60);
        T.Case($"fuzz: {texts:N0} damaged config.vdf texts, the depot key never comes back", () =>
        {
            // Damage only before the depots block, which is where the reader decides to stop.
            var cut = config.IndexOf("\t\"depots\"", StringComparison.Ordinal);
            var (head, tail) = (config[..cut], config[cut..]);
            var r = new Random(seed + 1);
            int leaks = 0, first = -1;
            for (var i = 0; i < texts; i++)
                if (VdfBlocks.ReadBlock(new StringReader(Mutate(head, r) + tail), "Accounts", 2).Contains(DepotKey))
                { leaks++; if (first < 0) first = i; }
            return leaks == 0 ? null : $"{leaks} leaks, first at case {first}";
        }, 60);
        T.Case($"fuzz: {files:N0} damaged file pairs through the real reader", () =>
        {
            var r = new Random(seed + 2);
            var s = Steam([]);
            var dir = Path.Combine(_root, "c" + _n, "config");
            for (var i = 0; i < files; i++)
            {
                File.WriteAllBytes(Path.Combine(dir, "loginusers.vdf"), Encoding.Latin1.GetBytes(Mutate(login, r)));
                File.WriteAllBytes(Path.Combine(dir, "config.vdf"), Encoding.Latin1.GetBytes(Mutate(config, r)));
                try
                {
                    s.GetRememberedAccounts();
                    s.GetSelectedAccount();
                    if (s.AccountListError?.Contains("CANARY") == true) return $"case {i}: quoted";
                }
                catch (Exception ex) { return $"case {i}: {ex.GetType().Name}"; }
            }
            return null;
        }, 90);
    }

    internal static AccountRecord Rec(string alias, string? group = null, string? notes = null, uint n = 0, string? name = null) => new()
    {
        Id = Guid.NewGuid(), Alias = alias, Group = group, Notes = notes, AccountName = name,
        Identity = n == 0 ? null : SteamIdentity.FromAccountId(n),
    };

    private static void Records()
    {
        foreach (var (what, r) in new (string, AccountRecord)[]
        {
            ("null character in a label", Rec("a\0b")), ("line break in a label", Rec("a\nb")),
            ("right-to-left override in a label", Rec("a\u202Eb")), ("isolate in a group", Rec("a", "g\u2066")),
            ("override in notes", Rec("a", null, "n\u202E")), ("label of spaces", Rec("   ")),
            ("label over 100", Rec(new string('x', 101))), ("group over 100", Rec("a", new string('x', 101))),
            ("notes over 4000", Rec("a", null, new string('x', 4001))), ("account name over 100", Rec("a", name: new string('x', 101))),
            ("colour that is not one", Rec("a") with { Color = "red;}" }),
        })
            T.Case($"record: {what} is refused and not stored", () =>
            {
                using var s = new AccountStore(Path.Combine(New(), "accounts.db"));
                return T.Throws<InvalidDataException>(() => s.Save(r)) ?? (s.Count() == 0 ? null : "stored anyway");
            });
        T.Case("record: SQL, format strings, markers and Arabic come back exactly", () =>
        {
            var path = Path.Combine(New(), "accounts.db");
            string[] odd = ["'); DROP TABLE accounts;--", "\" OR 1=1", "{0}%s%n", "dpapi1:AAAA", "plain1:x", "..\\..\\x", "\u062D\u0633\u0627\u0628\u064A \U0001F3AE", "<b>&amp;"];
            using (var s = new AccountStore(path)) foreach (var o in odd) s.Save(Rec(o, o, o + "\r\n\t" + o, name: o));
            using var again = new AccountStore(path);
            var got = again.List();
            return got.Count == odd.Length && odd.All(o => got.Any(g => g.Alias == o && g.Group == o && g.Notes == o + "\r\n\t" + o && g.AccountName == o)) ? null : "changed";
        });
        T.Case("record: a refused duplicate does not quote the label", () =>
        {
            using var s = new AccountStore(Path.Combine(New(), "accounts.db"));
            s.Save(Rec(Canary));
            try { s.Save(Rec(Canary.ToLowerInvariant())); return "accepted"; }
            catch (DuplicateAliasException ex) { return ex.Message.Contains("CANARY", StringComparison.OrdinalIgnoreCase) ? "quoted" : null; }
        });
    }

    internal static void Sql(string db, string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string Db(int records = 4)
    {
        var path = Path.Combine(New(), "accounts.db");
        using (var s = new AccountStore(path))
        {
            for (var i = 0; i < records; i++) s.Save(Rec($"{Canary} {i}", "g", "n" + i, (uint)(2000 + i), "acct" + i));
            s.RecordSwitch(null, SwitchOutcome.Completed, true);
            s.RecordSwitch(null, SwitchOutcome.Completed, true);
        }
        SqliteConnection.ClearAllPools();
        return path;
    }

    private static void Databases()
    {
        foreach (var (what, sql) in new (string, string)[]
        {
            ("a nonsense date", "UPDATE accounts SET created='zzz' WHERE rowid=1"),
            ("a nonsense id", "UPDATE accounts SET id='x' WHERE rowid=1"),
            ("a negative SteamID", "UPDATE accounts SET steam_id64='-5' WHERE rowid=1"),
            ("a SteamID out of range", "UPDATE accounts SET steam_id64='18446744073709551615' WHERE rowid=1"),
            ("text in a number column", "UPDATE accounts SET favorite='yes' WHERE rowid=1"),
            ("a huge number in a flag", "UPDATE accounts SET archived=9223372036854775807 WHERE rowid=1"),
            ("binary in a text column", "UPDATE accounts SET alias=x'00FF80' WHERE rowid=1"),
            ("a label that is not valid base64", "UPDATE accounts SET alias='dpapi1:***' WHERE rowid=1"),
            ("a truncated encrypted label", "UPDATE accounts SET alias=substr(alias,1,40) WHERE rowid=1"),
            ("another row's ciphertext cut in half", "UPDATE accounts SET notes=substr(notes,1,length(notes)/2) WHERE rowid=1"),
        })
            T.Case($"database row with {what}: the other three survive and SAV says so", () =>
            {
                var path = Db();
                Sql(path, sql);
                using var s = new AccountStore(path);
                var l = s.List();
                var whole = l.Count(r => !r.ProtectedFieldsUnreadable);
                if (whole < 3) return $"only {whole} whole records";
                return whole == 4 || s.UnreadableRows + s.ProtectedRowsUnreadable >= 1 ? null : "nothing says a row is damaged";
            });
        T.Case("history row with a nonsense date: accounts are unaffected", () =>
        {
            var path = Db();
            Sql(path, "UPDATE switch_history SET at='zzz' WHERE id=1");
            using var s = new AccountStore(path);
            if (s.List().Count != 4) return "accounts lost";
            try { T.Note($"history with one damaged row returns {s.History().Count} row(s)"); }
            catch (FormatException) { T.Note("history with one damaged row throws FormatException; the program catches it and shows no history"); }
            return null;
        });
        T.Case("database stamped by a newer version is not written to", () =>
        {
            var path = Db();
            Sql(path, "UPDATE schema_version SET version=99");
            using var s = new AccountStore(path);
            return T.Throws<NewerDatabaseVersionException>(() => s.Save(Rec("new"))) ?? (s.Count() == 4 ? null : "changed");
        });

        foreach (var (what, damage) in new (string, Action<string>)[]
        {
            ("random bytes", p => { var b = new byte[40960]; new Random(7).NextBytes(b); File.WriteAllBytes(p, b); }),
            ("a cut-off file", p => { using var f = File.OpenWrite(p); f.SetLength(5000); }),
            ("a good header and then noise", p => { var b = File.ReadAllBytes(p); new Random(8).NextBytes(b.AsSpan(100)); File.WriteAllBytes(p, b); }),
            ("an empty file", p => File.WriteAllBytes(p, [])),
        })
            T.Case($"database replaced by {what}: the backup is offered and restores all four", () =>
            {
                var path = Db();
                var bak = path + ".bak";
                using (var s = new AccountStore(path)) s.BackupTo(bak);
                SqliteConnection.ClearAllPools();
                damage(path);
                var before = T.Hash(path);
                var e = new RecoveryEngine(path, bak, AccountStore.IsIntactDatabase);
                var a = e.Assess();
                if (T.Hash(path) != before) return "looking at the file changed it";
                if (!a.CanRestore) return "no restore offered: " + a.State;
                var r = e.Restore();
                if (!r.Restored) return "not restored";
                using var again = new AccountStore(path);
                return again.List().Count == 4 && again.ProtectionState == MetadataProtectionState.Protected ? null : "records missing";
            });
        T.Case("database AND backup damaged: no restore is claimed, both files are kept", () =>
        {
            var path = Db();
            var bak = path + ".bak";
            File.WriteAllBytes(path, new byte[9000]);
            File.WriteAllBytes(bak, new byte[9000]);
            var (h1, h2) = (T.Hash(path), T.Hash(bak));
            var a = new RecoveryEngine(path, bak, AccountStore.IsIntactDatabase).Assess();
            return a.CanRestore ? "offered a damaged backup" : T.Hash(path) == h1 && T.Hash(bak) == h2 ? null : "a file changed";
        });
    }

    private static void SmallFiles()
    {
        string[] junk = ["", "null", "[]", "{", "{}", "\"x\"", "5", "{\"Language\":5}", "{\"ViewMode\":\"x\"}", "{\"ViewMode\":99999999999999}", "{\"Language\":null,\"Theme\":null}",
            "{\"FromVersion\":null}", "{\"FromVersion\":\"1.0.3\",\"TargetVersion\":null}", "{\"StartedUtc\":\"zzz\"}", "{\"a\":" + new string('[', 5000), "\0\0\0", new string('{', 60_000)];
        T.Case($"settings: {junk.Length} damaged files load as usable settings", () =>
        {
            foreach (var j in junk)
            {
                var db = Path.Combine(New(), "accounts.db");
                File.WriteAllText(UserPreferences.PathFor(db), j);
                var p = UserPreferences.Load(db);
                if (p.Language is not ("en" or "ar") || p.Theme is not ("dark" or "light") || p.ViewMode is < 0 or > 2) return "unusable value from: " + j[..Math.Min(30, j.Length)];
                if (p.CheckForUpdatesDaily) return "turned update checks on";
            }
            return null;
        });
        T.Case($"update note: {junk.Length} damaged files never read as a finished update", () =>
        {
            foreach (var j in junk)
            {
                var d = New();
                File.WriteAllText(Path.Combine(d, PendingUpdate.FileName), j);
                var o = UpdateOutcomeRule.Evaluate(PendingUpdate.Load(d), ReleaseVersion.Parse("1.0.4"), "installed:1.0.4");
                if (o == UpdateOutcome.Succeeded) return "succeeded from: " + j[..Math.Min(30, j.Length)];
            }
            return null;
        });
        T.Case($"update history: {junk.Length} damaged files do not crash the start-up check", () =>
        {
            foreach (var j in junk)
            {
                var d = New();
                var u = Path.Combine(d, "updates");
                Directory.CreateDirectory(u);
                File.WriteAllText(Path.Combine(u, UpdateState.FileName), j);
                File.WriteAllText(Path.Combine(u, PendingUpdate.FileName), j);
                new UpdateStaging(d).CleanAtStartup(DateTime.UtcNow, TimeSpan.FromDays(7));
                UpdateState.Load(u);
            }
            return null;
        });
    }

    internal static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/J", link, target }, UseShellExecute = false, RedirectStandardOutput = true })!;
        p.WaitForExit();
        if (!new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidOperationException("no junction was made");
    }

    internal static string Digest(string dir) => string.Join("|", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Order().Select(f => Path.GetFileName(f) + T.Hash(f)));

    private static void Links()
    {
        T.Case("link: start-up recovery refuses a data folder that is a junction and changes nothing behind it", () =>
        {
            var target = Path.GetDirectoryName(Db())!;
            var db = Path.Combine(target, "accounts.db");
            File.Copy(db, db + ".bak");
            File.WriteAllBytes(db, new byte[500]);
            var link = Path.Combine(New(), "link");
            Junction(link, target);
            var before = Digest(target);
            var e = new RecoveryEngine(Path.Combine(link, "accounts.db"), Path.Combine(link, "accounts.db.bak"), AccountStore.IsIntactDatabase);
            var a = e.Assess();
            var r = a.CanRestore ? e.Restore() : null;
            return r?.Restored == true ? "restored through the link" : Digest(target) == before ? null : "files behind the link changed";
        });
        T.Case("link: control, the same damage in a real folder is offered a restore", () =>
        {
            var db = Db();
            File.Copy(db, db + ".bak");
            File.WriteAllBytes(db, new byte[500]);
            return new RecoveryEngine(db, db + ".bak", AccountStore.IsIntactDatabase).Assess().CanRestore ? null : "not offered";
        });
        T.Case("link: the updater refuses a staging folder that is a junction", () =>
        {
            var target = New();
            File.WriteAllText(Path.Combine(target, "SAV_v1.0.9_Setup.exe"), "not SAV's");
            var root = New();
            Junction(Path.Combine(root, "updates"), target);
            var before = Digest(target);
            var s = new UpdateStaging(root);
            s.CleanAtStartup(DateTime.UtcNow.AddDays(90), TimeSpan.Zero);
            s.Clean();
            return T.Throws<UpdateRejectedException>(s.Prepare) ?? (Digest(target) == before ? null : "files behind the link changed");
        });
        T.Case("link: a backup name that is a hard link to another file does not write through it", () =>
        {
            var db = Db();
            var other = Path.Combine(New(), "someone-elses.txt");
            File.WriteAllText(other, "not SAV's");
            foreach (var n in new[] { ".bak", ".bak.1", ".bak.tmp", ".bak.new", ".bak.new.tmp" })
            {
                using var p = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/H", db + n, other }, UseShellExecute = false, RedirectStandardOutput = true })!;
                p.WaitForExit();
                if (!File.Exists(db + n)) return "no hard link was made";
            }
            using var s = new AccountStore(db);
            s.BackupToIfSafe(db + ".bak", out _);
            s.BackupToIfSafe(db + ".bak", out _);
            return File.ReadAllText(other) == "not SAV's" ? null : "the other file was overwritten";
        });
        T.Case("link: the database opened directly through a junction (known, same user only)", () =>
        {
            var target = Path.GetDirectoryName(Db())!;
            var link = Path.Combine(New(), "link");
            Junction(link, target);
            using var s = new AccountStore(Path.Combine(link, "accounts.db"));
            T.Note($"AccountStore itself follows a junction ({s.List().Count} records read); the refusal is in start-up recovery");
            return null;
        });
        {
            var db = Path.Combine(New(), "accounts.db");
            var other = Path.Combine(New(), "someone-elses.txt");
            File.WriteAllText(other, "not SAV's");
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/H", UserPreferences.PathFor(db) + ".tmp", other }, UseShellExecute = false, RedirectStandardOutput = true })!) p.WaitForExit();
            T.Case("link: saving settings does not write through a link left at its temporary name", () =>
            {
                new UserPreferences().Save(db);
                return File.ReadAllText(other) == "not SAV's" ? null : "the other file was overwritten";
            });
        }
    }
}
