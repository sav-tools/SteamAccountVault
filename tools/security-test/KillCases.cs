using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using SAV.Core;
using SAV.Infrastructure;

namespace SavSecurityTest;

/// <summary>
/// A real process, really terminated, while the shipped store is between
/// encrypting old plain-text records and removing their old text. Twenty
/// kills: five each of {first upgrade of an unencrypted file, repair of one
/// unencrypted record} x {before anything was cleaned, before the rewrite}.
/// Then one case where another reader blocks the last clean-up step.
/// The stop points are the store's own internal ones, reached by reflection;
/// if they are ever gone this fails, it does not skip.
/// </summary>
internal static class KillCases
{
    private static readonly string[] Steps = ["Starting", "BeforeRewrite"];
    private static int _checksBefore;

    public static void Run(string root)
    {
        Directory.CreateDirectory(root);
        int killed = 0, invalid = 0;
        for (var repeat = 1; repeat <= 5; repeat++)
            foreach (var repair in new[] { false, true })
                foreach (var step in Steps)
                {
                    var what = $"kill {killed + invalid + 1:00} ({(repair ? "repair" : "upgrade")}, {step}, {repeat} of 5)";
                    _checksBefore = T.Passed + T.Failed;
                    var valid = false;
                    try { valid = One(what, Path.Combine(root, Guid.NewGuid().ToString("N")), repair, step, repeat); }
                    catch (Exception ex) { T.Check($"{what}: finished", false, ex.ToString()); }
                    if (valid) killed++; else invalid++;
                    Console.WriteLine($"KILL  {what}: {(valid ? "valid" : "INVALID")}, {T.Passed + T.Failed - _checksBefore} checks");
                }
        T.Check("20 valid forced kills", killed == 20 && invalid == 0, $"{killed} valid, {invalid} invalid");
        BusyReader(Path.Combine(root, Guid.NewGuid().ToString("N")));
    }

    // ------------------------------------------------------- the worker

    /// <summary>Opens the database as SAV does, says when it has reached the step, and waits to be killed.</summary>
    public static void Worker(string dir, string step)
    {
        var ready = Path.Combine(dir, "ready.txt");
        using var store = Open(Path.Combine(dir, "accounts.db"), null, at =>
        {
            if (at != step) return;
            var lines = new List<string> { Environment.ProcessId.ToString(CultureInfo.InvariantCulture), Environment.ProcessPath!, Environment.CommandLine, at };
            lines.AddRange(Used());
            File.WriteAllLines(ready + ".tmp", lines);
            File.Move(ready + ".tmp", ready);
            Thread.Sleep(TimeSpan.FromSeconds(30));
            Environment.Exit(77);   // nobody killed it: the case does not count
        });
        Environment.Exit(78);       // the step was never reached
    }

    private static string[] Used() =>
    [
        .. Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
            .Where(m => m.ModuleName!.Contains("sqlite3", StringComparison.OrdinalIgnoreCase)).Select(m => m.ModuleName + " " + T.Hash(m.FileName)).Order(StringComparer.Ordinal),
        "SAV.Infrastructure.dll " + T.Hash(typeof(AccountStore).Assembly.Location),
    ];

    // ------------------------------------------------------- one kill

    private static bool One(string what, string dir, bool repair, string step, int repeat)
    {
        var freed = "FREED" + Guid.NewGuid().ToString("N");
        var live = "LIVE" + Guid.NewGuid().ToString("N");
        var db = Path.Combine(dir, "accounts.db");
        var expected = Seed(db, repair, freed, live);
        var expectedHistory = expected.History;
        string[] files = [db, db + "-wal", db + "-shm"];

        // The backup an older build left behind, with the text still in it.
        File.Copy(db, db + ".bak");
        T.Check($"{what}: old text is on disk before the start", Holding(files, freed) && Holding(files, live));

        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "kill-worker", dir, step }) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        var ready = Path.Combine(dir, "ready.txt");
        for (var n = 0; n < 1000 && !File.Exists(ready) && !p.HasExited; n++) Thread.Sleep(20);
        if (p.HasExited || !File.Exists(ready))
        {
            if (!p.HasExited) p.Kill();
            T.Check($"{what}: the worker reached the step", false, p.HasExited ? $"exit {p.ExitCode}" : "no answer");
            return false;
        }

        var said = File.ReadAllLines(ready);
        var itself = said[0] == p.Id.ToString(CultureInfo.InvariantCulture)
                     && said[1] == Environment.ProcessPath && p.MainModule!.FileName == Environment.ProcessPath
                     && said[2].Contains("kill-worker", StringComparison.Ordinal) && said[2].Contains(dir, StringComparison.Ordinal)
                     && said[3] == step;
        T.Check($"{what}: the process at the step is the one that was started", itself, string.Join(" | ", said[..4]));
        T.Check($"{what}: it runs the same shipped files", said.Length > 5 && said[4..].SequenceEqual(Used()), string.Join(", ", said[4..]));
        T.Check($"{what}: old text still on disk at the step", Holding(files, freed));
        var before = T.Hash(db) + T.Hash(db + "-wal");

        p.Kill();
        var gone = p.WaitForExit(10_000);
        T.Check($"{what}: terminated by force (exit -1)", gone && p.ExitCode == -1, gone ? $"exit {p.ExitCode}" : "still running");
        if (!itself || !gone || p.ExitCode != -1) return false;

        // The first thing to open these files again is the shipped store: a
        // raw connection would do the log recovery for it. SQL looks at a copy.
        T.Check($"{what}: nothing was tidied up on the way out", File.Exists(db + "-wal") && T.Hash(db) + T.Hash(db + "-wal") == before);
        T.Check($"{what}: old text still on disk after the kill", Holding(files, freed));
        var copy = CopyOf(db, "after-kill");
        T.Check($"{what}: the records were already encrypted", Text(copy, "SELECT MAX(version) FROM schema_version") == "2"
            && Text(copy, $"SELECT COUNT(*) FROM accounts WHERE alias NOT LIKE 'dpapi1:%' OR notes NOT LIKE 'dpapi1:%' OR group_name NOT LIKE 'dpapi1:%'") == "0"
            && Text(copy, "SELECT COUNT(*) FROM accounts") == expected.Rows.Length.ToString(CultureInfo.InvariantCulture));
        T.Check($"{what}: the unfinished clean-up is written in the file", Owed(copy) == 1);

        if (repair && repeat == 1)
        {
            // Without that note the old text would stay: this is what the
            // checks below would look like if the note were missing.
            var broken = CopyOf(db, "no-note");
            InputCases.Sql(broken, "DELETE FROM secrets WHERE name = 'scrub-owed-v1'");
            using (Open(broken, null, null)) T.Check($"{what}: CONTROL, without the note the old text stays", Holding([broken, broken + "-wal"], freed));
            SqliteConnection.ClearAllPools();
        }

        var scrubs = 0;
        using (var s = Open(db, null, at => { if (at == "Starting") scrubs++; }))
        {
            T.Check($"{what}: the next start finishes the clean-up", scrubs == 1 && s.ProtectionState == MetadataProtectionState.Protected && s.ProtectionProblem is null,
                $"{scrubs}, {s.ProtectionState}, {s.ProtectionProblem}");
            T.Check($"{what}: no old text while SAV is open", !Holding(files, freed) && !Holding(files, live));
            Same(what, s, expected.Rows, expectedHistory);
            T.Check($"{what}: the database is sound", s.CheckHealth() == $"ok ({expected.Rows.Length} records)", s.CheckHealth());
            T.Check($"{what}: a new backup is taken", s.BackupToIfSafe(db + ".bak", out var why), why);
            T.Check($"{what}: the new backup holds no old text", !Holding([db + ".bak"], freed) && !Holding([db + ".bak"], live));
            T.Check($"{what}: the older backup is kept, old text and all", Holding([db + ".bak.1"], freed));
        }
        SqliteConnection.ClearAllPools();
        T.Check($"{what}: no old text after SAV closes", !Holding(files, freed) && !Holding(files, live));
        copy = CopyOf(db, "after-restart");
        T.Check($"{what}: the clean-up is recorded as finished", Owed(copy) == 0 && Text(copy, "SELECT COUNT(*) FROM secrets WHERE name = 'scrub-complete-v1'") == "1");

        scrubs = 0;
        using (var s = Open(db, null, _ => scrubs++)) Same($"{what}, a later start", s, expected.Rows, expectedHistory);
        T.Check($"{what}: a later start has nothing left to clean", scrubs == 0, scrubs.ToString(CultureInfo.InvariantCulture));
        SqliteConnection.ClearAllPools();
        return true;
    }

    // ------------------------------------------------------- a blocked last step

    private static void BusyReader(string dir)
    {
        const string what = "busy reader";
        var freed = "FREED" + Guid.NewGuid().ToString("N");
        var live = "LIVE" + Guid.NewGuid().ToString("N");
        var db = Path.Combine(dir, "accounts.db");
        var expected = Seed(db, false, freed, live);
        string[] files = [db, db + "-wal", db + "-shm"];
        using var reader = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        reader.Open();
        void Do(string sql) { using var c = reader.CreateCommand(); c.CommandText = sql; c.ExecuteScalar(); }
        Do("SELECT COUNT(*) FROM accounts");
        using (var s = Open(db, null, at => { if (at == "BeforeRewrite") { Do("BEGIN DEFERRED"); Do("SELECT COUNT(*) FROM accounts"); } }))
        {
            T.Check($"{what}: the last step really was blocked", Holding(files, freed));
            T.Check($"{what}: SAV says old text may remain", s.ProtectionState == MetadataProtectionState.ProtectedButOldTextMayRemain && s.ProtectionProblem is not null, s.ProtectionState.ToString());
            Same(what, s, expected.Rows, expected.History);
            using var c = reader.CreateCommand();
            Do("COMMIT");
            c.CommandText = "SELECT COUNT(*) FROM secrets WHERE name = 'scrub-owed-v1'";
            T.Check($"{what}: the unfinished clean-up is written in the file", (long)c.ExecuteScalar()! == 1);
        }
        SqliteConnection.ClearAllPools();
        using (var s = Open(db, null, null))
        {
            T.Check($"{what}: the next start finishes it", s.ProtectionState == MetadataProtectionState.Protected && !Holding(files, freed) && !Holding(files, live), s.ProtectionState.ToString());
            Same($"{what}, next start", s, expected.Rows, expected.History);
        }
        SqliteConnection.ClearAllPools();
    }

    // ------------------------------------------------------- fixtures

    private static (string[] Rows, string[] History) Seed(string db, bool repair, string freed, string live)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(db)!);
        var records = Enumerable.Range(1, 4).Select(n => InputCases.Rec($"{live} name {n}", $"{live} group {n % 2}", $"{live}\nnote {n} \u062D\u0633\u0627\u0628", (uint)(3000 + n), "acct" + n) with
        {
            Favorite = n % 2 == 0, Archived = n == 3, Color = n == 1 ? "#2F8FF0" : null,
        }).ToList();
        string[] rows, history;
        using (var s = new AccountStore(db, repair ? null : new Off()))
        {
            foreach (var r in records) s.Save(r);
            s.RecordSwitch(records[0].Id, SwitchOutcome.Completed, true);
            s.RecordSwitch(records[1].Id, SwitchOutcome.Completed, false);
            rows = Rows(s); history = History(s);
        }
        SqliteConnection.ClearAllPools();
        if (repair)
        {
            // A record written the way builds from before encryption did.
            var id = Guid.NewGuid();
            const string when = "2026-01-02T03:04:05.0000000+00:00";
            InputCases.Sql(db, $"""
                INSERT INTO accounts(id, steam_id64, account_name, alias, alias_key, group_name, favorite, archived, color, notes, created, updated)
                VALUES ('{id}', '{InputCases.Sid(3999)}', 'oldbuild', '{live} old', '{live.ToUpperInvariant()} OLD', '{live} oldgroup', 1, 0, '#D8A23C', '{live} oldnote', '{when}', '{when}')
                """);
            var at = DateTimeOffset.Parse(when, CultureInfo.InvariantCulture);
            rows = [.. rows.Append(Row(InputCases.Rec($"{live} old", $"{live} oldgroup", $"{live} oldnote", 3999, "oldbuild") with
                { Id = id, Favorite = true, Color = "#D8A23C", Created = at, Updated = at })).Order(StringComparer.Ordinal)];
        }

        // Pages an older build freed without wiping them.
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            var sql = new StringBuilder("PRAGMA secure_delete=OFF;");
            for (var i = 0; i < 60; i++)
                sql.Append(CultureInfo.InvariantCulture, $"INSERT INTO accounts(id, alias, alias_key, notes, created, updated) VALUES ('{Guid.NewGuid()}', 'x{i}', 'FREED{i}', '{freed}{new string('Z', 2500)}', '2026-01-01T00:00:00+00:00', '2026-01-01T00:00:00+00:00');");
            sql.Append("DELETE FROM accounts WHERE alias_key LIKE 'FREED%';");
            cmd.CommandText = sql.ToString();
            cmd.ExecuteNonQuery();
        }
        return (rows, history);
    }

    private sealed class Off : IDataProtector   // the state builds before encryption were in
    {
        public byte[] Protect(byte[] plaintext) => throw new CryptographicException("off");
        public byte[] Unprotect(byte[] ciphertext) => throw new CryptographicException("off");
    }

    // ------------------------------------------------------- helpers

    private static string Row(AccountRecord r) => string.Join('\u001F', r.Id, r.Alias, r.Group, r.Notes, r.AccountName, r.Identity?.SteamId64,
        r.Favorite, r.Archived, r.Color, r.LastVerifiedLogin?.ToString("O"), r.Created.ToString("O"), r.Updated.ToString("O"), r.ProtectedFieldsUnreadable);
    private static string[] Rows(AccountStore s) => [.. s.List().Select(Row).Order(StringComparer.Ordinal)];
    private static string[] History(AccountStore s) => [.. s.History().Select(h => $"{h.AccountId}|{h.At:O}|{h.Outcome}|{h.Verified}")];

    private static void Same(string what, AccountStore s, string[] rows, string[] history)
    {
        T.Check($"{what}: every record and every field is unchanged", rows.Length >= 4 && Rows(s).SequenceEqual(rows));
        T.Check($"{what}: the switch history is unchanged", history.Length == 2 && History(s).SequenceEqual(history));
    }

    private static bool Holding(IEnumerable<string> files, string marker) => T.FilesHolding(files, [marker]).Count > 0;

    /// <summary>The database and its log as they are now, somewhere else.</summary>
    private static string CopyOf(string db, string name)
    {
        var to = Path.Combine(Path.GetDirectoryName(db)!, name);
        Directory.CreateDirectory(to);
        foreach (var end in new[] { "", "-wal" })
            if (File.Exists(db + end)) File.Copy(db + end, Path.Combine(to, "accounts.db" + end));
        return Path.Combine(to, "accounts.db");
    }

    private static string? Text(string db, string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static int Owed(string db) => int.Parse(Text(db, "SELECT COUNT(*) FROM secrets WHERE name = 'scrub-owed-v1'")!, CultureInfo.InvariantCulture);

    /// <summary>The store's own internal constructor, whose third argument is told when each step is reached.</summary>
    private static AccountStore Open(string db, IDataProtector? protector, Action<string>? onStep)
    {
        var step = typeof(AccountStore).GetNestedType("ScrubStep", BindingFlags.NonPublic) ?? throw new MissingMemberException("ScrubStep");
        if (!Enum.GetNames(step).SequenceEqual(Steps)) throw new MissingMemberException("ScrubStep has other steps now");
        var hook = typeof(Action<>).MakeGenericType(step);
        var make = typeof(AccountStore).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(string), typeof(IDataProtector), hook])
                   ?? throw new MissingMemberException("the internal constructor");
        var told = onStep is null ? null : typeof(Told).GetMethod(nameof(Told.At))!.MakeGenericMethod(step).CreateDelegate(hook, new Told(onStep));
        try { return (AccountStore)make.Invoke([db, protector, told]); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null) { throw ex.InnerException; }
    }

    private sealed class Told(Action<string> on) { public void At<TStep>(TStep step) => on(step!.ToString()!); }
}
