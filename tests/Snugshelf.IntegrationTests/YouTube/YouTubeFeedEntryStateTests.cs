using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// YouTube watched states on the neutral <see cref="FeedEntryState"/> (work package neutral core tables, scope 8): the
/// API writes and reads rows of source kind <see cref="YouTubeBackend.SourceKind"/> only; unlink, housekeeping
/// and the export leave rows of another source kind alone. Both providers.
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

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_state_put_writes_a_youtube_feed_entry_state_and_the_feed_reads_only_that_source_kind(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Eins", Start.AddHours(-2)), ("AAAAAAAAAA2", "Zwei", Start.AddHours(-1)));
        await using var scene = await LinkedSceneAsync(kind, postgres, fake);
        var (host, user) = (scene.Host, scene.User);
        await SeedAsync(host, State(user, OtherKind, "AAAAAAAAAA1", Start.AddDays(-3), Start.AddDays(-3), 5),
            State(user, OtherKind, "AAAAAAAAAA2", Start.AddDays(-3), Start.AddDays(-3), 7));
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromMinutes(5));

        var put = await scene.SendAsync(HttpMethod.Put, "/videos/AAAAAAAAAA1/state", new { watched = true, positionSeconds = 42 });
        var feed = await scene.GetAsync<FeedPageAnswer>("/videos");

        Assert.Equal(new VideoStateAnswer("AAAAAAAAAA1", true, 42), await host.ReadAsync<VideoStateAnswer>(put));
        Assert.Equal([("AAAAAAAAAA2", false, (int?)null), ("AAAAAAAAAA1", true, 42)], feed.Items.Select(v => (v.VideoId, v.Watched, v.PositionSeconds)));
        await using var db = await host.ContextAsync();
        var written = await db.FeedEntryStates.AsNoTracking().SingleAsync(s => s.SourceKind == YouTubeBackend.SourceKind, Ct);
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
        await using var scene = await LinkedSceneAsync(kind, postgres, fake);
        var (host, user) = (scene.Host, scene.User);
        var other = await UserAsync(host, scene.Library);
        await SeedAsync(host, State(user, YouTubeBackend.SourceKind, "AAAAAAAAAA1", Start), State(user, OtherKind, "AAAAAAAAAA1", Start),
            State(other, YouTubeBackend.SourceKind, "AAAAAAAAAA1", Start));

        var unlink = await host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user);

        Assert.Equal(HttpStatusCode.NoContent, unlink.StatusCode);
        var expected = new[] { (user, OtherKind, "AAAAAAAAAA1"), (other, YouTubeBackend.SourceKind, "AAAAAAAAAA1") }.OrderBy(r => r.Item1).ToList();
        Assert.Equal(expected, await StatesAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Housekeeping_deletes_youtube_states_older_than_180_days_and_keeps_other_source_kinds(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        await using var host = await StartAsync(kind, postgres, fake);
        var user = await UserAsync(host);
        await SeedAsync(host, State(user, YouTubeBackend.SourceKind, "old0000000a", Start.AddDays(-181)),
            State(user, YouTubeBackend.SourceKind, "young000000", Start.AddDays(-179)), State(user, OtherKind, "old0000000a", Start.AddDays(-181)));

        var deleted = await YouTubeBackend.RunRetentionAsync(host);

        Assert.Equal(1, deleted);
        Assert.Equal([(user, YouTubeBackend.SourceKind, "young000000"), (user, OtherKind, "old0000000a")], await StatesAsync(host));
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
            State(user, YouTubeBackend.SourceKind, "BBBBBBBBBB2", Start.AddHours(-1), position: 90),
            State(user, YouTubeBackend.SourceKind, "AAAAAAAAAA1", Start, Start.AddMinutes(-10), 610),
            State(user, OtherKind, "AAAAAAAAAA0", Start, Start, 1),
            State(other, YouTubeBackend.SourceKind, "CCCCCCCCCC3", Start, Start, 2));

        var response = await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user);
        var states = YouTubeBackend.ExportedStates(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string Time(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
        var expected = new JsonArray(
            new JsonObject { ["videoId"] = "AAAAAAAAAA1", ["watchedAt"] = Time(Start.AddMinutes(-10)), ["positionSeconds"] = 610, ["updatedAt"] = Time(Start) },
            new JsonObject { ["videoId"] = "BBBBBBBBBB2", ["watchedAt"] = null, ["positionSeconds"] = 90, ["updatedAt"] = Time(Start.AddHours(-1)) });
        Assert.True(JsonNode.DeepEquals(expected, states), states.ToJsonString());
    }
}
