using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Playback;

/// <summary>
/// Verträge aus M3 Welle 0d (Review <c>2026-11-23-m3-welle2-plans</c>): Spuren in <c>decide</c> (B-2), Version im Fortschritt
/// (H-1), Platzhalter der Historie (H-6) und die gemeinsamen Testhelfer für Serien, User und Sessions (B-4).
/// </summary>
public sealed class PlaybackWave2ContractTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Decide_lists_the_tracks_of_the_played_file_and_the_chosen_ones(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);

        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);

        var audio = Assert.Single(decided.AudioTracks);
        Assert.Equal(media.AudioId, audio.StreamId);
        Assert.Equal("de", audio.Language);
        Assert.False(audio.Image);
        var subtitle = Assert.Single(decided.SubtitleTracks);
        Assert.Equal(media.SubtitleId, subtitle.StreamId);
        Assert.False(subtitle.Image);
        Assert.Equal(media.AudioId, decided.AudioStreamId);
        Assert.False(decided.SubtitleBurned);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Progress_sinks_get_the_version_of_the_session_also_on_stop(DatabaseKind kind)
    {
        var sink = new CapturingSink();
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, services => services.AddSingleton<IPlaybackProgressSink>(sink));
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);

        await PlaybackHarness.ProgressOkAsync(host, admin, decided.SessionId, TimeSpan.FromMinutes(5).Ticks, paused: false, Ct);
        var stopped = await PlaybackHarness.StopAsync(host, admin, decided.SessionId, Ct);

        Assert.Equal(SessionState.Ended, stopped.State);
        Assert.Equal(SessionEndReason.Stopped, (await PlaybackHarness.GetSessionAsync(host, admin, decided.SessionId, Ct)).EndReason);
        Assert.Collection(sink.Received,
            p => Assert.Equal((media.VersionId, TimeSpan.FromMinutes(5).Ticks, false), (p.MediaVersionId!.Value, p.PositionTicks, p.Stopped)),
            p => Assert.Equal((media.VersionId, true), (p.MediaVersionId!.Value, p.Stopped)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task History_is_a_placeholder_until_m3_progress(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;

        using var response = await host.SendAsync(HttpMethod.Get, "/api/v1/users/me/history?limit=10", admin.AccessToken, Ct);

        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        Assert.Equal("request.not_implemented", await Auth.AuthHost.CodeAsync(response, Ct));
        using var anonymous = await host.Client.GetAsync("/api/v1/users/me/history", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Show_and_user_helpers_build_playable_episodes_with_restricted_sight(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var movie = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var show = await PlaybackHarness.AddShowAsync(host, admin, [2, 1], Ct);
        var second = await PlaybackHarness.AddShowAsync(host, admin, [1], Ct, title: "Zweite", libraryId: show.LibraryId);

        Assert.Equal([(1, 1), (1, 2), (2, 1)], show.Episodes.Select(e => (e.Season, e.Number)));
        Assert.Equal(2, show.SeasonIds.Count);
        Assert.Equal(show.LibraryId, second.LibraryId);

        var (_, user) = await PlaybackHarness.AddUserAsync(host, admin, "viewer", [show.LibraryId], Ct);
        var decided = await PlaybackHarness.DecideAsync(host, user, show.Episodes[2].ItemId, Ct);
        Assert.Equal("en", decided.AudioTracks.Single(t => t.StreamId == decided.AudioStreamId).Language);
        Assert.Equal(2, decided.SubtitleTracks.Count);

        using var hidden = await PlaybackHarness.SendDecideAsync(host, user, new { itemId = movie.ItemId, deviceProfile = Profiles.Mkv }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        var device = await PlaybackHarness.NewDeviceAsync(host, "viewer", Ct);
        Assert.NotEqual(user.AccessToken, device.AccessToken);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Activity_names_show_season_and_episode_of_an_episode(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var movie = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var show = await PlaybackHarness.AddShowAsync(host, admin, [1, 2], Ct, title: "Serie A");
        await PlaybackHarness.DecideAsync(host, admin, show.Episodes[2].ItemId, Ct);
        var second = await PlaybackHarness.NewDeviceAsync(host, PlaybackHarness.AdminName, Ct);
        await PlaybackHarness.DecideAsync(host, second, movie.ItemId, Ct);

        using var response = await host.SendAsync(HttpMethod.Get, "/api/v1/activity", admin.AccessToken, Ct);
        var activity = (await response.Content.ReadFromJsonAsync<List<ActivityView>>(PlaybackHarness.Json, Ct))!;

        var episode = activity.Single(a => a.ItemId == show.Episodes[2].ItemId);
        Assert.Equal(("Serie A", 2, 2, "Serie A S2E2"), (episode.ShowTitle, episode.SeasonNumber, episode.EpisodeNumber, episode.ItemTitle));
        var film = activity.Single(a => a.ItemId == movie.ItemId);
        Assert.Equal((null, null, null), (film.ShowTitle, film.SeasonNumber, film.EpisodeNumber));
    }

    private sealed class CapturingSink : IPlaybackProgressSink
    {
        private readonly ConcurrentQueue<PlaybackProgress> _received = new();

        public IReadOnlyList<PlaybackProgress> Received => [.. _received];

        public Task OnProgressAsync(PlaybackProgress progress, CancellationToken cancellationToken)
        {
            _received.Enqueue(progress);
            return Task.CompletedTask;
        }
    }
}
