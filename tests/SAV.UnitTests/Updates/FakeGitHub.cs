using System.Net;
using System.Security.Cryptography;
using System.Text;
using SAV.Updates;

namespace SAV.UnitTests.Updates;

/// <summary>
/// An in-process stand-in for GitHub: a message handler that answers the
/// exact URLs SAV builds. Synthetic owner, repository and keys only; no
/// network, no certificate or trust-store involvement.
/// </summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    public const string Owner = "example-owner";
    public const string Repo = "sav-test";

    public readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> Routes = new(StringComparer.Ordinal);
    public readonly List<Uri> Requested = [];
    public Func<HttpRequestMessage, HttpResponseMessage>? Fallback;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requested.Add(request.RequestUri!);
        if (Routes.TryGetValue(request.RequestUri!.AbsoluteUri, out var route)) return Task.FromResult(route(request));
        if (Fallback is not null) return Task.FromResult(Fallback(request));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public static string Api => $"https://api.github.com/repos/{Owner}/{Repo}/releases?per_page=100";
    public static string Asset(string tag, string name) => $"https://github.com/{Owner}/{Repo}/releases/download/{tag}/{name}";

    public static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
    public static HttpResponseMessage Text(string body) => Bytes(Encoding.UTF8.GetBytes(body));
    public static HttpResponseMessage Redirect(string to, HttpStatusCode code = HttpStatusCode.Found)
    {
        var r = new HttpResponseMessage(code);
        r.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
        return r;
    }

    /// <summary>A releases API listing: (tag, draft, prerelease).</summary>
    public static string Listing(params (string Tag, bool Draft, bool Pre)[] releases) =>
        "[" + string.Join(",", releases.Select(r =>
            $$"""{"tag_name":"{{r.Tag}}","draft":{{(r.Draft ? "true" : "false")}},"prerelease":{{(r.Pre ? "true" : "false")}},"html_url":"https://evil.example/{{r.Tag}}","assets":[{"name":"x","browser_download_url":"https://evil.example/x"}]}""")) + "]";
}

/// <summary>A throwaway signing key and the trust that pins it. Never written to disk.</summary>
internal sealed class TestSigner : IDisposable
{
    public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public PinnedKey Pinned { get; }

    public TestSigner()
    {
        var spki = Key.ExportSubjectPublicKeyInfo();
        Pinned = new PinnedKey(ManifestSignature.KeyIdOf(spki), spki);
    }

    public UpdateTrust Trust(params PinnedKey[] extra) => new()
    {
        Owner = FakeGitHub.Owner,
        Repository = FakeGitHub.Repo,
        Keys = [Pinned, .. extra],
    };

    public byte[] Sign(byte[] manifest) => Encoding.ASCII.GetBytes(ManifestSignature.Sign(manifest, Key));

    public void Dispose() => Key.Dispose();
}

/// <summary>Builds manifests for tests; every field overridable.</summary>
internal sealed record ManifestSpec
{
    public string Format { get; init; } = "sav-release/1";
    public string ProductId { get; init; } = "SteamAccountVault";
    public string Version { get; init; } = "1.0.3";
    public string? ReleaseId { get; init; }
    public string Channel { get; init; } = "stable";
    public string Architecture { get; init; } = "win-x64";
    public string Published { get; init; } = "2026-12-19T12:00:00Z";
    public byte[] Installer { get; init; } = Payload(1);
    public string? InstallerName { get; init; }
    public long? InstallerLength { get; init; }
    public string? InstallerSha { get; init; }
    public string ExtraTopLevel { get; init; } = "";
    public bool IncludePortable { get; init; } = true;
    public byte[] Portable { get; init; } = Payload(2);

    public static byte[] Payload(byte seed)
    {
        var b = new byte[50_000];
        for (var i = 0; i < b.Length; i++) b[i] = (byte)(i * 31 + seed);
        return b;
    }

    public static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    public byte[] Build()
    {
        var installer = $$"""{"type":"installer","fileName":"{{System.Text.Json.JsonEncodedText.Encode(InstallerName ?? $"SAV_v{Version}_Setup.exe")}}","length":{{InstallerLength ?? Installer.Length}},"sha256":"{{InstallerSha ?? Sha(Installer)}}"}""";
        var portable = $$""",{"type":"portable","fileName":"SAV_v{{Version}}_Portable_win-x64.zip","length":{{Portable.Length}},"sha256":"{{Sha(Portable)}}"}""";
        var json = $$"""
            {"format":"{{Format}}","productId":"{{ProductId}}","releaseId":"{{ReleaseId ?? "v" + Version}}","version":"{{Version}}","channel":"{{Channel}}","architecture":"{{Architecture}}","published":"{{Published}}","notes":{"en":"Synthetic release notes.","ar":"ملاحظات إصدار تجريبية."},"packages":[{{installer}}{{(IncludePortable ? portable : "")}}]{{ExtraTopLevel}}}
            """;
        return Encoding.UTF8.GetBytes(json.Trim());
    }
}

/// <summary>A temporary data root that stands in for %LOCALAPPDATA%\SteamAccountVault.</summary>
internal sealed class TempRoot : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sav-upd-" + Guid.NewGuid().ToString("N"));
    public TempRoot() => Directory.CreateDirectory(Path);
    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Wires the real source, HTTP layer, staging and service over a FakeGitHub.</summary>
internal sealed class Rig : IDisposable
{
    public FakeGitHub GitHub { get; } = new();
    public TestSigner Signer { get; } = new();
    public TempRoot Root { get; } = new();
    public UpdateTrust Trust { get; }
    public SafeHttp Http { get; }
    public GitHubReleaseSource Source { get; }
    public UpdateStaging Staging { get; }
    public UpdateService Service { get; }

    public Rig(UpdateTrust? trust = null, TimeSpan? stall = null)
    {
        Trust = trust ?? Signer.Trust();
        Http = new SafeHttp(Trust, GitHub) { Stall = stall ?? SafeHttp.StallTimeout };
        Source = new GitHubReleaseSource(Trust, Http);
        Staging = new UpdateStaging(Root.Path);
        Service = new UpdateService(Trust, Source, Staging);
    }

    /// <summary>Publishes a release: listing, manifest, signature and both packages.</summary>
    public ManifestSpec Publish(ManifestSpec? spec = null, byte[]? signature = null, string? listedTag = null)
    {
        spec ??= new ManifestSpec();
        var tag = listedTag ?? "v" + spec.Version;
        var manifest = spec.Build();
        GitHub.Routes[FakeGitHub.Api] = _ => FakeGitHub.Text(FakeGitHub.Listing((tag, false, false)));
        GitHub.Routes[FakeGitHub.Asset(tag, "sav-release.json")] = _ => FakeGitHub.Bytes(manifest);
        GitHub.Routes[FakeGitHub.Asset(tag, "sav-release.json.sig")] = _ => FakeGitHub.Bytes(signature ?? Signer.Sign(manifest));
        GitHub.Routes[FakeGitHub.Asset(tag, $"SAV_v{spec.Version}_Setup.exe")] = _ => FakeGitHub.Bytes(spec.Installer);
        GitHub.Routes[FakeGitHub.Asset(tag, $"SAV_v{spec.Version}_Portable_win-x64.zip")] = _ => FakeGitHub.Bytes(spec.Portable);
        return spec;
    }

    public void Dispose()
    {
        Http.Dispose();
        Signer.Dispose();
        Root.Dispose();
    }
}
