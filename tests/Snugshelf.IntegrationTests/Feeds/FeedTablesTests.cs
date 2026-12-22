using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Feeds;

/// <summary>
/// The neutral feed tables (ADDONS.md 6.3, work package neutral core tables, scope 1 and 8): a <see cref="FeedFollow"/>
/// goes with its library and its user and blocks deleting its source (D172), entries go with their source, follows and
/// entries are unique, and
/// the user deletion removes the user's follows and feed entry states of every source kind. Both providers.
/// </summary>
public sealed class FeedTablesTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> LibraryAsync(ItemHost host, string name)
    {
        var response = await host.SendAsync(HttpMethod.Post, "/libraries", new { name, type = LibraryTypeNames.YouTube, folders = Array.Empty<string>() });
        return (await host.ReadAsync<LibraryView>(response, HttpStatusCode.Created)).Id;
    }

    private static FeedSource Source(string externalId) => new() { AddonId = "x.y", ExternalId = externalId, Title = "Source " + externalId };

    private static FeedFollow Follow(Guid user, Guid library, Guid source) => new() { UserId = user, LibraryId = library, FeedSourceId = source, CreatedAt = T0 };

    private static FeedEntry Entry(Guid source, string externalId) =>
        new() { FeedSourceId = source, ExternalId = externalId, Title = "Entry " + externalId, PublishedAt = T0, FetchedAt = T0 };

    private static async Task<(Guid A, Guid B)> SourcesAsync(ItemHost host)
    {
        var a = Source("a");
        var b = Source("b");
        await using var db = await host.ContextAsync();
        db.FeedSources.AddRange(a, b);
        await db.SaveChangesAsync(Ct);
        return (a.Id, b.Id);
    }

    private static async Task AddAsync(ItemHost host, params object[] rows)
    {
        await using var db = await host.ContextAsync();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<List<(Guid UserId, Guid LibraryId, Guid FeedSourceId)>> FollowsAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        var rows = await db.FeedFollows.AsNoTracking().Select(f => new { f.UserId, f.LibraryId, f.FeedSourceId }).ToListAsync(Ct);
        return [.. rows.Select(r => (r.UserId, r.LibraryId, r.FeedSourceId)).Order()];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_library_deletes_its_follows(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var gone = await LibraryAsync(host, "Gone");
        var kept = await LibraryAsync(host, "Kept");
        var user = await host.AddUserAsync();
        var (a, _) = await SourcesAsync(host);
        await AddAsync(host, Follow(user, gone, a), Follow(user, kept, a));

        var accepted = await host.ReadAsync<JobAccepted>(await host.SendAsync(HttpMethod.Delete, $"/libraries/{gone}"), HttpStatusCode.Accepted);
        await host.WaitForJobAsync(accepted.JobId);

        Assert.Equal([(user, kept, a)], await FollowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_source_with_a_follow_is_refused_and_one_without_follows_takes_its_entries(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await LibraryAsync(host, "Feeds");
        var user = await host.AddUserAsync();
        var (a, b) = await SourcesAsync(host);
        await AddAsync(host, Follow(user, library, a), Follow(user, library, b), Entry(a, "e1"), Entry(a, "e2"), Entry(b, "e1"));

        Exception refused;
        await using (var db = await host.ContextAsync())
            refused = await Assert.ThrowsAnyAsync<Exception>(() => db.FeedSources.Where(s => s.Id == a).ExecuteDeleteAsync(Ct));
        var expected = new[] { (user, library, a), (user, library, b) }.Order().ToList();
        var allEntries = new[] { (a, "e1"), (a, "e2"), (b, "e1") }.Order().ToList();
        var followsAfterRefusal = await FollowsAsync(host);
        var entriesAfterRefusal = await EntriesAsync(host);
        await using (var db = await host.ContextAsync())
        {
            Assert.Equal(1, await db.FeedFollows.Where(f => f.FeedSourceId == a).ExecuteDeleteAsync(Ct));
            Assert.Equal(1, await db.FeedSources.Where(s => s.Id == a).ExecuteDeleteAsync(Ct));
        }

        Assert.True(host.Host.Services.GetRequiredService<IDatabaseProvider>().IsForeignKeyViolation(refused));
        Assert.Equal(expected, followsAfterRefusal);
        Assert.Equal(allEntries, entriesAfterRefusal);
        Assert.Equal([(user, library, b)], await FollowsAsync(host));
        Assert.Equal([(b, "e1")], await EntriesAsync(host));
    }

    private static async Task<List<(Guid FeedSourceId, string ExternalId)>> EntriesAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        var rows = await db.FeedEntries.AsNoTracking().Select(e => new { e.FeedSourceId, e.ExternalId }).ToListAsync(Ct);
        return [.. rows.Select(r => (r.FeedSourceId, r.ExternalId)).Order()];
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_deletes_the_users_follows_and_feed_entry_states_of_every_source_kind(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await LibraryAsync(host, "Feeds");
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var (a, b) = await SourcesAsync(host);
        await AddAsync(host, Follow(user, library, a), Follow(user, library, b), Follow(other, library, a),
            new FeedEntryState { UserId = user, SourceKind = TransitionalFeeds.YouTubeSourceKind, ExternalId = "AAAAAAAAAA1", UpdatedAt = T0 },
            new FeedEntryState { UserId = user, SourceKind = "x.y", ExternalId = "e1", UpdatedAt = T0 },
            new FeedEntryState { UserId = other, SourceKind = "x.y", ExternalId = "e1", UpdatedAt = T0 });

        var deleted = await host.SendAsync(HttpMethod.Delete, $"/users/{user}?purgeHistory=false");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal([(other, library, a)], await FollowsAsync(host));
        await using var check = await host.ContextAsync();
        Assert.Equal([(other, "x.y", "e1")], (await check.FeedEntryStates.AsNoTracking().Select(s => new { s.UserId, s.SourceKind, s.ExternalId }).ToListAsync(Ct))
            .Select(s => (s.UserId, s.SourceKind, s.ExternalId)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_follow_of_the_same_user_library_and_source_is_refused(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await LibraryAsync(host, "Feeds");
        var otherLibrary = await LibraryAsync(host, "Other");
        var user = await host.AddUserAsync();
        var other = await host.AddUserAsync();
        var (a, b) = await SourcesAsync(host);
        await AddAsync(host, Follow(user, library, a));

        await AddAsync(host, Follow(user, library, b), Follow(user, otherLibrary, a), Follow(other, library, a));
        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(host, Follow(user, library, a)));

        Assert.Equal([.. new[] { (user, library, a), (user, library, b), (user, otherLibrary, a), (other, library, a) }.Order()], await FollowsAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_second_entry_with_the_same_source_and_external_id_is_refused(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (a, b) = await SourcesAsync(host);
        await AddAsync(host, Entry(a, "e1"));

        await AddAsync(host, Entry(a, "e2"), Entry(b, "e1"));
        await Assert.ThrowsAsync<DbUpdateException>(() => AddAsync(host, Entry(a, "e1")));

        await using var check = await host.ContextAsync();
        var rows = await check.FeedEntries.AsNoTracking().Select(e => new { e.FeedSourceId, e.ExternalId }).ToListAsync(Ct);
        Assert.Equal([.. new[] { (a, "e1"), (a, "e2"), (b, "e1") }.Order()], rows.Select(e => (e.FeedSourceId, e.ExternalId)).Order());
    }
}
