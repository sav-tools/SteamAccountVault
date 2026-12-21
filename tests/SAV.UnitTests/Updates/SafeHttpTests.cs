using System.Net;
using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

public class SafeHttpTests
{
    private const string Start = "https://github.com/example-owner/sav-test/releases/download/v1.0.3/sav-release.json";

    private static async Task<RejectionReason> Refusal(FakeGitHub gh, string url = Start)
    {
        using var signer = new TestSigner();
        using var http = new SafeHttp(signer.Trust(), gh);
        return (await Assert.ThrowsAsync<UpdateRejectedException>(() => http.GetBytesAsync(new Uri(url), 1000, "*/*", default))).Reason;
    }

    [Fact]
    public async Task A_redirect_to_an_approved_host_is_followed()
    {
        var gh = new FakeGitHub();
        gh.Routes[Start] = _ => FakeGitHub.Redirect("https://release-assets.githubusercontent.com/x?sig=1");
        gh.Routes["https://release-assets.githubusercontent.com/x?sig=1"] = _ => FakeGitHub.Text("ok");
        using var signer = new TestSigner();
        using var http = new SafeHttp(signer.Trust(), gh);
        Assert.Equal("ok"u8.ToArray(), await http.GetBytesAsync(new Uri(Start), 1000, "*/*", default));
    }

    [Theory]
    [InlineData("https://evil.example/payload")]
    [InlineData("http://release-assets.githubusercontent.com/x")]              // downgrade to http
    [InlineData("https://release-assets.githubusercontent.com:8443/x")]        // other port
    [InlineData("https://user:pw@release-assets.githubusercontent.com/x")]     // credentials in URL
    [InlineData("https://release-assets.githubusercontent.com.evil.example/x")]
    [InlineData("file:///C:/Windows/notepad.exe")]
    public async Task A_redirect_anywhere_else_is_refused(string to)
    {
        var gh = new FakeGitHub();
        gh.Routes[Start] = _ => FakeGitHub.Redirect(to);
        Assert.Equal(RejectionReason.UnsafeRedirect, await Refusal(gh));
        Assert.Single(gh.Requested);   // the bad destination was never contacted
    }

    [Fact]
    public async Task A_redirect_with_no_location_is_refused()
    {
        var gh = new FakeGitHub();
        gh.Routes[Start] = _ => new HttpResponseMessage(HttpStatusCode.Found);
        Assert.Equal(RejectionReason.UnsafeRedirect, await Refusal(gh));
    }

    [Fact]
    public async Task A_redirect_loop_stops_after_the_limit()
    {
        var gh = new FakeGitHub { Fallback = _ => FakeGitHub.Redirect(Start) };
        gh.Routes[Start] = _ => FakeGitHub.Redirect(Start);
        Assert.Equal(RejectionReason.TooManyRedirects, await Refusal(gh));
        Assert.Equal(SafeHttp.MaxRedirects + 1, gh.Requested.Count);
    }

    [Fact]
    public async Task A_body_over_the_cap_is_refused_even_without_a_content_length()
    {
        var gh = new FakeGitHub();
        gh.Routes[Start] = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(new byte[5000])) };
        Assert.Equal(RejectionReason.ResponseTooLarge, await Refusal(gh));
    }

    [Theory]
    [InlineData(999)]
    [InlineData(1001)]
    public async Task A_download_of_the_wrong_length_is_refused(int actual)
    {
        var gh = new FakeGitHub();
        gh.Routes[Start] = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(new byte[actual])) };
        using var signer = new TestSigner();
        using var http = new SafeHttp(signer.Trust(), gh);
        using var sink = new MemoryStream();
        var ex = await Assert.ThrowsAsync<UpdateRejectedException>(() => http.DownloadAsync(new Uri(Start), 1000, sink, null, default));
        Assert.Equal(RejectionReason.LengthMismatch, ex.Reason);
        Assert.True(sink.Length <= 1000);   // never wrote past the signed length
    }

    [Fact]
    public async Task A_download_that_stops_sending_times_out()
    {
        var gh = new FakeGitHub();
        gh.Routes[Start] = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) };
        using var signer = new TestSigner();
        using var http = new SafeHttp(signer.Trust(), gh) { Stall = TimeSpan.FromMilliseconds(200) };
        await Assert.ThrowsAsync<TimeoutException>(() => http.DownloadAsync(new Uri(Start), 1000, new MemoryStream(), null, default));
    }

    [Fact]
    public void The_production_handler_does_not_follow_redirects_on_its_own()
    {
        // Every hop must pass IsApproved. A handler that followed redirects
        // itself would make that check see only the first URL.
        using var signer = new TestSigner();
        using var http = new SafeHttp(signer.Trust());
        var client = typeof(SafeHttp).GetField("_client", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(http)!;
        var handler = (SocketsHttpHandler)typeof(HttpMessageInvoker)
            .GetField("_handler", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(client)!;
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
    }

    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
