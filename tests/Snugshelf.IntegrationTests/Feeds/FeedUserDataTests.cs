using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Feeds;

/// <summary>
/// User data of addon feed sources (work package addon import and feed sources, decision 15, D167 (8)): the export part
/// <c>feeds</c> writes the user's follows and the feed entry states of every source kind except YouTube, which stay in the
/// part <c>youTube</c>; the user deletion removes follows and states of an addon's source and keeps sources and entries.
/// Rows of <c>org.example.full</c> without the addon loaded. Both providers.
/// </summary>
public sealed class FeedUserDataTests(PostgresFixture postgres)
{
    private const string Full = "org.example.full";

    private const string OtherAddon = "org.example.books";

    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Time(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static async Task<Guid> LibraryAsync(ItemHost host, string name)
    {
        var response = await host.SendAsync(HttpMethod.Post, "/libraries", new { name, type = LibraryTypeNames.YouTube, folders = Array.Empty<string>() });
        return (await host.ReadAsync<LibraryView>(response, HttpStatusCode.Created)).Id;
    }

    private static FeedSource Source(string addonId, string externalId, string title) => new() { AddonId = addonId, ExternalId = externalId, Title = title };

    private static FeedFollow Follow(Guid user, Guid library, FeedSource source, DateTimeOffset createdAt) =>
        new() { UserId = user, LibraryId = library, FeedSourceId = source.Id, CreatedAt = createdAt };

    private static FeedEntryState State(Guid user, string kind, string externalId, DateTimeOffset updatedAt, DateTimeOffset? watchedAt = null, int? position = null) =>
        new() { UserId = user, SourceKind = kind, ExternalId = externalId, UpdatedAt = updatedAt, WatchedAt = watchedAt, PositionSeconds = position };

    private static async Task AddAsync(ItemHost host, params object[] rows)
    {
        await using var db = await host.ContextAsync();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<JsonObject> ExportAsync(ItemHost host, Guid user, string query = "?scope=full")
    {
        var response = await host.SendAsync(HttpMethod.Get, "/users/me/export" + query, userId: user);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_feeds_part_writes_the_users_follows_and_non_youtube_states_and_youtube_states_stay_in_the_youtube_part(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var casts = await LibraryAsync(host, "Casts");
        var more = await LibraryAsync(host, "More");
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var feed = Source(Full, "feed:1", "Werkstatt");
        var books = Source(OtherAddon, "shelf-7", "Shelf seven");
        await AddAsync(host, feed, books);
        await AddAsync(host,
            Follow(user, more, books, T0.AddHours(2)),
            Follow(user, casts, feed, T0),
            Follow(other, casts, books, T0.AddHours(-1)),
            State(user, Full, "e2", T0.AddMinutes(5), position: 42),
            State(user, OtherAddon, "b1", T0.AddMinutes(1), T0, 3600),
            State(user, Full, "e1", T0.AddMinutes(9), T0.AddMinutes(8)),
            State(user, TransitionalFeeds.YouTubeSourceKind, "AAAAAAAAAA1", T0, T0, 610),
            State(other, Full, "e1", T0, T0, 1));

        var full = await ExportAsync(host, user);

        var expected = new JsonObject
        {
            ["follows"] = new JsonArray(
                new JsonObject { ["libraryId"] = casts.ToString("D"), ["addonId"] = Full, ["externalId"] = "feed:1", ["title"] = "Werkstatt", ["createdAt"] = Time(T0) },
                new JsonObject { ["libraryId"] = more.ToString("D"), ["addonId"] = OtherAddon, ["externalId"] = "shelf-7", ["title"] = "Shelf seven", ["createdAt"] = Time(T0.AddHours(2)) }),
            ["states"] = new JsonArray(
                new JsonObject { ["sourceKind"] = OtherAddon, ["externalId"] = "b1", ["watchedAt"] = Time(T0), ["positionSeconds"] = 3600, ["updatedAt"] = Time(T0.AddMinutes(1)) },
                new JsonObject { ["sourceKind"] = Full, ["externalId"] = "e1", ["watchedAt"] = Time(T0.AddMinutes(8)), ["positionSeconds"] = null, ["updatedAt"] = Time(T0.AddMinutes(9)) },
                new JsonObject { ["sourceKind"] = Full, ["externalId"] = "e2", ["watchedAt"] = null, ["positionSeconds"] = 42, ["updatedAt"] = Time(T0.AddMinutes(5)) }),
        };
        Assert.True(JsonNode.DeepEquals(expected, full["feeds"]), full["feeds"]?.ToJsonString());
        Assert.Equal([("AAAAAAAAAA1", 610)], full["youTube"]!["states"]!.AsArray().Select(s => (s!["videoId"]!.GetValue<string>(), s["positionSeconds"]!.GetValue<int>())));
        Assert.False((await ExportAsync(host, user, "")).ContainsKey("feeds"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_feeds_part_of_a_user_without_feed_rows_is_empty(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var casts = await LibraryAsync(host, "Casts");
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var feed = Source(Full, "feed:1", "Werkstatt");
        await AddAsync(host, feed);
        await AddAsync(host, Follow(other, casts, feed, T0), State(other, Full, "e1", T0), State(user, TransitionalFeeds.YouTubeSourceKind, "AAAAAAAAAA1", T0));

        var full = await ExportAsync(host, user);

        Assert.True(JsonNode.DeepEquals(new JsonObject { ["follows"] = new JsonArray(), ["states"] = new JsonArray() }, full["feeds"]), full["feeds"]?.ToJsonString());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_removes_the_follows_and_states_of_an_addon_source_and_keeps_sources_entries_and_other_users_rows(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var casts = await LibraryAsync(host, "Casts");
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var feed = Source(Full, "feed:1", "Werkstatt");
        await AddAsync(host, feed);
        await AddAsync(host,
            Follow(user, casts, feed, T0),
            Follow(other, casts, feed, T0),
            new FeedEntry { FeedSourceId = feed.Id, ExternalId = "e1", Title = "Eins", PublishedAt = T0, FetchedAt = T0 },
            State(user, Full, "e1", T0, T0, 5),
            State(user, OtherAddon, "b1", T0),
            State(other, Full, "e1", T0, T0, 9));

        var deleted = await host.SendAsync(HttpMethod.Delete, $"/users/{user}?purgeHistory=false");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await using var db = await host.ContextAsync();
        Assert.Equal([(other, casts, feed.Id)], (await db.FeedFollows.AsNoTracking().Select(f => new { f.UserId, f.LibraryId, f.FeedSourceId }).ToListAsync(Ct))
            .Select(f => (f.UserId, f.LibraryId, f.FeedSourceId)));
        Assert.Equal([(other, Full, "e1", (int?)9)], (await db.FeedEntryStates.AsNoTracking().Select(s => new { s.UserId, s.SourceKind, s.ExternalId, s.PositionSeconds }).ToListAsync(Ct))
            .Select(s => (s.UserId, s.SourceKind, s.ExternalId, s.PositionSeconds)));
        Assert.Equal([(Full, "feed:1")], (await db.FeedSources.AsNoTracking().Select(s => new { s.AddonId, s.ExternalId }).ToListAsync(Ct)).Select(s => (s.AddonId, s.ExternalId)));
        Assert.Equal(["e1"], await db.FeedEntries.AsNoTracking().Select(e => e.ExternalId).ToListAsync(Ct));
    }
}
