using Snugshelf.Core.Catalogue;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Configuration;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning.Triggers;
using Snugshelf.Server.Api;
using Snugshelf.Server.Avatars;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Purge;

/// <summary>
/// Rows of Feedback I (D155) in the D53 lifecycle on both providers: purge and merge of reviews and collection
/// memberships, user deletion with the avatar file after the commit, library deletion of manual and smart collections
/// (the YouTube rows belong to the user's account link and stay), and the youtube library without folders and items.
/// </summary>
public sealed class SocialRowsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FailingStep : IUserDeletionStep
    {
        public IReadOnlyList<string> Tables { get; } = [];

        public int Order => 1000;

        public Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("disk full");
    }

    private static async Task<LibraryView> CreateYouTubeLibraryAsync(ItemHost host)
    {
        var response = await host.SendAsync(HttpMethod.Post, "/libraries", new { name = "YouTube", type = LibraryTypeNames.YouTube, folders = Array.Empty<string>() });
        return await host.ReadAsync<LibraryView>(response, HttpStatusCode.Created);
    }

    /// <summary>A link (token not readable, so no revoke goes out), one mute and one seen video of the user.</summary>
    private static async Task<string> AddLinkRowsAsync(ItemHost host, Guid userId)
    {
        await using var db = await host.ContextAsync();
        var channel = "UC" + Guid.NewGuid().ToString("N")[..22];
        var now = DateTimeOffset.UtcNow;
        db.YouTubeAccountLinks.Add(new YouTubeAccountLink
        {
            UserId = userId, RefreshTokenEncrypted = "not-a-token", ClientIdAtLink = "client", State = YouTubeAccountLink.Active, LinkedAt = now,
            FeedBaselineAt = now, Title = "Own channel",
        });
        db.YouTubeChannelMutes.Add(new YouTubeChannelMute { UserId = userId, ChannelId = channel, CreatedAt = now });
        db.YouTubeSeenVideos.Add(new YouTubeSeenVideo { UserId = userId, VideoId = "AAAAAAAAAA1", ChannelId = channel, SeenAt = now });
        await db.SaveChangesAsync(Ct);
        return channel;
    }

    private static ItemReview Review(Guid userId, Guid itemId, string text, DateTimeOffset updatedAt) =>
        new() { UserId = userId, ItemId = itemId, Text = text, CreatedAt = updatedAt, UpdatedAt = updatedAt };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_purge_removes_reviews_and_memberships_but_keeps_the_collection(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var removed = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Removed", removedAt: DateTimeOffset.UtcNow);
        var kept = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Kept");
        var user = await host.AddUserAsync();
        var collection = new Collection { Name = "Mine", NameKey = "mine", Kind = CollectionKind.Manual, LibraryId = library.Id, OwnerUserId = user, CreatedAt = DateTimeOffset.UtcNow };
        await using (var db = await host.ContextAsync())
        {
            db.Collections.Add(collection);
            db.ItemReviews.AddRange(Review(user, removed.Id, "gone", DateTimeOffset.UtcNow), Review(user, kept.Id, "stays", DateTimeOffset.UtcNow));
            db.ItemCollections.AddRange(
                new ItemCollection { ItemId = removed.Id, CollectionId = collection.Id, Position = 1, AddedByUserId = user },
                new ItemCollection { ItemId = kept.Id, CollectionId = collection.Id, Position = 2, AddedByUserId = user });
            await db.SaveChangesAsync(Ct);
        }

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/items/{removed.Id}?purge=true"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        await using var check = await host.ContextAsync();
        Assert.Equal(["stays"], await check.ItemReviews.Select(r => r.Text).ToListAsync(Ct));
        Assert.Equal([kept.Id], await check.ItemCollections.Select(m => m.ItemId).ToListAsync(Ct));
        Assert.True(await check.Collections.AnyAsync(c => c.Id == collection.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Merge_keeps_the_newer_review_and_one_membership_with_the_lower_position(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var from = await host.AddItemAsync(library.Id, VideoKinds.Movie, "From");
        var into = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Into");
        var older = await host.AddUserAsync();
        var newer = await host.AddUserAsync();
        var onlyFrom = await host.AddUserAsync();
        var t0 = DateTimeOffset.UtcNow.AddDays(-2);
        var both = new Collection { Name = "Both", NameKey = "both", Kind = CollectionKind.Manual, LibraryId = library.Id, CreatedAt = t0 };
        var sourceOnly = new Collection { Name = "Source", NameKey = "source", Kind = CollectionKind.Manual, LibraryId = library.Id, CreatedAt = t0 };
        await using (var db = await host.ContextAsync())
        {
            db.Collections.AddRange(both, sourceOnly);
            db.ItemReviews.AddRange(
                Review(older, from.Id, "older source", t0), Review(older, into.Id, "newer target", t0.AddDays(1)),
                Review(newer, from.Id, "newer source", t0.AddDays(1)), Review(newer, into.Id, "older target", t0),
                Review(onlyFrom, from.Id, "moved", t0));
            db.ItemCollections.AddRange(
                new ItemCollection { ItemId = from.Id, CollectionId = both.Id, Position = 1 },
                new ItemCollection { ItemId = into.Id, CollectionId = both.Id, Position = 5 },
                new ItemCollection { ItemId = from.Id, CollectionId = sourceOnly.Id, Position = 3 });
            await db.SaveChangesAsync(Ct);
        }

        var participants = host.Host.Services.GetServices<IItemMergeParticipant>().ToList();
        var merge = new ItemMerge(library.Id, [new ItemMergePair(from.Id, into.Id)], []);
        await using (var db = await host.ContextAsync())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            foreach (var participant in participants)
            {
                Assert.Null(await participant.CheckAsync(db, merge, Ct));
                await participant.ApplyAsync(db, merge, Ct);
            }
            await db.SaveChangesAsync(Ct);
            await db.Items.Where(i => i.Id == from.Id).ExecuteDeleteAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = await host.ContextAsync();
        var reviews = await check.ItemReviews.OrderBy(r => r.Text).Select(r => new { r.UserId, r.ItemId, r.Text }).ToListAsync(Ct);
        Assert.Equal(
            [new { UserId = onlyFrom, ItemId = into.Id, Text = "moved" }, new { UserId = newer, ItemId = into.Id, Text = "newer source" }, new { UserId = older, ItemId = into.Id, Text = "newer target" }],
            reviews);
        var memberships = await check.ItemCollections.OrderBy(m => m.Position).Select(m => new { m.ItemId, m.CollectionId, m.Position }).ToListAsync(Ct);
        Assert.Equal([new { ItemId = into.Id, CollectionId = both.Id, Position = (int?)1 }, new { ItemId = into.Id, CollectionId = sourceOnly.Id, Position = (int?)3 }], memberships);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_deletion_removes_social_rows_and_the_avatar_file_after_the_commit(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var youtube = await CreateYouTubeLibraryAsync(host);
        var gone = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var file = Guid.NewGuid().ToString("N") + ".webp";
        var path = Path.Combine(host.Host.Services.GetRequiredService<AvatarStore>().Root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, [1], Ct);
        var shared = new Collection { Name = "Shared", NameKey = "shared", Kind = CollectionKind.Manual, LibraryId = library.Id, CreatedAt = DateTimeOffset.UtcNow };
        var personal = new Collection { Name = "Personal", NameKey = "personal", Kind = CollectionKind.Manual, LibraryId = library.Id, OwnerUserId = gone, CreatedAt = DateTimeOffset.UtcNow };
        await AddLinkRowsAsync(host, gone);
        var otherChannel = await AddLinkRowsAsync(host, other);
        await using (var db = await host.ContextAsync())
        {
            await db.Users.Where(u => u.Id == gone).ExecuteUpdateAsync(s => s.SetProperty(u => u.AvatarFile, file), Ct);
            db.Collections.AddRange(shared, personal);
            db.ItemCollections.AddRange(
                new ItemCollection { ItemId = movie.Id, CollectionId = shared.Id, AddedByUserId = gone },
                new ItemCollection { ItemId = movie.Id, CollectionId = personal.Id, AddedByUserId = gone });
            db.ItemReviews.AddRange(Review(gone, movie.Id, "gone", DateTimeOffset.UtcNow), Review(other, movie.Id, "stays", DateTimeOffset.UtcNow));
            db.Recommendations.AddRange(
                new Recommendation { FromUserId = gone, ToUserId = other, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "1", CreatedAt = DateTimeOffset.UtcNow },
                new Recommendation { FromUserId = other, ToUserId = gone, Kind = DiscoverKind.Movie, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "2", CreatedAt = DateTimeOffset.UtcNow });
            db.UserNotifications.AddRange(
                new UserNotification { UserId = gone, Kind = "recommendation", DedupeKey = "a", CreatedAt = DateTimeOffset.UtcNow },
                new UserNotification { UserId = other, Kind = "recommendation", DedupeKey = "a", CreatedAt = DateTimeOffset.UtcNow });
            db.FeedEntryStates.AddRange(new FeedEntryState { UserId = gone, SourceKind = TransitionalFeeds.YouTubeSourceKind, ExternalId = "v1" }, new FeedEntryState { UserId = other, SourceKind = TransitionalFeeds.YouTubeSourceKind, ExternalId = "v1" });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{gone}?purgeHistory=false")).StatusCode);

        await using var check = await host.ContextAsync();
        Assert.Equal(["stays"], await check.ItemReviews.Select(r => r.Text).ToListAsync(Ct));
        Assert.False(await check.Recommendations.AnyAsync(Ct));
        Assert.Equal([other], await check.UserNotifications.Select(n => n.UserId).ToListAsync(Ct));
        Assert.Equal([other], await check.YouTubeAccountLinks.Select(l => l.UserId).ToListAsync(Ct));
        Assert.Equal([otherChannel], await check.YouTubeChannelMutes.Select(m => m.ChannelId).ToListAsync(Ct));
        Assert.Equal([other], await check.YouTubeSeenVideos.Select(v => v.UserId).ToListAsync(Ct));
        Assert.Equal([other], await check.FeedEntryStates.Select(s => s.UserId).ToListAsync(Ct));
        Assert.Equal([shared.Id], await check.Collections.Where(c => c.Kind != CollectionKind.Provider).Select(c => c.Id).ToListAsync(Ct));
        var membership = await check.ItemCollections.SingleAsync(Ct);
        Assert.Equal((shared.Id, (Guid?)null), (membership.CollectionId, membership.AddedByUserId));
        Assert.False(File.Exists(path));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Failed_user_deletion_keeps_the_avatar_file(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres, s => s.AddSingleton<IUserDeletionStep, FailingStep>());
        var user = await host.AddUserAsync();
        var file = Guid.NewGuid().ToString("N") + ".webp";
        var path = Path.Combine(host.Host.Services.GetRequiredService<AvatarStore>().Root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, [1], Ct);
        await using (var db = await host.ContextAsync())
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(s => s.SetProperty(u => u.AvatarFile, file), Ct);

        var response = await host.SendAsync(HttpMethod.Delete, $"/users/{user}?purgeHistory=false");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await using var check = await host.ContextAsync();
        Assert.True(await check.Users.AnyAsync(u => u.Id == user, Ct));
        Assert.True(File.Exists(path));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Library_delete_removes_manual_and_smart_collections_and_keeps_the_youtube_link(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var other = await host.CreateLibraryAsync("Other", ItemHost.Movies, host.Folder("other"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var youtube = await CreateYouTubeLibraryAsync(host);
        var user = await host.AddUserAsync();
        await AddLinkRowsAsync(host, user);
        var tmdb = new Collection { Name = "Saga", NameKey = "saga", ProviderId = TransitionalCatalogue.TmdbProviderId, ProviderKey = "10" };
        var manual = new Collection { Name = "Manual", NameKey = "manual", Kind = CollectionKind.Manual, LibraryId = library.Id, CreatedAt = DateTimeOffset.UtcNow };
        var smart = new Collection { Name = "Smart", NameKey = "smart", Kind = CollectionKind.Smart, LibraryId = library.Id, FilterJson = "{}", CreatedAt = DateTimeOffset.UtcNow };
        var elsewhere = new Collection { Name = "Elsewhere", NameKey = "elsewhere", Kind = CollectionKind.Manual, LibraryId = other.Id, CreatedAt = DateTimeOffset.UtcNow };
        await using (var db = await host.ContextAsync())
        {
            db.Collections.AddRange(tmdb, manual, smart, elsewhere);
            db.ItemCollections.AddRange(new ItemCollection { ItemId = movie.Id, CollectionId = tmdb.Id }, new ItemCollection { ItemId = movie.Id, CollectionId = manual.Id });
            await db.SaveChangesAsync(Ct);
        }

        var first = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(first.JobId);
        var second = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{youtube.Id}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(second.JobId);

        await using var check = await host.ContextAsync();
        Assert.Equal(new[] { elsewhere.Id, tmdb.Id }.Order().ToList(), (await check.Collections.Select(c => c.Id).ToListAsync(Ct)).Order().ToList());
        Assert.False(await check.ItemCollections.AnyAsync(Ct));
        Assert.Equal([user], await check.YouTubeAccountLinks.Select(l => l.UserId).ToListAsync(Ct));
        Assert.Equal(1, await check.YouTubeChannelMutes.CountAsync(Ct));
        Assert.False(await check.Libraries.AnyAsync(l => l.Id == youtube.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Full_export_lists_only_the_own_social_rows(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var movie = await host.AddItemAsync(library.Id, VideoKinds.Movie, "Movie");
        var youtube = await CreateYouTubeLibraryAsync(host);
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var channel = await AddLinkRowsAsync(host, user);
        await AddLinkRowsAsync(host, other);
        var mine = new Collection { Name = "Mine", NameKey = "mine", Kind = CollectionKind.Manual, LibraryId = library.Id, OwnerUserId = user, CreatedAt = DateTimeOffset.UtcNow };
        var theirs = new Collection { Name = "Theirs", NameKey = "theirs", Kind = CollectionKind.Manual, LibraryId = library.Id, OwnerUserId = other, CreatedAt = DateTimeOffset.UtcNow };
        await using (var db = await host.ContextAsync())
        {
            await db.Users.Where(u => u.Id == user).ExecuteUpdateAsync(
                s => s.SetProperty(u => u.AvatarFile, "a.webp").SetProperty(u => u.NotificationPrefs, "{\"off\":[\"youtube-video\"]}"), Ct);
            db.Collections.AddRange(mine, theirs);
            db.ItemCollections.Add(new ItemCollection { ItemId = movie.Id, CollectionId = mine.Id, Position = 1 });
            db.ItemReviews.AddRange(Review(user, movie.Id, "mine", DateTimeOffset.UtcNow), Review(other, movie.Id, "theirs", DateTimeOffset.UtcNow));
            db.Recommendations.Add(new Recommendation { FromUserId = other, ToUserId = user, Kind = DiscoverKind.Show, CatalogueProvider = TransitionalCatalogue.TmdbProviderId, CatalogueKey = "603", CreatedAt = DateTimeOffset.UtcNow });
            db.UserNotifications.AddRange(
                new UserNotification
                {
                    UserId = user, Kind = "recommendation", DedupeKey = "a", CreatedAt = DateTimeOffset.UtcNow, TargetKind = DiscoverKind.Movie,
                    TargetCatalogueProvider = TransitionalCatalogue.TmdbProviderId, TargetCatalogueKey = "603",
                },
                new UserNotification { UserId = user, Kind = "request-available", DedupeKey = "c", CreatedAt = DateTimeOffset.UtcNow.AddSeconds(1) },
                new UserNotification { UserId = user, Kind = "recommendation", DedupeKey = "b", CreatedAt = DateTimeOffset.UtcNow, DeletedAt = DateTimeOffset.UtcNow },
                new UserNotification { UserId = other, Kind = "recommendation", DedupeKey = "a", CreatedAt = DateTimeOffset.UtcNow });
            db.FeedEntryStates.AddRange(new FeedEntryState { UserId = user, SourceKind = TransitionalFeeds.YouTubeSourceKind, ExternalId = "v1", PositionSeconds = 30 }, new FeedEntryState { UserId = other, SourceKind = TransitionalFeeds.YouTubeSourceKind, ExternalId = "v2" });
            await db.SaveChangesAsync(Ct);
        }

        var history = JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/users/me/export", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();
        var full = JsonNode.Parse(await (await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user)).Content.ReadAsStringAsync(Ct))!.AsObject();

        string[] keys = ["reviews", "recommendations", "notifications", "collections", "youTube", "avatar"];
        Assert.Equal([], keys.Where(history.ContainsKey));
        Assert.Equal(["mine"], full["reviews"]!.AsArray().Select(r => r!["text"]!.GetValue<string>()));
        var recommendation = Assert.Single(full["recommendations"]!.AsArray())!;
        Assert.Equal(("received", other.ToString("D"), "show", "tmdb:603"), (recommendation["direction"]!.GetValue<string>(), recommendation["otherUserId"]!.GetValue<string>(),
            recommendation["kind"]!.GetValue<string>(), recommendation["catalogueId"]!.GetValue<string>()));
        Assert.False(recommendation.AsObject().ContainsKey("tmdbId"));
        Assert.Equal(["youtube-video"], full["notifications"]!["off"]!.AsArray().Select(k => k!.GetValue<string>()));
        var entries = full["notifications"]!["entries"]!.AsArray();
        Assert.Equal([("recommendation", "movie", "tmdb:603"), ("request-available", (string?)null, (string?)null)],
            entries.Select(e => (e!["kind"]!.GetValue<string>(), e["targetKind"]?.GetValue<string>(), e["targetCatalogueId"]?.GetValue<string>())));
        Assert.All(entries, e => Assert.True(e!.AsObject().ContainsKey("targetCatalogueId") && !e.AsObject().ContainsKey("targetTmdbId")));
        var collection = Assert.Single(full["collections"]!.AsArray())!;
        Assert.Equal(("Mine", movie.Id.ToString("D")), (collection["name"]!.GetValue<string>(), collection["itemIds"]![0]!.GetValue<string>()));
        var youTube = full["youTube"]!;
        Assert.Equal(("active", "Own channel"), (youTube["link"]!["state"]!.GetValue<string>(), youTube["link"]!["title"]!.GetValue<string>()));
        Assert.DoesNotContain("not-a-token", youTube.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal([channel], youTube["mutes"]!.AsArray().Select(f => f!["channelId"]!.GetValue<string>()));
        Assert.Equal([("v1", 30)], youTube["states"]!.AsArray().Select(v => (v!["videoId"]!.GetValue<string>(), v["positionSeconds"]!.GetValue<int>())));
        Assert.Equal("a.webp", full["avatar"]!["file"]!.GetValue<string>());
    }

    [Fact]
    public async Task YouTube_library_has_no_folders_and_refuses_scan_refresh_trickplay_and_schedules()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var youtube = await CreateYouTubeLibraryAsync(host);
        Assert.Empty(youtube.Folders);
        Assert.Equal(Server.Http.SnugshelfSecurity.ContentSecurityPolicyWithYouTube,
            await host.Host.Services.GetRequiredService<Server.Settings.ServerSettingsSnapshot>().ContentSecurityPolicyAsync(Ct));

        foreach (var action in new[] { "scan", "refresh", "trickplay" })
        {
            var refused = await host.SendAsync(HttpMethod.Post, $"/libraries/{youtube.Id}/{action}");
            Assert.Equal((HttpStatusCode.Conflict, LibraryService.NoItemsCode), (refused.StatusCode, await ItemHost.CodeAsync(refused)));
        }
        var withFolders = await host.SendAsync(HttpMethod.Post, "/libraries", new { name = "YT 2", type = LibraryTypeNames.YouTube, folders = new[] { host.Folder("yt") } });
        Assert.Equal(LibraryService.FoldersNotAllowedCode, await ItemHost.CodeAsync(withFolders));
        var withSchedule = await host.SendAsync(HttpMethod.Post, "/libraries", new { name = "YT 3", type = LibraryTypeNames.YouTube, folders = Array.Empty<string>(), scanSchedule = "0 4 * * *" });
        Assert.Equal(HttpStatusCode.BadRequest, withSchedule.StatusCode);
    }

    [Fact]
    public async Task Scan_trigger_never_enqueues_a_youtube_library()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var movies = await host.CreateLibraryAsync("Movies", ItemHost.Movies, host.Folder("movies"));
        var youtube = await CreateYouTubeLibraryAsync(host);
        await using (var db = await host.ContextAsync())
            await db.Libraries.Where(l => l.Id == movies.Id || l.Id == youtube.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.ScanSchedule, "* * * * *"), Ct);
        await host.WaitForIdleAsync(JobKinds.Scan);
        await using (var db = await host.ContextAsync())
            await db.Jobs.Where(j => j.Kind == JobKinds.Scan).ExecuteDeleteAsync(Ct);

        var trigger = host.Host.Services.GetRequiredService<ScanTriggerService>();
        var now = DateTimeOffset.UtcNow;
        await trigger.SyncAsync(host.Host.Services.GetRequiredService<SnugshelfSettings>(), TimeZoneInfo.Utc, now.AddMinutes(-5), now, Ct);

        await using var check = await host.ContextAsync();
        Assert.Equal([(Guid?)movies.Id], await check.Jobs.Where(j => j.Kind == JobKinds.Scan).Select(j => j.TargetId).ToListAsync(Ct));
    }
}
