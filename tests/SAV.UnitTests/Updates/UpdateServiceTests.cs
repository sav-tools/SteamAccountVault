using System.Net;
using SAV.Updates;
using Xunit;

namespace SAV.UnitTests.Updates;

public class UpdateServiceTests
{
    private static readonly ReleaseVersion Installed = ReleaseVersion.Parse("1.0.2");

    [Fact]
    public async Task A_newer_signed_release_is_offered()
    {
        using var rig = new Rig();
        rig.Publish();
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.Available, r.State);
        Assert.Equal("1.0.3", r.Manifest!.Version.ToString());
        Assert.Equal(new Uri("https://github.com/example-owner/sav-test/releases/tag/v1.0.3"), r.Release!.Page);
    }

    [Fact]
    public async Task The_same_version_is_up_to_date_and_its_manifest_is_never_fetched()
    {
        using var rig = new Rig();
        rig.Publish(new ManifestSpec { Version = "1.0.2" });
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.UpToDate, r.State);
        Assert.DoesNotContain(rig.GitHub.Requested, u => u.AbsoluteUri.EndsWith(".sig", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_older_release_is_never_offered()
    {
        using var rig = new Rig();
        rig.Publish(new ManifestSpec { Version = "1.0.1" });
        Assert.Equal(UpdateCheckState.UpToDate, (await rig.Service.CheckAsync(Installed, default)).State);
    }

    [Fact]
    public async Task Drafts_and_prereleases_are_ignored_and_the_highest_stable_wins_numerically()
    {
        using var rig = new Rig();
        rig.Publish(new ManifestSpec { Version = "1.0.10" });
        rig.GitHub.Routes[FakeGitHub.Api] = _ => FakeGitHub.Text(FakeGitHub.Listing(
            ("v9.0.0", true, false),       // draft
            ("v8.0.0", false, true),       // prerelease
            ("v7.0.0-beta", false, false), // prerelease by name
            ("v1.0.9", false, false),
            ("v1.0.10", false, false),
            ("release-2", false, false)));
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.Available, r.State);
        Assert.Equal("1.0.10", r.Manifest!.Version.ToString());
    }

    [Fact]
    public async Task A_manifest_for_another_version_found_under_a_newer_tag_is_refused()
    {
        // Replaying 1.0.3's genuinely signed manifest under a v1.0.5 release.
        using var rig = new Rig();
        rig.Publish(new ManifestSpec { Version = "1.0.3" }, listedTag: "v1.0.5");
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.Invalid, r.State);
        Assert.Equal(RejectionReason.ReleaseMismatch, r.Rejection);
    }

    [Fact]
    public async Task A_release_older_than_one_already_accepted_is_stale()
    {
        using var rig = new Rig();
        rig.Publish(new ManifestSpec { Version = "1.0.5" });
        Assert.Equal(UpdateCheckState.Available, (await rig.Service.CheckAsync(Installed, default)).State);

        // The server now serves an older, still validly signed release as "latest".
        rig.Publish(new ManifestSpec { Version = "1.0.4" });
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.Invalid, r.State);
        Assert.Equal(RejectionReason.StaleRelease, r.Rejection);
    }

    [Fact]
    public async Task A_bad_signature_makes_the_release_invalid_and_offers_nothing()
    {
        using var rig = new Rig();
        using var stranger = new TestSigner();
        var spec = new ManifestSpec();
        rig.Publish(spec, signature: stranger.Sign(spec.Build()));
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.Invalid, r.State);
        Assert.Equal(RejectionReason.UnknownKey, r.Rejection);
        Assert.Null(r.Manifest);
    }

    [Fact]
    public async Task A_missing_signature_file_makes_the_release_invalid()
    {
        using var rig = new Rig();
        rig.Publish(signature: []);
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.Invalid, r.State);
        Assert.Equal(RejectionReason.SignatureMissing, r.Rejection);
    }

    [Fact]
    public async Task Without_a_pinned_key_a_newer_release_is_link_only_and_no_asset_is_fetched()
    {
        using var signer = new TestSigner();
        using var rig = new Rig(new UpdateTrust { Owner = FakeGitHub.Owner, Repository = FakeGitHub.Repo });
        rig.Publish();
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.LinkOnly, r.State);
        Assert.Equal(new Uri("https://github.com/example-owner/sav-test/releases/tag/v1.0.3"), r.Release!.Page);
        Assert.All(rig.GitHub.Requested, u => Assert.Equal("api.github.com", u.Host));
    }

    [Fact]
    public async Task Without_a_repository_nothing_is_requested_at_all()
    {
        using var rig = new Rig(new UpdateTrust());
        Assert.Equal(UpdateCheckState.NotConfigured, (await rig.Service.CheckAsync(Installed, default)).State);
        Assert.Empty(rig.GitHub.Requested);
    }

    [Fact]
    public async Task No_connection_is_reported_as_offline()
    {
        using var rig = new Rig();
        rig.GitHub.Fallback = _ => throw new HttpRequestException("no route", new System.Net.Sockets.SocketException(10051));
        Assert.Equal(UpdateCheckState.Offline, (await rig.Service.CheckAsync(Installed, default)).State);
    }

    [Fact]
    public async Task An_http_error_is_an_error_not_offline_and_not_up_to_date()
    {
        using var rig = new Rig();
        rig.GitHub.Routes[FakeGitHub.Api] = _ => new HttpResponseMessage(HttpStatusCode.Forbidden);   // rate limit
        Assert.Equal(UpdateCheckState.Error, (await rig.Service.CheckAsync(Installed, default)).State);
    }

    [Fact]
    public async Task A_check_the_user_cancels_is_cancelled_not_offline()
    {
        using var rig = new Rig();
        rig.Publish();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Service.CheckAsync(Installed, cts.Token));
    }

    [Fact]
    public async Task Asset_urls_are_built_from_the_pinned_repository_not_taken_from_the_response()
    {
        using var rig = new Rig();
        rig.Publish();
        await rig.Service.CheckAsync(Installed, default);
        Assert.DoesNotContain(rig.GitHub.Requested, u => u.Host.Contains("evil", StringComparison.Ordinal));
        Assert.Contains(rig.GitHub.Requested, u => u.AbsoluteUri == FakeGitHub.Asset("v1.0.3", "sav-release.json"));
    }

    [Fact]
    public async Task Update_requests_carry_no_token_cookie_or_machine_detail()
    {
        using var rig = new Rig();
        var headers = new List<string>();
        rig.Publish();
        var inner = rig.GitHub.Routes[FakeGitHub.Api];
        rig.GitHub.Routes[FakeGitHub.Api] = req =>
        {
            headers.AddRange(req.Headers.Select(h => h.Key + ": " + string.Join(",", h.Value)));
            return inner(req);
        };
        await rig.Service.CheckAsync(Installed, default);
        Assert.DoesNotContain(headers, h => h.StartsWith("Authorization", StringComparison.OrdinalIgnoreCase) || h.StartsWith("Cookie", StringComparison.OrdinalIgnoreCase));
        var ua = Assert.Single(headers, h => h.StartsWith("User-Agent", StringComparison.Ordinal));
        Assert.Equal("User-Agent: " + SafeHttp.UserAgent, ua);
        Assert.DoesNotContain(Environment.UserName, string.Join("\n", headers), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, string.Join("\n", headers), StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------- "the highest version ever accepted" (F7)

    private static string StateFile(Rig rig) => Path.Combine(rig.Staging.Directory, UpdateState.FileName);

    [Fact]
    public async Task A_release_whose_acceptance_cannot_be_recorded_is_not_offered()
    {
        // Otherwise the highest-seen rule is lost silently, and a server could
        // later present an older signed release as the latest.
        using var rig = new Rig();
        rig.Staging.Prepare();
        // Blocks the WRITE only: there is no record yet, and the read says so.
        Directory.CreateDirectory(StateFile(rig) + ".tmp");
        UpdateState.Load(rig.Staging.Directory, out var read);
        Assert.Equal(UpdateStateRead.FirstRun, read);
        rig.Publish(new ManifestSpec { Version = "1.0.5" });

        var r = await rig.Service.CheckAsync(Installed, default);

        Assert.Equal(UpdateCheckState.Invalid, r.State);
        Assert.Null(r.Manifest);
    }

    [Fact]
    public async Task A_state_file_that_cannot_be_read_is_not_taken_for_a_first_run()
    {
        using var rig = new Rig();
        rig.Publish(new ManifestSpec { Version = "1.0.5" });
        Assert.Equal(UpdateCheckState.Available, (await rig.Service.CheckAsync(Installed, default)).State);

        rig.Publish(new ManifestSpec { Version = "1.0.4" });
        using (new FileStream(StateFile(rig), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = await rig.Service.CheckAsync(Installed, default);
            Assert.Equal(UpdateCheckState.Invalid, r.State);
            Assert.Null(r.Manifest);
        }

        // Readable again: the record is intact and still does its job.
        Assert.Equal(RejectionReason.StaleRelease, (await rig.Service.CheckAsync(Installed, default)).Rejection);
    }

    [Fact]
    public async Task The_highest_seen_version_survives_a_restart()
    {
        using var rig = new Rig();
        rig.Publish(new ManifestSpec { Version = "1.0.5" });
        await rig.Service.CheckAsync(Installed, default);

        rig.Publish(new ManifestSpec { Version = "1.0.4" });
        var restarted = new UpdateService(rig.Trust, rig.Source, new UpdateStaging(rig.Root.Path));
        Assert.Equal(RejectionReason.StaleRelease, (await restarted.CheckAsync(Installed, default)).Rejection);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("{\"HighestSeenVersion\":\"not a version\"}")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"LastCheckUtc\":null}")]
    [InlineData("{\"HighestSeenVersion\":\"1.0.5\",\"HistoryLost\":false}")]
    [InlineData("{\"LastCheckUtc\":null,\"HistoryLost\":false}")]
    [InlineData("{\"LastCheckUtc\":null,\"HighestSeenVersion\":\"1.0.5\"}")]
    public async Task A_damaged_record_is_replaced_and_the_loss_is_reported(string damage)
    {
        // Refusing for ever would block every future update over one bad file,
        // so it starts again from the running version -- and says so.
        using var rig = new Rig();
        rig.Staging.Prepare();
        File.WriteAllText(StateFile(rig), damage);

        // A check that finds nothing new must not quietly tidy it away.
        rig.Publish(new ManifestSpec { Version = Installed.ToString() });
        for (var i = 0; i < 2; i++)
        {
            var none = await rig.Service.CheckAsync(Installed, default);
            Assert.Equal(UpdateCheckState.UpToDate, none.State);
            Assert.True(none.HistoryLost);
        }

        rig.Publish(new ManifestSpec { Version = "1.0.5" });
        var r = await rig.Service.CheckAsync(Installed, default);
        Assert.Equal(UpdateCheckState.Available, r.State);
        Assert.True(r.HistoryLost);

        // From here the rule holds again, and there is nothing left to report.
        Assert.False((await rig.Service.CheckAsync(Installed, default)).HistoryLost);
        rig.Publish(new ManifestSpec { Version = "1.0.4" });
        Assert.Equal(RejectionReason.StaleRelease, (await rig.Service.CheckAsync(Installed, default)).Rejection);
    }

    [Fact]
    public async Task A_first_run_reports_no_lost_history()
    {
        using var rig = new Rig();
        rig.Publish(new ManifestSpec { Version = "1.0.5" });
        Assert.False((await rig.Service.CheckAsync(Installed, default)).HistoryLost);
    }

    [Fact]
    public async Task A_record_that_can_be_replaced_but_not_read_is_left_alone()
    {
        // The dangerous half of "could not read it": the write would succeed,
        // and take the highest version ever accepted with it.
        using var rig = new Rig();
        rig.Publish(new ManifestSpec { Version = "1.0.5" });
        await rig.Service.CheckAsync(Installed, default);

        var file = new FileInfo(StateFile(rig));
        var before = File.ReadAllText(file.FullName);
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(me,
            System.Security.AccessControl.FileSystemRights.ReadData, System.Security.AccessControl.AccessControlType.Deny);
        var acl = file.GetAccessControl();
        acl.AddAccessRule(deny);
        file.SetAccessControl(acl);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(file.FullName));   // the control

            rig.Publish(new ManifestSpec { Version = "1.0.4" });
            Assert.Equal(RejectionReason.HistoryUnavailable, (await rig.Service.CheckAsync(Installed, default)).Rejection);
            rig.Publish(new ManifestSpec { Version = Installed.ToString() });
            Assert.Equal(UpdateCheckState.UpToDate, (await rig.Service.CheckAsync(Installed, default)).State);
        }
        finally
        {
            if (File.Exists(file.FullName))
            {
                acl = file.GetAccessControl();
                acl.RemoveAccessRule(deny);
                file.SetAccessControl(acl);
            }
        }

        Assert.Equal(before, File.ReadAllText(file.FullName));
    }

    [Fact]
    public void A_record_that_says_no_release_was_seen_yet_is_not_damaged()
    {
        // What a check that found nothing writes on the very first day.
        using var root = new TempRoot();
        Assert.True(new UpdateState(DateTimeOffset.UtcNow, null).Save(root.Path));

        var state = UpdateState.Load(root.Path, out var read);

        Assert.Equal(UpdateStateRead.Read, read);
        Assert.Null(state.HighestSeenVersion);
        Assert.False(state.HistoryLost);
    }
}
