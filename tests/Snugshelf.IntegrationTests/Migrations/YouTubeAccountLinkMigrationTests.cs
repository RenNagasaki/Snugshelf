using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Notifications;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Migrations;

/// <summary>
/// Migration <c>ReplaceYouTubeFollowsWithAccountLinks</c> (D164, work package criterion "Migration") on both providers:
/// follows, channels, cached videos and the API key go, every <c>youtube-video</c> notification goes (its payload has no
/// channel and the user has no link yet), the watched states stay and get <c>UpdatedAt</c> = the migration time, other
/// notifications stay, and the new tables start empty.
/// </summary>
public sealed class YouTubeAccountLinkMigrationTests(PostgresFixture postgres)
{
    private const string Migration = "_ReplaceYouTubeFollowsWithAccountLinks";

    private static readonly DateTimeOffset T0 = new(2026, 12, 16, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Up_drops_follows_and_old_notifications_and_keeps_watched_states(DatabaseKind kind)
    {
        // Empty: the test rolls the migration back and applies it again on its own rows.
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();
        var user = new User { Name = "Anna", NameKey = "ANNA", CreatedAt = T0 };
        var library = new Library { Name = "YouTube", Type = LibraryTypeNames.YouTube, CreatedAt = T0 };
        var (channel, follow) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync(Ct);
            db.Users.Add(user);
            db.Libraries.Add(library);
            await db.SaveChangesAsync(Ct);
            var migrations = db.Database.GetMigrations().ToList();
            var before = migrations[migrations.FindIndex(m => m.EndsWith(Migration, StringComparison.Ordinal)) - 1];
            Assert.EndsWith("_AddPeopleThemeLanguages", before, StringComparison.Ordinal);
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);

            await OldSchemaRows.InsertAsync(db, kind, "YouTubeChannel", new Dictionary<string, object>
            {
                ["Id"] = channel, ["ChannelId"] = "UCaaaaaaaaaaaaaaaaaaaaaa", ["Title"] = "Werkstatt", ["FailedRuns"] = 0,
            }, Ct);
            await OldSchemaRows.InsertAsync(db, kind, "YouTubeFollow", new Dictionary<string, object>
            {
                ["Id"] = follow, ["UserId"] = user.Id, ["LibraryId"] = library.Id, ["YouTubeChannelId"] = channel, ["CreatedAt"] = T0,
            }, Ct);
            await OldSchemaRows.InsertAsync(db, kind, "YouTubeVideo", new Dictionary<string, object>
            {
                ["Id"] = Guid.NewGuid(), ["YouTubeChannelId"] = channel, ["VideoId"] = "AAAAAAAAAA1", ["Title"] = "Regal",
                ["PublishedAt"] = T0, ["FetchedAt"] = T0, ["Unavailable"] = false,
            }, Ct);
            await OldSchemaRows.InsertAsync(db, kind, "YouTubeVideoState", new Dictionary<string, object>
            {
                ["Id"] = Guid.NewGuid(), ["UserId"] = user.Id, ["VideoId"] = "AAAAAAAAAA1", ["WatchedAt"] = T0, ["PositionSeconds"] = 42,
            }, Ct);
            await OldSchemaRows.InsertAsync(db, kind,
            [
                new UserNotification { UserId = user.Id, Kind = NotificationKinds.YouTubeVideo, DedupeKey = "yt:AAAAAAAAAA1", PayloadJson = """{"videoId":"AAAAAAAAAA1"}""", CreatedAt = T0 },
                new UserNotification { UserId = user.Id, Kind = NotificationKinds.Recommendation, DedupeKey = "rec:1", PayloadJson = "{}", CreatedAt = T0 },
            ], Ct);
            await db.Database.ExecuteSqlRawAsync("""UPDATE "ServerSettings" SET "YouTubeApiKeyEncrypted" = 'CfDJ8old'""", Ct);
        }
        var start = DateTimeOffset.UtcNow;
        await using (var db = contexts.CreateDbContext())
            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        var end = DateTimeOffset.UtcNow;

        await using var check = contexts.CreateDbContext();
        foreach (var dropped in new[] { "YouTubeChannel", "YouTubeFollow", "YouTubeVideo" })
            Assert.Empty(await OldSchemaRows.ColumnsAsync(check, kind, dropped, Ct));
        Assert.DoesNotContain("YouTubeApiKeyEncrypted", await OldSchemaRows.ColumnsAsync(check, kind, "ServerSettings", Ct));
        Assert.Equal([NotificationKinds.Recommendation], await check.UserNotifications.Select(n => n.Kind).ToListAsync(Ct));
        var state = await check.FeedEntryStates.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((user.Id, TransitionalFeeds.YouTubeSourceKind, "AAAAAAAAAA1", T0, 42), (state.UserId, state.SourceKind, state.ExternalId, state.WatchedAt, state.PositionSeconds));
        // The migration time comes from the database clock, which may run a little apart from this machine's.
        Assert.InRange(state.UpdatedAt, start - TimeSpan.FromMinutes(5), end + TimeSpan.FromMinutes(5));
        Assert.Equal(0, state.UpdatedAt.Ticks % TimeSpan.TicksPerMicrosecond);
        Assert.Equal((0, 0, 0), (await check.YouTubeAccountLinks.CountAsync(Ct), await check.YouTubeChannelMutes.CountAsync(Ct), await check.YouTubeSeenVideos.CountAsync(Ct)));
    }
}
