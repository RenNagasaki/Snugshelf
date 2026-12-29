using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.YouTube;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.Addons.YouTubeUpgrade;

/// <summary>
/// The retention of the real addon through the host's housekeeping job with more links than one call handles (50) and more
/// old watched states than one batch deletes (500). Both providers.
/// </summary>
public sealed class YouTubeRetentionTests(PostgresFixture postgres)
{
    private const int Links = 120;

    private const int OldStates = 1100;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static YouTubeStoredLink Link(DateTimeOffset? needsRelinkSince = null) => new(Guid.CreateVersion7(), "UCownownownownownownownw", "Mein Kanal", Start.AddDays(-40),
        Start.AddDays(-40), FakeYouTube.ClientId, needsRelinkSince is null ? LinkStates.Active : LinkStates.NeedsRelink,
        needsRelinkSince is null ? null : YouTubeCodes.GrantRevoked, Start.AddDays(-40), needsRelinkSince);

    private static async Task<Dictionary<Guid, string>> LinksAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.AddonData.AsNoTracking().Where(d => d.AddonId == YouTubeStoreLayout.AddonId && d.Key == YouTubeStoreLayout.LinkKey)
            .ToDictionaryAsync(d => d.UserId!.Value, d => d.Value, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task One_night_reaches_every_link_and_every_old_state(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube());
        List<Guid> users;
        await using (var db = await host.ContextAsync())
        {
            db.Users.AddRange(Enumerable.Range(0, Links).Select(i => new User { Name = $"many{i}", NameKey = $"many{i}", Role = UserRole.User, CreatedAt = Start }));
            await db.SaveChangesAsync(Ct);
            users = await db.Users.Where(u => u.Name.StartsWith("many")).OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(Ct);
        }
        // Behind the first call: two over the limit of 30 days, one a day before it.
        var (brokenLong, brokenShort, brokenLast) = (users[60], users[61], users[^1]);
        await using (var db = await host.ContextAsync())
        {
            foreach (var user in users)
            {
                Add(user, YouTubeStoreLayout.LinkKey, YouTubeStoreLayout.Serialize(Link(
                    user == brokenLong || user == brokenLast ? Start.AddDays(-31) : user == brokenShort ? Start.AddDays(-29) : null)));
                Add(user, YouTubeStoreLayout.SeenKey(ChannelA), JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, DateTimeOffset>>
                {
                    [ChannelA] = new() { [Video(1)] = Start.AddDays(-31), [Video(2)] = Start.AddDays(-29) },
                }));
            }
            foreach (var user in new[] { users[0], brokenLong, brokenShort, brokenLast })
            {
                Add(user, YouTubeStoreLayout.MutesKey,
                    JsonSerializer.Serialize(new Dictionary<string, DateTimeOffset> { [ChannelA] = Start.AddDays(-35), [ChannelB] = Start.AddDays(-35) }));
            }
            db.FeedEntryStates.AddRange(Enumerable.Range(0, OldStates).Select(i => State(users[i % Links], Video(i), 181)));
            db.FeedEntryStates.AddRange(State(users[0], "young", 179), State(users[0], "other", 181, "org.example.casts"));
            await db.SaveChangesAsync(Ct);

            void Add(Guid user, string key, string json) =>
                db.AddonData.Add(AddonData.Create(YouTubeStoreLayout.AddonId, AddonDataScope.User, key, json, Start.AddDays(-29), userId: user));
        }
        var before = await LinksAsync(host);

        var deleted = await YouTubeBackend.RunRetentionAsync(host);

        Assert.Equal(Links + (2 * 2) + OldStates, deleted);
        Assert.Equal(users.Order().Select(u => (u, Video(2), Start.AddDays(-29))),
            (await YouTubeBackend.SeenAsync(host)).Select(v => (v.UserId, v.VideoId, v.SeenAt)).OrderBy(v => v.UserId));
        Assert.Equal(new[] { users[0], brokenShort }.Order().SelectMany(u => new[] { new StoredMute(u, ChannelA), new StoredMute(u, ChannelB) }),
            (await YouTubeBackend.MutesAsync(host)).OrderBy(m => m.UserId).ThenBy(m => m.ChannelId, StringComparer.Ordinal));
        Assert.Equal([(users[0], "org.example.casts", "other"), (users[0], "snugshelf.youtube", "young")], await RemainingStatesAsync(host));
        foreach (var user in new[] { brokenLong, brokenLast })
            before[user] = YouTubeStoreLayout.Serialize(JsonSerializer.Deserialize<YouTubeStoredLink>(before[user], JsonSerializerOptions.Web)! with { ChannelId = null, Title = null });
        Assert.Equal(before, await LinksAsync(host));
        Assert.Equal(0, await YouTubeBackend.RunRetentionAsync(host));

        static FeedEntryState State(Guid user, string id, int days, string source = "snugshelf.youtube") =>
            new() { UserId = user, SourceKind = source, ExternalId = id, WatchedAt = Start.AddDays(-days), UpdatedAt = Start.AddDays(-days) };
    }

    private static async Task<List<(Guid, string, string)>> RemainingStatesAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return [.. (await db.FeedEntryStates.AsNoTracking().ToListAsync(Ct)).Select(s => (s.UserId, s.SourceKind, s.ExternalId)).Order()];
    }
}
