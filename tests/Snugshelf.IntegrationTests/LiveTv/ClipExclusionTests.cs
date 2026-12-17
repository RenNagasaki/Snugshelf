using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Import;
using Snugshelf.Import.Sources;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Sources;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Auth;
using Snugshelf.Streaming.Progress;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;
using static Snugshelf.IntegrationTests.Playback.Progress.ProgressKit;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// Clips play like movies but never write history or state and never enter playlists, deletion rules or imports
/// (plan <c>m6-clips</c> T4), on both providers.
/// </summary>
public sealed class ClipExclusionTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan ClipRuntime = TimeSpan.FromMinutes(10);

    private sealed record HistoryCard(Guid Id);

    private sealed record HistoryEntry(Guid EventId, HistoryCard Item);

    private sealed record HistoryPage(List<HistoryEntry> Items);

    private sealed record Clip(Guid LibraryId, Guid ItemId, Guid VersionId);

    /// <summary>A clips library through the API and one clip with a single direct-playable version (no real file).</summary>
    private static async Task<Clip> AddClipAsync(AuthHost host, AuthTokens admin)
    {
        var folder = Path.Combine(host.Database.Root, "media", "filler");
        Directory.CreateDirectory(folder);
        using var created = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/libraries", admin.AccessToken,
            new { name = "Filler", type = LibraryTypeNames.Clips, folders = new[] { folder } }, Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var libraryId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        var now = DateTimeOffset.UtcNow;
        await using var db = await host.DbAsync(Ct);
        var folderId = await db.LibraryFolders.Where(f => f.LibraryId == libraryId).Select(f => (Guid?)f.Id).SingleAsync(Ct);
        var item = new Item
        {
            LibraryId = libraryId, Kind = VideoKinds.Clip, Title = "Spot", SortTitle = "Spot", Runtime = ClipRuntime,
            AddedAt = now, CreatedAt = now, UpdatedAt = now,
        };
        var version = new MediaVersion { ItemId = item.Id, Container = "mkv", Height = 720, VideoRange = "SDR", Runtime = ClipRuntime };
        var file = new MediaFile { MediaVersionId = version.Id, Path = Path.Combine(folder, "spot.mkv"), MTime = now, Size = 1, LibraryFolderId = folderId };
        db.AddRange(item, version, file,
            new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video, Codec = "h264" },
            new MediaStream { MediaFileId = file.Id, Index = 1, Type = MediaStreamType.Audio, Codec = "aac", Channels = 2, Language = "eng" });
        await db.SaveChangesAsync(Ct);
        return new Clip(libraryId, item.Id, version.Id);
    }

    private static async Task<Guid> SessionVersionAsync(AuthHost host, Guid sessionId)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.PlaybackSessions.AsNoTracking().Where(s => s.Id == sessionId).Select(s => s.MediaVersionId).SingleAsync(Ct);
    }

    private static async Task<(HttpStatusCode Status, string? Code)> ProblemOfAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return (response.StatusCode, await AuthHost.CodeAsync(response, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_clip_plays_like_a_movie_and_leaves_no_history_state_or_hub_entry(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var adminId = await UserIdAsync(host, PlaybackHarness.AdminName, Ct);
        var movie = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var clip = await AddClipAsync(host, admin);
        var progressEvents = new List<ProgressClientEvent>();
        var stateEvents = new List<ItemStateChangedEvent>();
        var bus = host.Service<IEventBus>();
        using var a = bus.Subscribe<ProgressClientEvent>(e => { lock (progressEvents) progressEvents.Add(e); });
        using var b = bus.Subscribe<ItemStateChangedEvent>(e => { lock (stateEvents) stateEvents.Add(e); });

        // The movie first: a new decide on the same device replaces its session.
        var movieDecided = await PlaybackHarness.DecideAsync(host, admin, movie.ItemId, Ct);
        await PlaybackHarness.ProgressOkAsync(host, admin, movieDecided.SessionId, Minutes(50), paused: false, Ct);
        lock (progressEvents)
            progressEvents.Clear();
        host.Clock.Advance(TimeSpan.FromSeconds(10));
        var clipDecided = await PlaybackHarness.DecideAsync(host, admin, clip.ItemId, Ct);
        Assert.Equal((PlaybackMode.DirectPlay, PlaybackMode.DirectPlay), (movieDecided.Mode, clipDecided.Mode));
        Assert.Equal(clip.VersionId, await SessionVersionAsync(host, clipDecided.SessionId));

        await PlaybackHarness.ProgressOkAsync(host, admin, clipDecided.SessionId, Minutes(3), paused: false, Ct);
        host.Clock.Advance(TimeSpan.FromSeconds(10));
        await PlaybackHarness.ProgressOkAsync(host, admin, clipDecided.SessionId, Minutes(9.9), paused: true, Ct);

        Assert.Empty(await EventsAsync(host, adminId, clip.ItemId, Ct));
        Assert.Null(await StateAsync(host, adminId, clip.ItemId, Ct));
        lock (progressEvents)
        {
            Assert.Equal([(clip.ItemId, Minutes(3), false, false), (clip.ItemId, Minutes(9.9), true, false)],
                progressEvents.Select(e => (e.ItemId, e.PositionTicks, e.Paused, e.Watched)));
        }
        lock (stateEvents)
            Assert.Empty(stateEvents);

        Assert.Equal([movie.ItemId], await HubAsync(host, admin, ContinueWatchingHub.Key, Ct));
        Assert.DoesNotContain(clip.ItemId, await HubAsync(host, admin, NextUpHub.Key, Ct));
        using var history = await host.SendAsync(HttpMethod.Get, "/api/v1/users/me/history", admin.AccessToken, Ct);
        Assert.True(history.StatusCode == HttpStatusCode.OK, await history.Content.ReadAsStringAsync(Ct));
        Assert.Empty((await history.Content.ReadFromJsonAsync<HistoryPage>(PlaybackHarness.Json, Ct))!.Items);

        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemOfAsync(
            host.SendJsonAsync(HttpMethod.Put, $"/api/v1/items/{clip.ItemId}/state", admin.AccessToken, new { watched = true }, Ct)));
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemOfAsync(
            host.SendJsonAsync(HttpMethod.Put, $"/api/v1/items/{clip.ItemId}/state", admin.AccessToken, new { positionTicks = Minutes(5) }, Ct)));
        Assert.Null(await StateAsync(host, adminId, clip.ItemId, Ct));
        Assert.Empty(await EventsAsync(host, adminId, clip.ItemId, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_clip_cannot_be_added_to_a_playlist(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var movie = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var clip = await AddClipAsync(host, admin);

        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemOfAsync(
            host.SendJsonAsync(HttpMethod.Post, "/api/v1/playlists", admin.AccessToken, new { name = "Mixed", itemIds = new[] { movie.ItemId, clip.ItemId } }, Ct)));
        using var created = await host.SendJsonAsync(HttpMethod.Post, "/api/v1/playlists", admin.AccessToken,
            new { name = "Movies", itemIds = new[] { movie.ItemId } }, Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var playlistId = JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal((HttpStatusCode.NotFound, ItemErrors.NotFound), await ProblemOfAsync(
            host.SendJsonAsync(HttpMethod.Post, $"/api/v1/playlists/{playlistId}/items", admin.AccessToken, new { itemIds = new[] { clip.ItemId } }, Ct)));

        await using var db = await host.DbAsync(Ct);
        Assert.Equal(["Movies"], await db.Playlists.AsNoTracking().Select(p => p.Name).ToListAsync(Ct));
        Assert.Equal([movie.ItemId], await db.PlaylistEntries.AsNoTracking().Where(e => e.PlaylistId == playlistId).Select(e => e.ItemId).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deletion_rules_refuse_a_clips_library_on_create_and_update(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var clips = await host.CreateLibraryAsync("Filler", LibraryTypeNames.Clips, host.Folder("filler"));
        CleanupRuleInput Rule(CleanupScope scope, params Guid[] libraries) =>
            new(Name: "Old " + scope, Scope: scope, Action: CleanupAction.NotifyOnly, LibraryIds: libraries, Conditions: And(AddedOver(30)));

        foreach (var scope in new[] { CleanupScope.Movie, CleanupScope.MediaVersion })
        {
            Assert.Equal(CleanupErrors.RuleLibraryInvalid, await ProblemCodeAsync(
                await host.SendJsonAsync(HttpMethod.Post, "/cleanup/rules", Rule(scope, clips.Id)), HttpStatusCode.BadRequest));
            Assert.Equal(CleanupErrors.RuleLibraryInvalid, await ProblemCodeAsync(
                await host.SendJsonAsync(HttpMethod.Post, "/cleanup/rules", Rule(scope, movies.Id, clips.Id)), HttpStatusCode.BadRequest));
        }
        var rule = await host.CreateRuleAsync(Rule(CleanupScope.Movie, movies.Id));
        Assert.Equal(CleanupErrors.RuleLibraryInvalid, await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Put, $"/cleanup/rules/{rule.Id}",
            new CleanupRuleInput(LibraryIds: [movies.Id, clips.Id], Version: rule.Version)), HttpStatusCode.BadRequest));

        await using var db = await host.ContextAsync();
        Assert.Equal([rule.Id], await db.CleanupRules.AsNoTracking().Select(r => r.Id).ToListAsync(Ct));
        Assert.Equal([movies.Id], await db.CleanupRuleLibraries.AsNoTracking().Where(l => l.RuleId == rule.Id).Select(l => l.LibraryId).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_import_source_cannot_map_onto_a_clips_library(DatabaseKind kind)
    {
        await using var h = await SourcesHarness.StartSourcesAsync(kind, postgres);
        var clips = await h.Host.CreateLibraryAsync("Filler", LibraryTypeNames.Clips, h.Host.Folder("filler"));

        using (var refused = await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}",
            new { libraries = new[] { new { sourceLibraryKey = "1", libraryId = h.LibraryId }, new { sourceLibraryKey = "2", libraryId = clips.Id } } }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal(ImportSourceService.BadRequestCode, await ItemHost.CodeAsync(refused));
        }
        var before = await h.Host.ReadAsync<ImportSourceView>(await h.Host.SendAsync(HttpMethod.Get, $"/import/sources/{h.SourceId}"));
        Assert.Equal([new ImportSourceLibraryView("1", h.LibraryId)], before.Libraries);

        var mapped = await h.Host.ReadAsync<ImportSourceView>(await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}",
            new { libraries = new[] { new { sourceLibraryKey = "2", libraryId = h.LibraryId } } }));
        Assert.Equal([new ImportSourceLibraryView("2", h.LibraryId)], mapped.Libraries);
    }
}
