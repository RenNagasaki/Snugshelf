using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// Migration <c>FeedFollowSourceNoAction</c> (D172) on both providers: <c>Up</c> keeps follows, sources and entries and
/// afterwards a followed source cannot be deleted; <c>Down</c> restores the cascade from the source to its follows.
/// </summary>
public sealed class FeedFollowSourceNoActionMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_FeedFollowSourceNoAction";

    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ThisMigration(SnugshelfDbContext db) =>
        db.Database.GetMigrations().Single(m => m.EndsWith(Migration, StringComparison.Ordinal));

    private sealed record Rows(List<Guid> Sources, List<(Guid Source, string Entry)> Entries, List<(Guid User, Guid Library, Guid Source)> Follows);

    private static async Task<Rows> RowsAsync(SnugshelfDbContextFactory contexts)
    {
        await using var db = contexts.CreateDbContext();
        var sources = await db.FeedSources.AsNoTracking().Select(s => s.Id).ToListAsync(Ct);
        var entries = await db.FeedEntries.AsNoTracking().Select(e => new { e.FeedSourceId, e.ExternalId }).ToListAsync(Ct);
        var follows = await db.FeedFollows.AsNoTracking().Select(f => new { f.UserId, f.LibraryId, f.FeedSourceId }).ToListAsync(Ct);
        return new Rows([.. sources.Order()], [.. entries.Select(e => (e.FeedSourceId, e.ExternalId)).Order()],
            [.. follows.Select(f => (f.UserId, f.LibraryId, f.FeedSourceId)).Order()]);
    }

    private static async Task<Exception?> DeleteSourceAsync(SnugshelfDbContextFactory contexts, Guid source)
    {
        await using var db = contexts.CreateDbContext();
        try
        {
            Assert.Equal(1, await db.FeedSources.Where(s => s.Id == source).ExecuteDeleteAsync(Ct));
            return null;
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException)
        {
            return e;
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Up_keeps_the_rows_and_refuses_deleting_a_followed_source_and_Down_restores_the_cascade(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var provider = database.CreateProvider();
        var user = new User { Name = "anna", NameKey = "ANNA", CreatedAt = T0 };
        var library = new Library { Name = "Casts", Type = "casts", CreatedAt = T0 };
        var followed = new FeedSource { AddonId = "x.y", ExternalId = "followed", Title = "Followed" };
        var unfollowed = new FeedSource { AddonId = "x.y", ExternalId = "unfollowed", Title = "Unfollowed" };
        string before;
        await using (var db = contexts.CreateDbContext())
        {
            before = NeutralCoreTablesHarness.MigrationBefore(db, Migration);
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
            db.AddRange(user, library, followed, unfollowed);
            db.FeedFollows.Add(new FeedFollow { UserId = user.Id, LibraryId = library.Id, FeedSourceId = followed.Id, CreatedAt = T0 });
            db.FeedEntries.AddRange(
                new FeedEntry { FeedSourceId = followed.Id, ExternalId = "f1", Title = "F1", PublishedAt = T0, FetchedAt = T0 },
                new FeedEntry { FeedSourceId = unfollowed.Id, ExternalId = "u1", Title = "U1", PublishedAt = T0, FetchedAt = T0 });
            await db.SaveChangesAsync(Ct);
        }
        var seeded = await RowsAsync(contexts);

        await using (var db = contexts.CreateDbContext())
            await db.GetService<IMigrator>().MigrateAsync(ThisMigration(db), cancellationToken: Ct);
        var afterUp = await RowsAsync(contexts);
        var refused = await DeleteSourceAsync(contexts, followed.Id);
        var afterRefusal = await RowsAsync(contexts);

        await using (var db = contexts.CreateDbContext())
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
        var cascaded = await DeleteSourceAsync(contexts, followed.Id);
        var afterDown = await RowsAsync(contexts);

        Assert.Equal(seeded.Sources, afterUp.Sources);
        Assert.Equal(seeded.Entries, afterUp.Entries);
        Assert.Equal(seeded.Follows, afterUp.Follows);
        Assert.NotNull(refused);
        Assert.True(provider.IsForeignKeyViolation(refused));
        Assert.Equal(seeded.Sources, afterRefusal.Sources);
        Assert.Equal(seeded.Entries, afterRefusal.Entries);
        Assert.Equal(seeded.Follows, afterRefusal.Follows);
        Assert.Null(cascaded);
        Assert.Equal([unfollowed.Id], afterDown.Sources);
        Assert.Equal([(unfollowed.Id, "u1")], afterDown.Entries);
        Assert.Empty(afterDown.Follows);
    }
}
