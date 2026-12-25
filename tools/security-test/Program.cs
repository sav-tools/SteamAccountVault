using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace SavSecurityTest;

/// <summary>
/// Drives the exact shipped SAV files with hostile input and, inside Windows
/// Sandbox, with two real Windows users. Synthetic data only. "input" and
/// "kill" may run anywhere: they use their own folder. Every other mode uses the
/// program's real folders and refuses to run outside the Sandbox.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length < 2) { Console.WriteLine("usage: <mode> <folder>"); return 2; }
        var (mode, dir) = (args[0], Path.GetFullPath(args[1]));
        if (mode is not ("input" or "kill" or "kill-worker") && !File.Exists(@"C:\in\sandbox-only.txt")) { Console.WriteLine("Sandbox only"); return 2; }
        try
        {
            switch (mode)
            {
                case "input": InputCases.Run(dir); break;
                case "kill": KillCases.Run(dir); break;
                case "kill-worker": KillCases.Worker(dir, args[2]); break;
                case "a-create": TwoUsers.CreateAsA(dir); break;
                case "b-check": TwoUsers.CheckAsB(dir); break;
                case "a-return": TwoUsers.ReturnToA(dir); break;
                case "recovery-files": RecoveryFiles(dir); break;
                case "app-variants": AppCases.Variants(dir); break;
                case "app-seed": AppCases.Seed(dir); break;
                case "app-scan": AppCases.Scan(dir); break;
                case "app-badschema": AppCases.BadSchema(dir); break;
                case "app-log": AppCases.ScanLog(dir); break;
                default: Console.WriteLine("unknown mode"); return 2;
            }
        }
        catch (Exception ex) { T.Check("the test itself finished", false, ex.ToString()); }
        T.Hashes();
        Console.WriteLine($"{mode}: {T.Passed} passed, {T.Failed} failed");
        Console.Out.Flush();
        Environment.Exit(T.Failed == 0 ? 0 : 1);   // a case that hung is still running
        return 0;
    }

    /// <summary>
    /// For tools/installer-test: fills SAV's data folder with files its own
    /// shipped recovery code leaves, and lists them.
    /// </summary>
    private static void RecoveryFiles(string dir)
    {
        RecoveryArtifacts.Make(dir, "accounts", 3001);
        RecoveryArtifacts.Make(dir, "demo", 3101);
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            T.Note("made " + Path.GetRelativePath(dir, f));
        T.Check("the note about owed work is there", File.Exists(Path.Combine(dir, "accounts.db.owed")));
        T.Check("a backup set aside from .bak.new is there, and is a whole database",
            Directory.GetFiles(dir, "accounts.db.bak.new.kept-*").Any(SAV.Infrastructure.AccountStore.IsIntactDatabase));
    }
}

internal static class T
{
    public static int Passed, Failed;

    public static void Check(string what, bool ok, string? seen = null)
    {
        if (ok) Passed++; else Failed++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}{(seen is null || ok ? "" : "  -- seen: " + seen)}");
    }

    public static void Note(string what) => Console.WriteLine("INFO  " + what);

    /// <summary>One case under a time limit. A null answer from the body is a pass.</summary>
    public static void Case(string what, Func<string?> body, int seconds = 10)
    {
        string? seen = "did not finish";
        var clock = Stopwatch.StartNew();
        var t = new Thread(() =>
        {
            try { seen = body(); }
            catch (Exception ex) { seen = "threw " + ex.GetType().FullName + " at " + ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim(); }
        }) { IsBackground = true };
        t.Start();
        if (!t.Join(TimeSpan.FromSeconds(seconds))) seen = $"still running after {seconds} s";
        Check(what, seen is null, $"{seen} ({clock.ElapsedMilliseconds} ms)");
    }

    public static string? Throws<TEx>(Action a) where TEx : Exception
    {
        try { a(); return "nothing was thrown"; }
        catch (TEx) { return null; }
        catch (Exception ex) { return "threw " + ex.GetType().Name; }
    }

    /// <summary>Looks for each marker as UTF-8 and UTF-16 bytes. Returns file names, never the marker.</summary>
    public static List<string> FilesHolding(IEnumerable<string> files, IEnumerable<string> markers)
    {
        var needles = markers.SelectMany(m => new[] { Encoding.UTF8.GetBytes(m), Encoding.Unicode.GetBytes(m) }).ToArray();
        var hits = new List<string>();
        foreach (var f in files.Where(File.Exists))
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var b = new byte[s.Length];
            s.ReadExactly(b);
            if (needles.Any(n => b.AsSpan().IndexOf(n) >= 0)) hits.Add(Path.GetFileName(f));
        }
        return hits;
    }

    public static string Hash(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    public static void Hashes()
    {
        foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
            if (m.ModuleName!.Contains("sqlite3", StringComparison.OrdinalIgnoreCase)) Console.WriteLine($"USED  {m.ModuleName} {Hash(m.FileName)}");
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies().OrderBy(a => a.GetName().Name))
            if (a.GetName().Name!.StartsWith("SAV.", StringComparison.Ordinal))
                Console.WriteLine($"USED  {Path.GetFileName(a.Location)} {Hash(a.Location)}");
    }
}
