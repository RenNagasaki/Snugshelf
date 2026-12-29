using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Addons.FirstPartyData.YouTubeCopyHost;

namespace Snugshelf.IntegrationTests.Addons.FirstPartyData;

/// <summary>
/// The rows of the previous image after the copy (work package m8-youtube-addon scope 5): the link id check for one user
/// and for all, and the retention one day before and after each limit. The night runs in batches of two rows. Both providers.
/// </summary>
public sealed class YouTubeOldRowsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A user with a link, two mutes, three seen ids, a <c>youtube-video</c> notification and one of another kind.</summary>
    private static async Task<Guid> SeedUserAsync(YouTubeCopyHost host, Action<YouTubeAccountLink>? link = null)
    {
        var user = await host.AddUserAsync();
        await host.SeedAsync(db =>
        {
            db.YouTubeAccountLinks.Add(host.Link(user, link));
            db.YouTubeChannelMutes.AddRange(new[] { ChannelA, ChannelB }.Select(c => new YouTubeChannelMute { UserId = user, ChannelId = c, CreatedAt = Now }));
            db.YouTubeSeenVideos.AddRange(Enumerable.Range(1, 3)
                .Select(i => new YouTubeSeenVideo { UserId = user, VideoId = $"video{i:D6}", ChannelId = ChannelA, SeenAt = Now }));
            db.UserNotifications.Add(Notification(user, "video000001", "recommendation"));
        });
        return user;
    }

    /// <summary>Links, mutes, seen ids, <c>youtube-video</c> and other notifications of the user.</summary>
    private static async Task<(int Links, int Mutes, int Seen, int Old, int Other)> OldAsync(YouTubeCopyHost host, Guid user)
    {
        await using var db = host.Context();
        return (await db.YouTubeAccountLinks.CountAsync(l => l.UserId == user, Ct), await db.YouTubeChannelMutes.CountAsync(m => m.UserId == user, Ct),
            await db.YouTubeSeenVideos.CountAsync(v => v.UserId == user, Ct),
            await db.UserNotifications.CountAsync(n => n.UserId == user && n.Kind == "youtube-video", Ct),
            await db.UserNotifications.CountAsync(n => n.UserId == user && n.Kind != "youtube-video", Ct));
    }

    /// <summary>Replaces the stored <c>link</c> row the way the addon would; <c>null</c> deletes it like an unlink.</summary>
    private static async Task ChangeStoredLinkAsync(YouTubeCopyHost host, Guid user, string? json)
    {
        await using var db = host.Context();
        var row = db.AddonData.Where(d => d.AddonId == "snugshelf.youtube" && d.UserId == user && d.Key == "link");
        Assert.Equal(1, json is null ? await row.ExecuteDeleteAsync(Ct) : await row.ExecuteUpdateAsync(u => u.SetProperty(d => d.Value, json), Ct));
    }

    private static Task<int> ClearAsync(ItemHost host, Guid user) => host.Host.Services.GetRequiredService<YouTubeOldRows>().ClearForUserAsync(user, Ct);

    /// <summary>The housekeeping step as the job runs it: one transaction per call, repeated while more is left.</summary>
    private static async Task<int> NightAsync(ItemHost host)
    {
        var step = host.Host.Services.GetServices<IHousekeepingStep>().OfType<YouTubeOldRowsStep>().Single();
        var deleted = 0;
        HousekeepingStepResult result;
        do
        {
            await using var db = await host.ContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            result = await step.RunAsync(db, new HousekeepingContext(Now), Ct);
            await transaction.CommitAsync(Ct);
            deleted += result.Deleted;
        }
        while (result.More);
        return deleted;
    }

    private static void SmallBatches(IServiceCollection services)
    {
        services.RemoveAll<HousekeepingOptions>();
        services.AddSingleton(new HousekeepingOptions { BatchSize = 2 });
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_check_for_one_user_clears_after_an_unlink_or_relink_and_touches_nobody_else(DatabaseKind kind)
    {
        using var host = await CreateAsync(kind, postgres);
        var (linked, unlinked, relinked) = (await SeedUserAsync(host), await SeedUserAsync(host), await SeedUserAsync(host));

        await host.StartAsync(async h =>
        {
            await host.SeedAsync(db => db.UserNotifications.AddRange(new[] { linked, unlinked, relinked }.Select(u => Notification(u, "video000009"))));
            Assert.Equal(0, await ClearAsync(h, unlinked));
            await ChangeStoredLinkAsync(host, unlinked, null);
            await ChangeStoredLinkAsync(host, relinked, $$"""{"id":"{{Guid.CreateVersion7()}}"}""");

            Assert.Equal(7, await ClearAsync(h, unlinked));
            Assert.Equal((0, 0, 0, 0, 1), await OldAsync(host, unlinked));
            Assert.Equal((1, 2, 3, 1, 1), await OldAsync(host, relinked));
            Assert.Equal(7, await ClearAsync(h, relinked));
            Assert.Equal((0, 0, 0, 0, 1), await OldAsync(host, relinked));
            Assert.Equal(0, await ClearAsync(h, linked));
            Assert.Equal((1, 2, 3, 1, 1), await OldAsync(host, linked));
            Assert.Equal(0, await ClearAsync(h, unlinked));
            return 0;
        });
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_night_repairs_interrupted_requests_of_every_user_also_with_a_later_store_schema(DatabaseKind kind)
    {
        using var host = await CreateAsync(kind, postgres);
        var (linked, unlinked, relinked, halfCleared) = (await SeedUserAsync(host), await SeedUserAsync(host), await SeedUserAsync(host), await SeedUserAsync(host));

        await host.StartAsync(async h =>
        {
            await host.Images.ChangeStateAsync(a => a.StoreSchemaVersion = 2, "snugshelf.youtube");
            await using (var db = host.Context())
            {
                var id = await db.YouTubeAccountLinks.Where(l => l.UserId == linked).Select(l => l.Id).SingleAsync(Ct);
                await ChangeStoredLinkAsync(host, linked, $$"""{"account":{"name":"later schema"},"id":"{{id}}"}""");
                await db.YouTubeAccountLinks.Where(l => l.UserId == halfCleared).ExecuteDeleteAsync(Ct);
            }
            await ChangeStoredLinkAsync(host, unlinked, null);
            await ChangeStoredLinkAsync(host, halfCleared, null);
            await ChangeStoredLinkAsync(host, relinked, $$"""{"id":"{{Guid.CreateVersion7()}}"}""");

            Assert.Equal(6 + 6 + 5, await NightAsync(h));
            Assert.Equal((1, 2, 3, 0, 1), await OldAsync(host, linked));
            Assert.Equal((0, 0, 0, 0, 1), await OldAsync(host, unlinked));
            Assert.Equal((0, 0, 0, 0, 1), await OldAsync(host, relinked));
            Assert.Equal((0, 0, 0, 0, 1), await OldAsync(host, halfCleared));
            Assert.Equal(0, await NightAsync(h));
            return 0;
        }, SmallBatches);
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, "[]")]
    [InlineData(DatabaseKind.Sqlite, "[]")]
    [InlineData(DatabaseKind.Postgres, """{"id":"no guid"}""")]
    [InlineData(DatabaseKind.Sqlite, """{"id":"no guid"}""")]
    [InlineData(DatabaseKind.Postgres, "{\"id\":")]
    [InlineData(DatabaseKind.Sqlite, "{\"id\":")]
    public async Task A_stored_link_that_cannot_be_read_keeps_the_old_rows_with_a_warning(DatabaseKind kind, string stored)
    {
        using var host = await CreateAsync(kind, postgres);
        var user = await SeedUserAsync(host);

        await host.StartAsync(async h =>
        {
            await ChangeStoredLinkAsync(host, user, stored);

            Assert.Equal(0, await ClearAsync(h, user));
            Assert.Equal(0, await NightAsync(h));
            Assert.Equal((1, 2, 3, 0, 1), await OldAsync(host, user));
            Assert.Equal(2, h.Host.Logs.RenderedWithProperties().Count(l => l.StartsWith($"The stored YouTube link of user {user} cannot be read", StringComparison.Ordinal)));
            return 0;
        });
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Before_the_copy_ran_the_check_deletes_nothing(DatabaseKind kind)
    {
        using var host = await CreateAsync(kind, postgres);
        var user = await SeedUserAsync(host);

        await host.StartAsync(async h =>
        {
            await host.Images.ChangeStateAsync(a => a.StoreSchemaVersion = 0, "snugshelf.youtube");
            await ChangeStoredLinkAsync(host, user, null);

            Assert.Equal(0, await ClearAsync(h, user));
            Assert.Equal(0, await NightAsync(h));
            Assert.Equal((1, 2, 3, 0, 1), await OldAsync(host, user));
            return 0;
        });
    }

    [Theory]
    [InlineData(DatabaseKind.Postgres, 0)]
    [InlineData(DatabaseKind.Sqlite, 0)]
    [InlineData(DatabaseKind.Postgres, 1)]
    [InlineData(DatabaseKind.Sqlite, 1)]
    public async Task The_limits_hold_one_day_before_and_after_with_and_without_a_copy(DatabaseKind kind, int storeSchema)
    {
        using var host = await CreateAsync(kind, postgres);
        var (inside, outside) = (Now.AddDays(-29), Now.AddDays(-31));
        var refreshedInside = await SeedUserAsync(host, l => (l.TitleRefreshedAt, l.LinkedAt) = (inside, outside));
        var refreshedOutside = await SeedUserAsync(host, l => (l.TitleRefreshedAt, l.LinkedAt) = (outside, outside));
        var linkedInside = await SeedUserAsync(host, l => (l.TitleRefreshedAt, l.LinkedAt) = (null, inside));
        var linkedOutside = await SeedUserAsync(host, l => (l.TitleRefreshedAt, l.LinkedAt) = (null, outside));
        var relinkInside = await SeedUserAsync(host, l => (l.State, l.NeedsRelinkSince) = (YouTubeAccountLink.NeedsRelink, inside));
        var relinkOutside = await SeedUserAsync(host, l => (l.State, l.NeedsRelinkSince) = (YouTubeAccountLink.NeedsRelink, outside));

        await host.StartAsync(async h =>
        {
            await host.Images.ChangeStateAsync(a => a.StoreSchemaVersion = storeSchema, "snugshelf.youtube");
            await host.SeedAsync(db => db.YouTubeSeenVideos.AddRange(
                new YouTubeSeenVideo { UserId = linkedInside, VideoId = "seen-inside", ChannelId = ChannelB, SeenAt = inside },
                new YouTubeSeenVideo { UserId = linkedInside, VideoId = "seen-outside", ChannelId = ChannelB, SeenAt = outside }));

            Assert.Equal(1 + 2, await NightAsync(h));
            return 0;
        }, SmallBatches);

        await using var check = host.Context();
        var links = await check.YouTubeAccountLinks.AsNoTracking().ToDictionaryAsync(l => l.UserId, l => (l.Title, l.GoogleChannelId), Ct);
        (string?, string?) kept = ("My channel", "UCownownownownownownownw");
        Assert.Equal(kept, links[refreshedInside]);
        Assert.Equal((null, null), links[refreshedOutside]);
        Assert.Equal(kept, links[linkedInside]);
        Assert.Equal((null, null), links[linkedOutside]);
        Assert.Equal(["seen-inside"], await check.YouTubeSeenVideos.Where(v => v.ChannelId == ChannelB).Select(v => v.VideoId).ToListAsync(Ct));
        Assert.Equal((1, 2, 3, 0, 1), await OldAsync(host, relinkInside));
        Assert.Equal((1, 0, 3, 0, 1), await OldAsync(host, relinkOutside));
    }
}
