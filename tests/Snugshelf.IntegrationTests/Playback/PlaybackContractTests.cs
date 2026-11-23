using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Verträge aus M3 Welle 0b (Review 2026-11-23): Grenzen ans Register (B-1), Platz für Transcode (B-6), Untertitel aus
/// (H-6), Sprachliste (H-7), Aktivität mit Namen und Selbsttest (B-8) und die Testhelfer selbst (B-9).
/// </summary>
public sealed class PlaybackContractTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_limits_reach_the_registry_on_decide_and_after_patch(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var registry = host.Service<SessionRegistry>();
        var adminId = (await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", admin.AccessToken, Ct)).Content;
        var me = (await adminId.ReadFromJsonAsync<Server.Users.UserView>(PlaybackHarness.Json, Ct))!;

        var patched = await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{me.Id}", admin.AccessToken, new { maxStreams = 3 }, Ct);
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        Assert.Equal((3, (int?)null), registry.LimitsOf(me.Id));

        await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        await host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{me.Id}", admin.AccessToken, new { maxTranscodes = 1 }, Ct);
        Assert.Equal((3, (int?)1), registry.LimitsOf(me.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task No_transcode_space_rejects_remux_with_429_and_blocked_sessions_report_it(DatabaseKind kind)
    {
        var space = new SwitchableSpace();
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, services =>
        {
            TestDoubles.UseMode(PlaybackMode.Remux)(services);
            services.AddSingleton<ITranscodeSpace>(space);
        });
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);

        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        Assert.Equal(PlaybackMode.Remux, decided.Mode);
        Assert.StartsWith($"api/v1/stream/{decided.SessionId}/", decided.StreamUrl, StringComparison.Ordinal);

        host.Service<ISessionRegistry>().MarkBlocked(decided.SessionId, SessionView.BlockedByTranscodeSpace);
        var view = (await (await host.SendAsync(HttpMethod.Get, $"/api/v1/sessions/{decided.SessionId}", admin.AccessToken, Ct))
            .Content.ReadFromJsonAsync<SessionView>(PlaybackHarness.Json, Ct))!;
        Assert.Equal(SessionView.BlockedByTranscodeSpace, view.BlockedBy);

        space.HasSpace = false;
        var rejected = await PlaybackHarness.SendDecideAsync(host, admin, new { itemId = media.ItemId, deviceProfile = Profiles.Mkv }, Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal(PlaybackErrors.TranscodeSpace, await AuthHost.CodeAsync(rejected, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Subtitle_off_is_exclusive_with_a_subtitle_track(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);

        var both = await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId = media.ItemId, subtitleStreamId = media.SubtitleId, subtitleOff = true, deviceProfile = Profiles.Mkv }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        var off = await PlaybackHarness.SendDecideAsync(host, admin,
            new { itemId = media.ItemId, subtitleOff = true, uiLanguage = "de-AT", deviceProfile = Profiles.Mkv }, Ct);
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Languages_activity_names_and_selftest_answer(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);

        var languages = (await (await host.SendAsync(HttpMethod.Get, "/api/v1/playback/languages", admin.AccessToken, Ct))
            .Content.ReadFromJsonAsync<List<PlaybackLanguageView>>(PlaybackHarness.Json, Ct))!;
        Assert.Contains(new PlaybackLanguageView("ger", "de"), languages);
        Assert.Equal(languages.OrderBy(l => l.Code, StringComparer.Ordinal), languages);

        await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        var activity = (await (await host.SendAsync(HttpMethod.Get, "/api/v1/activity", admin.AccessToken, Ct))
            .Content.ReadFromJsonAsync<List<ActivityView>>(PlaybackHarness.Json, Ct))!;
        var row = Assert.Single(activity);
        Assert.Equal((PlaybackHarness.AdminName, "Film"), (row.UserName, row.ItemTitle));
        Assert.False(string.IsNullOrEmpty(row.DeviceName));
        Assert.Null(row.Encoder);

        var selftest = await host.SendAsync(HttpMethod.Post, "/api/v1/system/transcoding/selftest", admin.AccessToken, Ct);
        Assert.Equal(HttpStatusCode.OK, selftest.StatusCode);
    }

    [Fact]
    public async Task Test_media_has_the_described_streams()
    {
        var folder = Path.Combine(Path.GetTempPath(), "snugshelf-testmedia-" + Guid.NewGuid().ToString("N"));
        try
        {
            var media = await TestMedia.CreateAsync(folder, new TestMediaSpec(AudioLanguages: ["ger", "eng"], EmbeddedSubtitleLanguage: "eng",
                ExternalSubtitleLanguage: "ger"), Ct);
            var probe = await FfmpegTools.RunAsync(FfmpegTools.Ffprobe!, ["-v", "error", "-show_entries", "stream=index,codec_name,codec_type", "-of", "csv=p=0", media.Path],
                TimeSpan.FromMinutes(1), Ct);
            Assert.Equal(0, probe.ExitCode);
            var streams = probe.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(["0,h264,video", "1,aac,audio", "2,aac,audio", "3,subrip,subtitle"], streams);
            Assert.Equal(5, media.Streams.Count);
            Assert.True(File.Exists(Assert.Single(media.Streams, s => s.ExternalPath is not null).ExternalPath));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class SwitchableSpace : ITranscodeSpace
    {
        public bool HasSpace { get; set; } = true;

        public ValueTask<bool> HasSpaceAsync(CancellationToken cancellationToken) => ValueTask.FromResult(HasSpace);
    }
}
