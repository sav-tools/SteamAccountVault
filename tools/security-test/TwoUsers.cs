using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SAV.Core;
using SAV.Diagnostics;
using SAV.Infrastructure;
using SAV.Updates;

namespace SavSecurityTest;

/// <summary>
/// Two real Windows users in the Sandbox. A makes SAV data, B attacks it, A
/// comes back. "shared" is a folder both may write: B gets full access to
/// COPIES there, so a refusal by file permissions cannot pass for encryption.
/// </summary>
internal static class TwoUsers
{
    private sealed record Expected(Guid Id, string Alias, string? Group, string? Notes, bool Favorite, bool Archived, string? AccountName);

    private static string MySid => WindowsIdentity.GetCurrent().User!.Value;
    private static string Private => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "test-private.json");
    private static string Data => AppIdentity.DataRoot;
    private static string DbPath => Path.Combine(Data, "accounts.db");

    private static void Who(string expectedUser)
    {
        T.Check($"runs as {expectedUser}, a standard user with its own profile",
            Environment.UserName == expectedUser
            && !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)
            && Data.StartsWith($@"C:\Users\{expectedUser}", StringComparison.OrdinalIgnoreCase), Data);
    }

    private static string[] Around(string db) => [db, db + "-wal", db + "-shm", db + ".bak", db + ".bak.1"];

    private static List<string?[]> Raw(string db, string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string?[]>();
        while (r.Read()) rows.Add([.. Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? null : r.GetValue(i) is byte[] b ? Convert.ToHexString(b) : r.GetValue(i).ToString())]);
        return rows;
    }

    private static string Logical(string db) => string.Join("\n",
        new[] { "SELECT * FROM accounts ORDER BY id", "SELECT * FROM secrets ORDER BY name", "SELECT * FROM switch_history ORDER BY id" }
            .SelectMany(q => Raw(db, q)).Select(r => string.Join("|", r)));

    private static string? SameAs(IReadOnlyList<AccountRecord> got, Expected[] want)
    {
        if (got.Count != want.Length) return $"{got.Count} records";
        foreach (var w in want)
        {
            var g = got.FirstOrDefault(x => x.Id == w.Id);
            if (g is null || g.ProtectedFieldsUnreadable || g.Alias != w.Alias || g.Group != w.Group || g.Notes != w.Notes
                || g.Favorite != w.Favorite || g.Archived != w.Archived || g.AccountName != w.AccountName) return "a record differs";
        }
        return null;
    }

    public static void CreateAsA(string shared)
    {
        Who("savtest-a");
        string M() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var records = new[]
        {
            InputCases.Rec("main " + M(), "group " + M(), "note " + M(), 3001, "synthetic_one") with { Favorite = true },
            InputCases.Rec("\u062D\u0633\u0627\u0628\u064A " + M(), "\u0645\u062C\u0645\u0648\u0639\u0629 " + M(), "\u0645\u0644\u0627\u062D\u0638\u0629 " + M(), 3002, "synthetic_two"),
            InputCases.Rec("\U0001F3AE " + M(), null, M() + new string('\u0635', 3900), 3003, "synthetic_three") with { Archived = true },
            InputCases.Rec("plain " + M(), "group " + M(), null, 3004, "synthetic_four"),
        };
        var want = records.Select(r => new Expected(r.Id, r.Alias, r.Group, r.Notes, r.Favorite, r.Archived, r.AccountName)).ToArray();
        // Only the random parts: they are what must not be readable on disk.
        var markers = want.SelectMany(w => new[] { w.Alias, w.Group, w.Notes }).OfType<string>()
            .Select(s => new string([.. s.Where(char.IsAsciiHexDigitLower)])).Select(s => s[^24..]).ToArray();

        using (var s = new AccountStore(DbPath))
        {
            foreach (var r in records) s.Save(r);
            s.RecordSwitch(records[0].Id, SwitchOutcome.Completed, true);
            s.RecordSwitch(records[1].Id, SwitchOutcome.TimedOut, false);
            T.Check("A: SAV says the details are protected", s.ProtectionState == MetadataProtectionState.Protected, s.ProtectionState.ToString());
            s.BackupTo(DbPath + ".bak");
            T.Check("A: no label, group or note readable on disk while open", T.FilesHolding(Around(DbPath), markers) is { Count: 0 }, "found");
        }
        SqliteConnection.ClearAllPools();
        T.Check("A: none readable on disk after closing", T.FilesHolding(Around(DbPath), markers) is { Count: 0 }, "found");
        var control = Path.Combine(Data, "scanner-control.txt");
        File.WriteAllText(control, "x" + markers[3] + "x");
        T.Check("A: control, the same search does find a readable marker", T.FilesHolding([control], markers).Count == 1);
        File.Delete(control);
        using (var s = new AccountStore(DbPath))
        {
            T.Check("A: every record reads back after reopening", SameAs(s.List(), want) is null, SameAs(s.List(), want));
            T.Check("A: both history rows are there", s.History().Count == 2);
            s.BackupTo(Path.Combine(shared, "copy-untouched.db"));
            s.BackupTo(Path.Combine(shared, "copy-for-b.db"));
            s.BackupTo(Path.Combine(shared, "copy-rekey.db"));
        }
        SqliteConnection.ClearAllPools();
        var enc = Raw(DbPath, "SELECT alias, group_name, notes FROM accounts").SelectMany(r => r).OfType<string>().ToArray();
        T.Check("A: all 10 stored details are encrypted values", enc.Length == 10 && enc.All(MetadataProtection.IsProtected), enc.Length.ToString());

        var secret = RandomNumberGenerator.GetBytes(48);
        var blob = new DpapiProtector().Protect(secret);
        T.Check("A: opens its own protected bytes", new DpapiProtector().Unprotect(blob).AsSpan().SequenceEqual(secret));
        File.WriteAllBytes(Path.Combine(shared, "a-blob.bin"), blob);

        // The updater's folder: in A's profile, and in a place whose own
        // permissions let everyone in, where only SAV's explicit ones stand.
        foreach (var root in new[] { Data, Path.Combine(shared, "open-root") })
        {
            Directory.CreateDirectory(root);
            var st = new UpdateStaging(root);
            st.Prepare();
            File.WriteAllText(Path.Combine(st.Directory, "SAV_v9.9.9_Setup.exe"), "staged by A");
            T.Check("A: update note stored in " + (root == Data ? "the profile" : "the open folder"),
                new PendingUpdate("1.0.3", "9.9.9", "v9.9.9", "SAV_v9.9.9_Setup.exe", new string('c', 64), DateTimeOffset.UtcNow).Save(st.Directory));
        }
        File.WriteAllText(Private, JsonSerializer.Serialize(new { want, digest = InputCases.Digest(Data), staged = InputCases.Digest(Path.Combine(shared, "open-root")) }));
        File.WriteAllText(Path.Combine(shared, "a.txt"), MySid + "\n" + Data);
    }

    private static bool Denied(Action a)
    {
        try { a(); return false; }
        catch (UnauthorizedAccessException) { return true; }
    }

    public static void CheckAsB(string shared)
    {
        Who("savtest-b");
        var a = File.ReadAllLines(Path.Combine(shared, "a.txt"));
        T.Check("B: is a different Windows user from A", a[0] != MySid && a[0].StartsWith("S-1-5-21-", StringComparison.Ordinal));

        // --- file permissions
        var aDb = Path.Combine(a[1], "accounts.db");
        T.Check("B permissions: cannot list A's SAV folder", Denied(() => Directory.GetFiles(a[1])));
        T.Check("B permissions: cannot read A's database", Denied(() => File.OpenRead(aDb).Dispose()));
        T.Check("B permissions: cannot read A's backup", Denied(() => File.OpenRead(aDb + ".bak").Dispose()));
        T.Check("B permissions: cannot write in A's SAV folder", Denied(() => File.WriteAllText(Path.Combine(a[1], "b.txt"), "b")));
        T.Check("B permissions: cannot read A's update note", Denied(() => File.ReadAllText(Path.Combine(a[1], "updates", PendingUpdate.FileName))));
        var open = Path.Combine(shared, "open-root");
        var staged = Path.Combine(open, "updates", "SAV_v9.9.9_Setup.exe");
        File.WriteAllText(Path.Combine(open, "b-control.txt"), "b");
        T.Check("B permissions: control, B can write in the open folder around the staging folder", File.Exists(Path.Combine(open, "b-control.txt")));
        File.Delete(Path.Combine(open, "b-control.txt"));
        T.Check("B permissions: cannot list the staging folder in the open place", Denied(() => Directory.GetFiles(Path.Combine(open, "updates"))));
        T.Check("B permissions: cannot replace the staged installer", Denied(() => File.WriteAllText(staged, "b")));
        T.Check("B permissions: cannot delete the staged installer", Denied(() => File.Delete(staged)));
        T.Check("B permissions: cannot add a file beside it", Denied(() => File.WriteAllText(Path.Combine(open, "updates", "b.txt"), "b")));
        T.Check("B permissions: cannot forge the update note", Denied(() => File.WriteAllText(Path.Combine(open, "updates", PendingUpdate.FileName), "{}")));
        var moved = false;
        try { Directory.Move(Path.Combine(open, "updates"), Path.Combine(open, "moved")); moved = true; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        T.Check("B permissions: cannot move the staging folder away", !moved);
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "b.txt"), "b");
        T.Check("B permissions: control, B can write in B's own SAV folder", File.Exists(Path.Combine(Data, "b.txt")));

        // --- encryption, on copies B may read and write freely
        var dp = new DpapiProtector();
        var mine = RandomNumberGenerator.GetBytes(48);
        T.Check("B encryption: control, B opens B's own protected bytes", dp.Unprotect(dp.Protect(mine)).AsSpan().SequenceEqual(mine));
        var blob = File.ReadAllBytes(Path.Combine(shared, "a-blob.bin"));
        T.Check("B encryption: B can read A's protected bytes but not open them", blob.Length > 48 && T.Throws<CryptographicException>(() => dp.Unprotect(blob)) is null);

        var copy = Path.Combine(shared, "copy-for-b.db");
        var fields = Raw(copy, "SELECT alias, group_name, notes FROM accounts").SelectMany(r => r).OfType<string>().ToArray();
        T.Check("B encryption: B reads all 10 stored values in the copy, and none of them opens",
            fields.Length == 10 && fields.All(f => T.Throws<CryptographicException>(() => dp.Unprotect(Convert.FromBase64String(f["dpapi1:".Length..]))) is null));
        var before = Logical(copy);
        var hush = "bmark" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(10));
        using (var s = new AccountStore(copy))
        {
            var l = s.List();
            T.Check("B: SAV says the details belong to another Windows user", s.ProtectionState == MetadataProtectionState.KeyBelongsToAnotherUser, s.ProtectionState.ToString());
            T.Check("B: SAV does not claim protection it cannot use", !s.MetadataProtected);
            T.Check("B: all four accounts are listed, every one marked unreadable", l.Count == 4 && l.All(r => r.ProtectedFieldsUnreadable && r.Group is null && r.Notes is null));
            T.Check("B: the name shown is the Steam account name, not A's label", l.All(r => r.Alias == r.AccountName));
            T.Check("B: adding a record is refused", T.Throws<ProtectionUnavailableException>(() => s.Save(InputCases.Rec(hush, hush, hush))) is null, T.Throws<ProtectionUnavailableException>(() => s.Save(InputCases.Rec(hush, hush, hush))));
            T.Check("B: adding several records is refused", T.Throws<ProtectionUnavailableException>(() => s.SaveMany([InputCases.Rec(hush + "1"), InputCases.Rec(hush + "2")])) is null);
            // The whole database is refused first; the per-record guard behind it is
            // reached only when the key opens and one record does not.
            T.Check("B: saving over A's record is refused", T.Throws<ProtectionUnavailableException>(() => s.Save(l[0] with { Notes = hush })) is null);
            T.Check("B: deleting the unreadable mark does not get past it", T.Throws<ProtectionUnavailableException>(() => s.Save(l[0] with { Notes = hush, ProtectedFieldsUnreadable = false })) is null);
            T.Check("B: nothing B tried is on disk while open", T.FilesHolding(Around(copy), [hush]).Count == 0);
        }
        SqliteConnection.ClearAllPools();
        T.Check("B: every stored value in the copy is exactly as A left it", Logical(copy) == before);
        T.Check("B: nothing B tried is on disk after closing", T.FilesHolding(Around(copy), [hush]).Count == 0);

        // --- "Start again on this machine", on its own copy
        var rekey = Path.Combine(shared, "copy-rekey.db");
        using (var s = new AccountStore(rekey))
        {
            var n = s.StartAgainOnThisMachine(Path.Combine(shared, "a-before-rekey.db"));
            T.Check("B start again: four records get a placeholder", n == 4, n.ToString());
            s.Save(InputCases.Rec(hush, hush, hush));
            T.Check("B start again: B can now store B's own details, protected", s.ProtectionState == MetadataProtectionState.Protected && s.List().Any(r => r.Notes == hush), s.ProtectionState.ToString());
        }
        SqliteConnection.ClearAllPools();
        T.Check("B start again: B's details are not readable on disk", T.FilesHolding(Around(rekey), [hush]).Count == 0);

        // For the program itself, started as B by the script.
        File.Copy(Path.Combine(shared, "copy-untouched.db"), DbPath, overwrite: true);
    }

    public static void ReturnToA(string shared)
    {
        Who("savtest-a");
        using var doc = JsonDocument.Parse(File.ReadAllText(Private));
        var want = doc.RootElement.GetProperty("want").Deserialize<Expected[]>()!;
        T.Check("A back: A's SAV folder is byte for byte as A left it", InputCases.Digest(Data) == doc.RootElement.GetProperty("digest").GetString());
        T.Check("A back: the staged files in the open folder are as A left them", InputCases.Digest(Path.Combine(shared, "open-root")) == doc.RootElement.GetProperty("staged").GetString());
        foreach (var (what, db, history) in new[]
        {
            ("A's own database", DbPath, 2), ("the copy B never opened", Path.Combine(shared, "copy-untouched.db"), 2),
            ("the copy B attacked", Path.Combine(shared, "copy-for-b.db"), 2), ("the copy SAV kept before B started again", Path.Combine(shared, "a-before-rekey.db"), 2),
        })
        {
            using var s = new AccountStore(db);
            var seen = SameAs(s.List(), want);
            T.Check($"A back: every record reads exactly in {what}", seen is null && s.History().Count == history && s.ProtectionState == MetadataProtectionState.Protected, seen ?? s.ProtectionState.ToString());
            T.Check($"A back: integrity check in {what}", s.CheckHealth().StartsWith("ok", StringComparison.Ordinal), "not ok");
        }
        using (var s = new AccountStore(Path.Combine(shared, "copy-rekey.db")))
            T.Check("A back: the copy B took over is now B's, and A cannot read B's details",
                s.ProtectionState == MetadataProtectionState.KeyBelongsToAnotherUser && s.List().All(r => r.ProtectedFieldsUnreadable), s.ProtectionState.ToString());
    }
}
