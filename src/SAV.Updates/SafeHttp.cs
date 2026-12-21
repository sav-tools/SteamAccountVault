using System.Net;
using System.Net.Http.Headers;

namespace SAV.Updates;

/// <summary>
/// The only way the updater touches the network.
///
/// <list type="bullet">
/// <item>Redirects are followed by hand, never by the handler: every hop must
/// be https, port 443, on <see cref="UpdateTrust.ApprovedHosts"/>, with at most
/// <see cref="MaxRedirects"/> hops. A redirect anywhere else fails closed.</item>
/// <item>Bodies are capped while being read, not by trusting Content-Length.</item>
/// <item>No cookies, no credentials, no token, and a fixed User-Agent that
/// names the product and nothing about the machine or the user.</item>
/// <item>Metadata requests time out after <see cref="MetadataTimeout"/>; a
/// download fails if no byte arrives for <see cref="StallTimeout"/>.</item>
/// </list>
/// </summary>
public sealed class SafeHttp : IDisposable
{
    public const int MaxRedirects = 5;
    public static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    public const string UserAgent = "SteamAccountVault-Updater/1";

    private readonly HttpClient _client;
    private readonly UpdateTrust _trust;

    /// <summary>Tests shorten this; production uses <see cref="StallTimeout"/>.</summary>
    internal TimeSpan Stall { get; init; } = StallTimeout;

    public SafeHttp(UpdateTrust trust, HttpMessageHandler? handler = null)
    {
        _trust = trust;
        handler ??= new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Is this URI one the updater may contact at all?</summary>
    public bool IsApproved(Uri uri) =>
        uri.IsAbsoluteUri &&
        uri.Scheme == Uri.UriSchemeHttps &&
        uri.Port == 443 &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        _trust.ApprovedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads a small body whole, refusing anything over <paramref name="maxBytes"/>.</summary>
    public async Task<byte[]> GetBytesAsync(Uri uri, int maxBytes, string accept, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(MetadataTimeout);

        using var response = await SendFollowingAsync(uri, accept, timeout.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is > 0 and var declared && declared > maxBytes)
            throw new UpdateRejectedException(RejectionReason.ResponseTooLarge);

        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await body.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes) throw new UpdateRejectedException(RejectionReason.ResponseTooLarge);
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// Streams a body into <paramref name="sink"/>, stopping with
    /// <see cref="RejectionReason.LengthMismatch"/> the moment it exceeds
    /// <paramref name="expectedLength"/>. Reports progress in bytes.
    /// </summary>
    public async Task DownloadAsync(Uri uri, long expectedLength, Stream sink,
        IProgress<long>? progress, CancellationToken ct)
    {
        using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
        first.CancelAfter(MetadataTimeout);
        using var response = await SendFollowingAsync(uri, "application/octet-stream", first.Token).ConfigureAwait(false);

        if (response.Content.Headers.ContentLength is { } declared && declared != expectedLength)
            throw new UpdateRejectedException(RejectionReason.LengthMismatch);

        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var chunk = new byte[64 * 1024];
        long total = 0;
        while (true)
        {
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stall.CancelAfter(Stall);
            int read;
            try
            {
                read = await body.ReadAsync(chunk, stall.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("The download stopped receiving data.");
            }

            if (read == 0) break;
            total += read;
            if (total > expectedLength) throw new UpdateRejectedException(RejectionReason.LengthMismatch);
            await sink.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
            progress?.Report(total);
        }

        if (total != expectedLength) throw new UpdateRejectedException(RejectionReason.LengthMismatch);
    }

    private async Task<HttpResponseMessage> SendFollowingAsync(Uri uri, string accept, CancellationToken ct)
    {
        var current = uri;
        for (var hop = 0; ; hop++)
        {
            if (!IsApproved(current)) throw new UpdateRejectedException(RejectionReason.UnsafeRedirect);

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));

            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            var code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null) throw new UpdateRejectedException(RejectionReason.UnsafeRedirect);
                if (hop + 1 > MaxRedirects) throw new UpdateRejectedException(RejectionReason.TooManyRedirects);
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var status = response.StatusCode;
                response.Dispose();
                throw new HttpRequestException("The release server answered " + (int)status + ".", null, status);
            }

            return response;
        }
    }

    public void Dispose() => _client.Dispose();
}
