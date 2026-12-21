using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using SAV.Updates;

// sav-release-signer: makes, signs and checks SAV release manifests.
//
//   keygen   --out <file.p8>                 new P-256 key, passphrase-encrypted PKCS#8
//   pubkey   --key <file.p8> [--allow-test-key]   prints the public half to pin in SAV
//   manifest --version X.Y.Z --dir <release dir> --notes-en <f> --notes-ar <f> [--published <utc>]
//   sign     --key <file.p8> --manifest <sav-release.json> [--allow-test-key]
//   verify   --manifest <f> --sig <f> --pubkey <base64 SPKI> [--dir <release dir>]
//   test-trust --key <file.p8> --releases <folder> --out <TestIdentityTrust.cs>   (isolated E2E only)
//
// The private key never leaves its file except as an in-memory ECDsa object:
// it is never printed, logged or written anywhere else. The tool refuses to
// write a key inside a git working tree, writes it readable by the current
// user only, and accepts an unencrypted key only when it is a marked test key
// AND the command says --allow-test-key. The passphrase comes from the console
// only: there is no environment variable or file for it.
return Run(args);

static int Run(string[] args)
{
    if (args.Length == 0) return Usage();
    var a = Args.Parse(args.Skip(1));
    try
    {
        return args[0] switch
        {
            "keygen" => KeyGen(a.Req("out"), a.Has("insecure-test-key")),
            "pubkey" => PubKey(a.Req("key"), a.Has("allow-test-key")),
            "manifest" => MakeManifest(a.Req("version"), a.Req("dir"), a.Req("notes-en"), a.Req("notes-ar"), a.Opt("published")),
            "sign" => Sign(a.Req("key"), a.Req("manifest"), a.Has("allow-test-key")),
            "verify" => Verify(a.Req("manifest"), a.Req("sig"), a.Req("pubkey"), a.Opt("dir")),
            "test-trust" => TestTrust(a.Req("key"), a.Req("releases"), a.Req("out")),
            _ => Usage(),
        };
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or CryptographicException
                                   or UpdateRejectedException or UnauthorizedAccessException or InvalidOperationException)
    {
        Console.Error.WriteLine("error: " + (ex is UpdateRejectedException r ? "rejected: " + r.Reason : ex.Message));
        return 1;
    }
}

static int Usage()
{
    Console.Error.WriteLine("usage: sav-release-signer keygen|pubkey|manifest|sign|verify|test-trust ... (see docs/RELEASE_SIGNING.md)");
    return 2;
}

static int KeyGen(string outPath, bool insecureTestKey)
{
    outPath = Path.GetFullPath(outPath);
    RefuseInsideRepository(outPath);
    if (File.Exists(outPath)) throw new IOException($"{outPath} already exists; refusing to overwrite a key.");

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    string pem;
    if (insecureTestKey)
    {
        // Throwaway keys for the isolated end-to-end test only. A test key is
        // never pinned by a release build (ShippedTrust is compiled without it).
        pem = TestKeyMarker + "\n" + key.ExportPkcs8PrivateKeyPem();
    }
    else
    {
        var pass = ReadPassphrase("New passphrase (12+ characters): ");
        if (pass.Length < 12) throw new ArgumentException("passphrase too short");
        if (ReadPassphrase("Repeat passphrase: ") != pass) throw new ArgumentException("passphrases differ");
        pem = key.ExportEncryptedPkcs8PrivateKeyPem(pass.AsSpan(),
            new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
    }

    // Created with an explicit, protected ACL (current user only), not the
    // folder's inherited one, so the key is never readable by others even
    // for the moment before a later chmod-like step.
    var me = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("no current user SID");
    var acl = new FileSecurity();
    acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
    acl.SetOwner(me);
    acl.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
    using (var f = new FileInfo(outPath).Create(FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.ReadData,
               FileShare.None, 4096, FileOptions.None, acl))
    using (var w = new StreamWriter(f, new UTF8Encoding(false)))
        w.Write(pem);

    Console.WriteLine($"key written: {outPath}");
    PrintPublic(key, isTestKey: insecureTestKey);
    return 0;
}

static int PubKey(string keyPath, bool allowTestKey)
{
    using var key = LoadKey(keyPath, allowTestKey, out var isTestKey);
    PrintPublic(key, isTestKey);
    return 0;
}

static void PrintPublic(ECDsa key, bool isTestKey)
{
    var spki = key.ExportSubjectPublicKeyInfo();
    var id = ManifestSignature.KeyIdOf(spki);
    Console.WriteLine($"key id : {id}");
    Console.WriteLine($"public : {Convert.ToBase64String(spki)}");
    if (isTestKey)
    {
        Console.WriteLine("TEST KEY: never pin this in ShippedTrust.cs.");
        return;
    }
    Console.WriteLine("pin in src/SAV.Updates/ShippedTrust.cs:");
    Console.WriteLine($"    new PinnedKey(\"{id}\", Convert.FromBase64String(\"{Convert.ToBase64String(spki)}\")),");
}

static int MakeManifest(string versionText, string dir, string notesEn, string notesAr, string? published)
{
    var version = ReleaseVersion.Parse(versionText);
    if (version.ToString() != versionText) throw new ArgumentException("give the version exactly as X.Y.Z");
    var when = published is null ? DateTimeOffset.UtcNow : DateTimeOffset.Parse(published, System.Globalization.CultureInfo.InvariantCulture);
    when = new DateTimeOffset(when.UtcDateTime.Ticks - when.UtcDateTime.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    using var ms = new MemoryStream();
    using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
    {
        w.WriteStartObject();
        w.WriteString("format", "sav-release/1");
        w.WriteString("productId", UpdateTrust.ProductId);
        w.WriteString("releaseId", "v" + version);
        w.WriteString("version", version.ToString());
        w.WriteString("channel", UpdateTrust.Channel);
        w.WriteString("architecture", UpdateTrust.Architecture);
        w.WriteString("published", when.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
        w.WriteStartObject("notes");
        w.WriteString("en", File.ReadAllText(notesEn).Trim());
        w.WriteString("ar", File.ReadAllText(notesAr).Trim());
        w.WriteEndObject();
        w.WriteStartArray("packages");
        foreach (var type in new[] { PackageType.Installer, PackageType.Portable })
        {
            var name = ReleaseManifest.ExpectedFileName(type, version);
            var path = Path.Combine(dir, name);
            if (!File.Exists(path)) { Console.WriteLine($"  (no {name}; not listed)"); continue; }
            using var s = File.OpenRead(path);
            var sha = Convert.ToHexStringLower(SHA256.HashData(s));
            w.WriteStartObject();
            w.WriteString("type", type == PackageType.Installer ? "installer" : "portable");
            w.WriteString("fileName", name);
            w.WriteNumber("length", new FileInfo(path).Length);
            w.WriteString("sha256", sha);
            w.WriteEndObject();
            Console.WriteLine($"  {name}  {new FileInfo(path).Length} bytes  {sha}");
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    var bytes = ms.ToArray();
    ReleaseManifest.Parse(bytes);   // the app's own parser must accept it, or nothing is written
    var outPath = Path.Combine(dir, GitHubReleaseSource.ManifestFile);
    File.WriteAllBytes(outPath, bytes);
    Console.WriteLine($"manifest written: {outPath}");
    return 0;
}

static int Sign(string keyPath, string manifestPath, bool allowTestKey)
{
    var manifest = File.ReadAllBytes(manifestPath);
    ReleaseManifest.Parse(manifest);
    using var key = LoadKey(keyPath, allowTestKey, out var isTestKey);
    if (isTestKey) Console.Error.WriteLine("warning: signing with a TEST key; no release build trusts it.");
    var line = ManifestSignature.Sign(manifest, key);

    // Verify with the public half before writing, exactly as SAV will.
    var spki = key.ExportSubjectPublicKeyInfo();
    var trust = new UpdateTrust { Owner = "check", Repository = "check", Keys = [new PinnedKey(ManifestSignature.KeyIdOf(spki), spki)] };
    ManifestSignature.Verify(manifest, Encoding.ASCII.GetBytes(line), trust);

    var sigPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!, GitHubReleaseSource.SignatureFile);
    File.WriteAllText(sigPath, line, new UTF8Encoding(false));
    Console.WriteLine($"signature written: {sigPath}");
    Console.WriteLine($"key id: {ManifestSignature.KeyIdOf(spki)}");
    return 0;
}

static int Verify(string manifestPath, string sigPath, string pubkey, string? dir)
{
    var spki = Convert.FromBase64String(pubkey);
    var trust = new UpdateTrust { Owner = "check", Repository = "check", Keys = [new PinnedKey(ManifestSignature.KeyIdOf(spki), spki)] };
    var manifestBytes = File.ReadAllBytes(manifestPath);
    var key = ManifestSignature.Verify(manifestBytes, File.ReadAllBytes(sigPath), trust);
    var m = ReleaseManifest.Parse(manifestBytes);
    Console.WriteLine($"signature OK (key {key.KeyId}); version {m.Version}, {m.Packages.Count} package(s)");
    var bad = 0;
    if (dir is not null)
    {
        foreach (var p in m.Packages)
        {
            var path = Path.Combine(dir, p.FileName);
            if (!File.Exists(path)) { Console.WriteLine($"  MISSING {p.FileName}"); bad++; continue; }
            using var s = File.OpenRead(path);
            var ok = s.Length == p.Length && Convert.ToHexStringLower(SHA256.HashData(s)) == p.Sha256;
            Console.WriteLine($"  {(ok ? "OK      " : "MISMATCH")} {p.FileName}");
            if (!ok) bad++;
        }
    }
    return bad == 0 ? 0 : 1;
}

static int TestTrust(string keyPath, string releases, string outPath)
{
    using var key = LoadKey(keyPath, allowTestKey: true, out var isTestKey);
    if (!isTestKey) throw new ArgumentException("test-trust takes only a key made with --insecure-test-key");
    var spki = key.ExportSubjectPublicKeyInfo();
    var src = $$"""
        // GENERATED by sav-release-signer test-trust for an ISOLATED end-to-end
        // update test. Compiled only with SavTestIdentity=true. Never commit.
        namespace SAV.Updates;

        internal static class TestIdentityTrust
        {
            public static UpdateTrust Trust { get; } = new()
            {
                Owner = "update-test",
                Repository = "local-folder",
                Keys = [new PinnedKey("{{ManifestSignature.KeyIdOf(spki)}}", System.Convert.FromBase64String("{{Convert.ToBase64String(spki)}}"))],
            };

            public const string ReleaseFolder = @"{{Path.GetFullPath(releases).Replace("\"", "\"\"")}}";
        }
        """;
    var full = Path.GetFullPath(outPath);
    RefuseInsideRepository(full);
    File.WriteAllText(full, src, new UTF8Encoding(false));
    Console.WriteLine($"test trust written: {full}");
    return 0;
}

static ECDsa LoadKey(string path, bool allowTestKey, out bool isTestKey)
{
    var pem = File.ReadAllText(path);
    var key = ECDsa.Create();
    isTestKey = false;
    if (pem.Contains("ENCRYPTED PRIVATE KEY", StringComparison.Ordinal))
        key.ImportFromEncryptedPem(pem, ReadPassphrase("Key passphrase: "));
    else
    {
        // An unencrypted key is only ever a marked throwaway test key, and is
        // used only when the command asks for that explicitly.
        if (!pem.StartsWith(TestKeyMarker, StringComparison.Ordinal))
            throw new CryptographicException("refusing an unencrypted key that is not a marked test key");
        if (!allowTestKey)
            throw new CryptographicException("this is a TEST key; pass --allow-test-key if that is intended");
        isTestKey = true;
        key.ImportFromPem(pem);
    }
    if (key.KeySize != 256) throw new CryptographicException("not a P-256 key");
    return key;
}

static string ReadPassphrase(string prompt)
{
    if (Console.IsInputRedirected) throw new InvalidOperationException("a passphrase is needed and there is no console to ask on");
    Console.Write(prompt);
    var sb = new StringBuilder();
    while (true)
    {
        var k = Console.ReadKey(intercept: true);
        if (k.Key == ConsoleKey.Enter) break;
        if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
        sb.Append(k.KeyChar);
    }
    Console.WriteLine();
    return sb.ToString();
}

static void RefuseInsideRepository(string fullPath)
{
    for (var d = Path.GetDirectoryName(fullPath); d is not null; d = Path.GetDirectoryName(d))
        if (Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git")))
            throw new IOException($"refusing to write key material inside a git working tree ({d})");
}

internal static partial class Program
{
    internal const string TestKeyMarker = "# INSECURE TEST KEY - NEVER USE FOR A RELEASE";
}

internal sealed class Args
{
    private readonly Dictionary<string, string?> _map = new(StringComparer.Ordinal);
    public static Args Parse(IEnumerable<string> raw)
    {
        var a = new Args();
        var list = raw.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            if (!list[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"unexpected '{list[i]}'");
            var name = list[i][2..];
            var value = i + 1 < list.Count && !list[i + 1].StartsWith("--", StringComparison.Ordinal) ? list[++i] : null;
            a._map[name] = value;
        }
        return a;
    }
    public bool Has(string n) => _map.ContainsKey(n);
    public string? Opt(string n) => _map.TryGetValue(n, out var v) ? v : null;
    public string Req(string n) => Opt(n) ?? throw new ArgumentException($"--{n} is required");
}
