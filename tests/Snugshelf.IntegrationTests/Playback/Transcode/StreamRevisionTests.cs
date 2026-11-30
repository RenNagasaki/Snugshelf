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
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.IntegrationTests.Playback.Transcode;

/// <summary>
/// Revision segment of the stream URL (plan 2026-11-30-player-playback-fixes, T1): a stream-relevant change of the decision
/// gives new URLs and refuses the old ones, a text subtitle beside the stream changes nothing.
/// </summary>
[Collection(typeof(TranscodeCollection))]
public sealed class StreamRevisionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TestMediaSpec TwoAudioTracks = new(Seconds: 12, AudioLanguages: ["eng", "jpn"], EmbeddedSubtitleLanguage: "eng");

    private async Task<(AuthHost Host, AuthTokens Admin)> StartAsync(DatabaseKind kind) =>
        await PlaybackHarness.StartAsync(kind, postgres, Ct, services =>
        {
            TestDoubles.UseMode(PlaybackMode.Remux)(services);
            services.AddSingleton(new TranscodeProcessOptions { Threads = 2 });
        }, ("Transcode:SegmentsAhead", "2"));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Audio_change_gives_a_new_revision_and_the_old_one_answers_404(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, TwoAudioTracks, Ct);
        var first = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        var old = new HlsClient(host, first);
        var probeFolder = Path.Combine(host.Database.Root, "probe");
        var oldProbe = await HlsProbe.WriteAsync(probeFolder, [await old.BytesAsync("init.mp4", Ct), await old.BytesAsync("0.m4s", Ct)], Ct);
        var english = await HlsProbe.AudioPacketHashesAsync(media.Path!, 0, 100, Ct);
        var japaneseSource = await HlsProbe.AudioPacketHashesAsync(media.Path!, 1, 100, Ct);
        Assert.Empty(english.Intersect(japaneseSource));
        Assert.Subset(english.ToHashSet(), (await HlsProbe.AudioPacketHashesAsync(oldProbe, 0, 10, Ct)).ToHashSet());

        var japanese = first.AudioTracks.Single(t => t.Language == "ja").StreamId;
        var second = await DecideAsync(host, admin, new { itemId = media.ItemId, sessionId = first.SessionId, audioStreamId = japanese });
        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Equal(japanese, second.AudioStreamId);
        var oldParts = first.StreamUrl.Split('/');
        var newParts = second.StreamUrl.Split('/');
        Assert.Equal(oldParts.Length, newParts.Length);
        Assert.Equal([.. oldParts[..^2], oldParts[^1]], [.. newParts[..^2], newParts[^1]]);
        Assert.NotEqual(oldParts[^2], newParts[^2]);
        Assert.Matches("^[0-9a-f]{12}$", newParts[^2]);

        using (var stale = await old.GetAsync("main.m3u8", Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
            Assert.Contains("request.not_found", await stale.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
        using (var staleSegment = await old.GetAsync("1.m4s", Ct))
            Assert.Equal(HttpStatusCode.NotFound, staleSegment.StatusCode);

        var current = new HlsClient(host, second);
        await current.SegmentsAsync(Ct);
        var newProbe = await HlsProbe.WriteAsync(probeFolder, [await current.BytesAsync("init.mp4", Ct), await current.BytesAsync("0.m4s", Ct)], Ct);
        Assert.Subset(japaneseSource.ToHashSet(), (await HlsProbe.AudioPacketHashesAsync(newProbe, 0, 10, Ct)).ToHashSet());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Text_subtitle_change_keeps_url_process_and_folder(DatabaseKind kind)
    {
        var (host, admin) = await StartAsync(kind);
        await using var _ = host;
        var media = await PlaybackHarness.AddGeneratedMovieAsync(host, admin, TwoAudioTracks, Ct);
        var manager = host.Service<TranscodeManager>();
        var first = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);
        Assert.Null(first.SubtitleStreamId);
        var hls = new HlsClient(host, first);
        await hls.BytesAsync("0.m4s", Ct);
        var pid = manager.Inspect(first.SessionId)!.ProcessId!.Value;
        var sessionFolder = Path.Combine(host.Database.Root, "transcode", first.SessionId.ToString("D"));
        Assert.True(Directory.Exists(sessionFolder));

        var second = await DecideAsync(host, admin, new { itemId = media.ItemId, sessionId = first.SessionId, subtitleStreamId = media.SubtitleId });
        Assert.Equal(media.SubtitleId, second.SubtitleStreamId);
        Assert.False(second.SubtitleBurned);
        Assert.Equal(first.StreamUrl, second.StreamUrl);
        // The worker handles the same command; running it here makes the outcome independent of its timing.
        await manager.HandleAsync(new TranscodeCommand(first.SessionId, PlaybackSessionChangeKind.DecisionChanged), Ct);

        await hls.BytesAsync("1.m4s", Ct);
        Assert.Equal(pid, manager.Inspect(first.SessionId)!.ProcessId);
        Assert.Equal(0, manager.Inspect(first.SessionId)!.RunStartSegment);
        Assert.True(Directory.Exists(sessionFolder));
    }

    private static async Task<DecideResponse> DecideAsync(AuthHost host, AuthTokens admin, object body)
    {
        var withProfile = new Dictionary<string, object?>(StringComparer.Ordinal) { ["deviceProfile"] = Profiles.Mkv };
        foreach (var property in body.GetType().GetProperties())
            withProfile[property.Name] = property.GetValue(body);
        using var response = await PlaybackHarness.SendDecideAsync(host, admin, withProfile, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<DecideResponse>(PlaybackHarness.Json, Ct))!;
    }
}
