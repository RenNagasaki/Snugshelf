using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Integrations.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// YouTube watched states on the neutral <see cref="FeedEntryState"/> (work package neutral core tables, scope 8): the
/// API writes and reads rows of source kind <see cref="TransitionalFeeds.YouTubeSourceKind"/> only; unlink, housekeeping
/// and the export part <c>youTube</c> leave rows of another source kind alone. Both providers.
/// </summary>
public sealed class YouTubeFeedEntryStateTests(PostgresFixture postgres)
{
    private const string OtherKind = "x.y";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FeedEntryState State(Guid user, string kind, string externalId, DateTimeOffset updatedAt, DateTimeOffset? watchedAt = null, int? position = null) =>
        new() { UserId = user, SourceKind = kind, ExternalId = externalId, UpdatedAt = updatedAt, WatchedAt = watchedAt, PositionSeconds = position };

    private static async Task SeedAsync(ItemHost host, params FeedEntryState[] states)
    {
        await using var db = await host.ContextAsync();
        db.FeedEntryStates.AddRange(states);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<List<(Guid UserId, string SourceKind, string ExternalId)>> RowsAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        var rows = await db.FeedEntryStates.AsNoTracking().Select(s => new { s.UserId, s.SourceKind, s.ExternalId }).ToListAsync(Ct);
        return [.. rows.Select(r => (r.UserId, r.SourceKind, r.ExternalId)).OrderBy(r => r.UserId).ThenBy(r => r.SourceKind, StringComparer.Ordinal)
            .ThenBy(r => r.ExternalId, StringComparer.Ordinal)];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_state_put_writes_a_youtube_feed_entry_state_and_the_feed_reads_only_that_source_kind(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Eins", Start.AddHours(-2)), ("AAAAAAAAAA2", "Zwei", Start.AddHours(-1)));
        var clock = Clock();
        await using var host = await StartAsync(kind, postgres, fake, clock);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start.AddDays(-1));
        await SeedAsync(host, State(user, OtherKind, "AAAAAAAAAA1", Start.AddDays(-3), Start.AddDays(-3), 5),
            State(user, OtherKind, "AAAAAAAAAA2", Start.AddDays(-3), Start.AddDays(-3), 7));
        clock.Advance(TimeSpan.FromMinutes(5));

        var put = await host.SendAsync(HttpMethod.Put, $"/youtube/libraries/{library.Id}/videos/AAAAAAAAAA1/state", new { watched = true, positionSeconds = 42 }, user);
        var feed = await host.ReadAsync<YouTubeFeedPage>(await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}/videos", userId: user));

        Assert.Equal(new YouTubeVideoStateView("AAAAAAAAAA1", true, 42), await host.ReadAsync<YouTubeVideoStateView>(put));
        Assert.Equal([("AAAAAAAAAA2", false, (int?)null), ("AAAAAAAAAA1", true, 42)], feed.Items.Select(v => (v.VideoId, v.Watched, v.PositionSeconds)));
        await using var db = await host.ContextAsync();
        var written = await db.FeedEntryStates.AsNoTracking().SingleAsync(s => s.SourceKind == TransitionalFeeds.YouTubeSourceKind, Ct);
        Assert.Equal((user, "snugshelf.youtube", "AAAAAAAAAA1", (DateTimeOffset?)Start.AddMinutes(5), (int?)42, Start.AddMinutes(5)),
            (written.UserId, written.SourceKind, written.ExternalId, written.WatchedAt, written.PositionSeconds, written.UpdatedAt));
        var other = await db.FeedEntryStates.AsNoTracking().Where(s => s.SourceKind == OtherKind).OrderBy(s => s.ExternalId).ToListAsync(Ct);
        Assert.Equal([("AAAAAAAAAA1", 5, Start.AddDays(-3)), ("AAAAAAAAAA2", 7, Start.AddDays(-3))],
            other.Select(s => (s.ExternalId, s.PositionSeconds!.Value, s.UpdatedAt)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unlink_deletes_the_users_youtube_states_and_keeps_states_of_another_source_kind(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        var other = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start);
        await SeedAsync(host, State(user, TransitionalFeeds.YouTubeSourceKind, "AAAAAAAAAA1", Start), State(user, OtherKind, "AAAAAAAAAA1", Start),
            State(other, TransitionalFeeds.YouTubeSourceKind, "AAAAAAAAAA1", Start));

        var unlink = await host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user);

        Assert.Equal(HttpStatusCode.NoContent, unlink.StatusCode);
        var expected = new[] { (user, OtherKind, "AAAAAAAAAA1"), (other, TransitionalFeeds.YouTubeSourceKind, "AAAAAAAAAA1") }.OrderBy(r => r.Item1).ToList();
        Assert.Equal(expected, await RowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Housekeeping_deletes_youtube_states_older_than_180_days_and_keeps_other_source_kinds(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        var clock = Clock();
        await using var host = await StartAsync(kind, postgres, fake, clock);
        var user = await UserAsync(host);
        await SeedAsync(host, State(user, TransitionalFeeds.YouTubeSourceKind, "old0000000a", Start.AddDays(-181)),
            State(user, TransitionalFeeds.YouTubeSourceKind, "young000000", Start.AddDays(-179)), State(user, OtherKind, "old0000000a", Start.AddDays(-181)));
        var step = host.Host.Services.GetServices<IHousekeepingStep>().OfType<YouTubeRetentionStep>().Single();

        var deleted = await YouTubeAccountTests.RunAsync(host, step, clock.GetUtcNow());

        Assert.Equal(1, deleted);
        Assert.Equal([(user, TransitionalFeeds.YouTubeSourceKind, "young000000"), (user, OtherKind, "old0000000a")], await RowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_export_part_writes_the_youtube_states_with_their_keys_and_values(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        await using var host = await StartAsync(kind, postgres, fake);
        var user = await UserAsync(host);
        var other = await UserAsync(host);
        await SeedAsync(host,
            State(user, TransitionalFeeds.YouTubeSourceKind, "BBBBBBBBBB2", Start.AddHours(-1), position: 90),
            State(user, TransitionalFeeds.YouTubeSourceKind, "AAAAAAAAAA1", Start, Start.AddMinutes(-10), 610),
            State(user, OtherKind, "AAAAAAAAAA0", Start, Start, 1),
            State(other, TransitionalFeeds.YouTubeSourceKind, "CCCCCCCCCC3", Start, Start, 2));

        var response = await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user);
        var states = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["youTube"]!["states"]!.AsArray();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string Time(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
        var expected = new JsonArray(
            new JsonObject { ["videoId"] = "AAAAAAAAAA1", ["watchedAt"] = Time(Start.AddMinutes(-10)), ["positionSeconds"] = 610, ["updatedAt"] = Time(Start) },
            new JsonObject { ["videoId"] = "BBBBBBBBBB2", ["watchedAt"] = null, ["positionSeconds"] = 90, ["updatedAt"] = Time(Start.AddHours(-1)) });
        Assert.True(JsonNode.DeepEquals(expected, states), states.ToJsonString());
    }
}
