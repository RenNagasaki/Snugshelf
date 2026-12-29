using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.YouTube;
using Snugshelf.IntegrationTests.Addons.VideoUpgrade;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.FirstPartyData;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Jobs;
using static Snugshelf.IntegrationTests.Addons.FirstPartyData.YouTubeCopyHost;

namespace Snugshelf.IntegrationTests.Addons.FirstPartyData;

/// <summary>
/// The copy of the built-in YouTube data into the store of <c>snugshelf.youtube</c> (work package m8-youtube-addon scope 3
/// and 4). The JSON of the first test is the documented sample of <see cref="YouTubeStoreLayout"/>. Both providers.
/// </summary>
public sealed class YouTubeDataCopyTests(PostgresFixture postgres)
{
    private const string NewKind = "snugshelf.youtube:video";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IAddonSecrets Secrets(ItemHost host) =>
        host.Host.Services.GetRequiredService<AddonRegistry>().Find(YouTubeStoreLayout.AddonId)!.Services.GetRequiredService<IAddonSecrets>();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Link_mutes_seen_ids_and_client_arrive_as_the_documented_rows_and_the_old_ones_stay(DatabaseKind kind)
    {
        using var host = await CreateAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var linkedAt = new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero).AddMicroseconds(123456);
        await host.SetClientAsync(ClientId, host.EncryptedSecret);
        await host.SeedAsync(db =>
        {
            db.YouTubeAccountLinks.Add(host.Link(user, l =>
            {
                l.Id = Guid.Parse("0193d0a0-0000-7000-8000-000000000001");
                (l.LinkedAt, l.FeedBaselineAt) = (linkedAt, linkedAt);
            }));
            db.YouTubeChannelMutes.Add(new YouTubeChannelMute { UserId = user, ChannelId = ChannelA, CreatedAt = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero) });
            db.YouTubeSeenVideos.Add(new YouTubeSeenVideo { UserId = user, VideoId = "video000001", ChannelId = ChannelA, SeenAt = Now.AddMinutes(-30) });
            db.YouTubeSeenVideos.Add(new YouTubeSeenVideo { UserId = user, VideoId = "video000002", ChannelId = ChannelB, SeenAt = Now.AddDays(-30) });
            db.YouTubeSeenVideos.Add(new YouTubeSeenVideo { UserId = user, VideoId = "video000003", ChannelId = ChannelB, SeenAt = Now.AddDays(-30).AddSeconds(-1) });
        });
        var before = await DatabaseRows.ReadAsync(host.Images.Db);

        var secrets = await host.StartAsync(async h =>
            (await Secrets(h).GetForUserAsync(user, "refresh-token", Ct), await Secrets(h).GetAsync("oauth-client-secret", Ct)));

        var changed = (await DatabaseRows.ReadAsync(host.Images.Db)).ChangesSince(before);
        Assert.Equal((AddonStatus.Loaded, 1), ((await host.StateAsync()).Status, (await host.StateAsync()).StoreSchemaVersion));
        Assert.Equal((Token, ClientSecret), secrets);
        Assert.Equal(new Dictionary<string, string> { ["oauth-client"] = """{"clientId":"client-1.apps.example"}""" }, await host.StoredAsync(null));
        Assert.Equal(new Dictionary<string, string>
        {
            ["link"] = """{"id":"0193d0a0-0000-7000-8000-000000000001","channelId":"UCownownownownownownownw","title":"My channel","""
                + "\"titleRefreshedAt\":\"2026-12-15T20:00:00+00:00\",\"feedBaselineAt\":\"2026-12-01T08:30:00.123456+00:00\","
                + "\"clientIdAtLink\":\"client-1.apps.example\",\"state\":\"active\",\"reason\":null,"
                + "\"linkedAt\":\"2026-12-01T08:30:00.123456+00:00\",\"needsRelinkSince\":null}",
            ["mutes"] = """{"UCaaaaaaaaaaaaaaaaaaaaaa":"2026-12-02T10:00:00+00:00"}""",
            ["seen/8"] = """{"UCaaaaaaaaaaaaaaaaaaaaaa":{"video000001":"2026-12-16T19:30:00+00:00"}}""",
            ["seen/e"] = """{"UCbbbbbbbbbbbbbbbbbbbbbb":{"video000002":"2026-11-16T20:00:00+00:00"}}""",
        }, await host.StoredAsync(user));
        Assert.DoesNotContain(changed, c => c.StartsWith("YouTube", StringComparison.Ordinal) || c.StartsWith("ServerSettings ", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Links_of_more_than_one_batch_all_arrive(DatabaseKind kind)
    {
        using var host = await CreateAsync(kind, postgres);
        var users = Enumerable.Range(0, 205).Select(i => new User { Name = $"many{i}", NameKey = $"many{i}", Role = UserRole.User, CreatedAt = Now }).ToList();
        await host.SeedAsync(db => db.Users.AddRange(users));
        var links = users.Select(u => host.Link(u.Id)).ToList();
        await host.SeedAsync(db => db.YouTubeAccountLinks.AddRange(links));

        await host.StartAsync(_ => Task.FromResult(0));

        await using var check = host.Context();
        var stored = await check.AddonData.AsNoTracking().Where(d => d.Key == "link").ToDictionaryAsync(d => d.UserId!.Value, d => d.Value, Ct);
        Assert.Equal(links.ToDictionary(l => l.UserId, l => (Guid?)l.Id), stored.ToDictionary(s => s.Key, s => YouTubeStoreLayout.LinkId(s.Value)));
        Assert.Equal(205, await check.AddonData.CountAsync(d => d.Key == "$secret:refresh-token", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unreadable_token_or_secret_needs_a_new_consent_or_client_and_never_shows_in_the_log(DatabaseKind kind)
    {
        using var host = await CreateAsync(kind, postgres);
        var (active, relink, readable) = (await host.AddUserAsync(), await host.AddUserAsync(), await host.AddUserAsync());
        await host.SetClientAsync(ClientId, "unreadable-secret-value");
        await host.SeedAsync(db =>
        {
            db.YouTubeAccountLinks.Add(host.Link(active, l => l.RefreshTokenEncrypted = "unreadable-token-value"));
            db.YouTubeAccountLinks.Add(host.Link(relink, l => (l.RefreshTokenEncrypted, l.State, l.RelinkReason, l.NeedsRelinkSince) =
                (host.EncryptedSecret, YouTubeAccountLink.NeedsRelink, "youtube.client_changed", Now.AddDays(-5))));
            db.YouTubeAccountLinks.Add(host.Link(readable, l => (l.State, l.RelinkReason, l.NeedsRelinkSince) =
                (YouTubeAccountLink.NeedsRelink, "youtube.grant_revoked", Now.AddDays(-4))));
        });

        var (tokens, secret, logs) = await host.StartAsync(async h => (
            new[] { await Secrets(h).GetForUserAsync(active, "refresh-token", Ct), await Secrets(h).GetForUserAsync(relink, "refresh-token", Ct),
                await Secrets(h).GetForUserAsync(readable, "refresh-token", Ct) },
            await Secrets(h).GetAsync("oauth-client-secret", Ct),
            h.Host.Logs.RenderedWithProperties().ToList()));

        Assert.Equal([null, null, Token], tokens);
        Assert.Null(secret);
        Assert.Equal(("needs-relink", "youtube.token_unreadable", Now), await RelinkAsync(host, active));
        Assert.Equal(("needs-relink", "youtube.token_unreadable", Now.AddDays(-5)), await RelinkAsync(host, relink));
        Assert.Equal(("needs-relink", "youtube.grant_revoked", Now.AddDays(-4)), await RelinkAsync(host, readable));
        Assert.Equal("""{"clientId":"client-1.apps.example"}""", (await host.StoredAsync(null))["oauth-client"]);
        Assert.Single(logs, l => l.StartsWith("2 YouTube links need a new consent", StringComparison.Ordinal));
        Assert.Single(logs, l => l.StartsWith("The stored client secret of YouTube cannot be decrypted", StringComparison.Ordinal));
        Assert.DoesNotContain(logs, l => l.Contains(Token, StringComparison.Ordinal) || l.Contains("unreadable-", StringComparison.Ordinal)
            || l.Contains(host.EncryptedToken, StringComparison.Ordinal) || l.Contains(host.EncryptedSecret, StringComparison.Ordinal));
    }

    private static async Task<(string? State, string? Reason, DateTimeOffset Since)> RelinkAsync(YouTubeCopyHost host, Guid user)
    {
        using var link = JsonDocument.Parse((await host.StoredAsync(user))["link"]);
        return (link.RootElement.GetProperty("state").GetString(), link.RootElement.GetProperty("reason").GetString(),
            link.RootElement.GetProperty("needsRelinkSince").GetDateTimeOffset());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Notifications_switches_and_queued_jobs_move_to_the_new_names(DatabaseKind kind)
    {
        using var host = await CreateAsync(kind, postgres);
        var off = await host.AddUserAsync("""{"off":["recommendation","youtube-video"]}""");
        var on = await host.AddUserAsync("""{"off":["recommendation"]}""");
        var read = Notification(on, "video000001");
        read.ReadAt = Now.AddHours(-1);
        var deleted = Notification(on, "video000002");
        deleted.DeletedAt = Now.AddMinutes(-20);
        var (old, taken) = (Notification(on, "video000003"), Notification(on, "video000003", NewKind));
        var other = Notification(on, "video000001", "recommendation");
        var queued = new Job { Kind = "youtube-feeds", State = JobState.Queued, CreatedAt = Now.AddMinutes(-3) };
        var done = new Job { Kind = "youtube-feeds", State = JobState.Succeeded, CreatedAt = Now.AddHours(-3), FinishedAt = Now.AddHours(-2) };
        await host.SeedAsync(db =>
        {
            db.UserNotifications.AddRange(read, deleted, old, taken, other);
            db.Jobs.AddRange(queued, done);
        });

        await host.StartAsync(_ => Task.FromResult(0));

        await using var check = host.Context();
        var rows = (await check.UserNotifications.AsNoTracking().Where(n => n.UserId == on).ToListAsync(Ct))
            .ToDictionary(n => n.Id, n => (n.Kind, n.DedupeKey, n.ReadAt, n.DeletedAt));
        Assert.Equal(new Dictionary<Guid, (string, string, DateTimeOffset?, DateTimeOffset?)>
        {
            [read.Id] = (NewKind, "yt:video000001", Now.AddHours(-1), null),
            [deleted.Id] = (NewKind, "yt:video000002", null, Now.AddMinutes(-20)),
            [taken.Id] = (NewKind, "yt:video000003", null, null),
            [other.Id] = ("recommendation", "yt:video000001", null, null),
        }, rows);
        var prefs = await check.Users.Where(u => u.Id == off || u.Id == on).ToDictionaryAsync(u => u.Id, u => u.NotificationPrefs, Ct);
        Assert.Equal("""{"off":["recommendation","youtube-video","snugshelf.youtube:video"]}""", prefs[off]);
        Assert.Equal("""{"off":["recommendation"]}""", prefs[on]);
        var jobs = await check.Jobs.AsNoTracking().Where(j => j.Kind == "youtube-feeds").ToDictionaryAsync(j => j.Id, j => (j.State, j.Error, j.FinishedAt), Ct);
        Assert.Equal((JobState.Interrupted, JobErrors.Restarted, Now), jobs[queued.Id]);
        Assert.Equal((JobState.Succeeded, null, Now.AddHours(-2)), jobs[done.Id]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_seen_row_over_the_value_limit_keeps_the_newest_entries_and_says_so(DatabaseKind kind)
    {
        using var host = await CreateAsync(kind, postgres);
        var user = await host.AddUserAsync();
        await host.SeedAsync(db =>
        {
            db.YouTubeAccountLinks.Add(host.Link(user));
            db.YouTubeSeenVideos.AddRange(Enumerable.Range(0, 6500)
                .Select(i => new YouTubeSeenVideo { UserId = user, VideoId = $"vid{i:D8}", ChannelId = ChannelA, SeenAt = Now.AddSeconds(-i) }));
        });

        var logs = await host.StartAsync(h => Task.FromResult(h.Host.Logs.RenderedWithProperties().ToList()));

        // 31 characters around the entries of the one channel and 42 per entry, less the last comma: 6240 fit into 262144.
        var json = (await host.StoredAsync(user))["seen/8"];
        using var row = JsonDocument.Parse(json);
        var videos = row.RootElement.GetProperty(ChannelA).EnumerateObject().Select(v => v.Name).ToList();
        Assert.Equal(6240 * 42 + 30, json.Length);
        Assert.Equal(Enumerable.Range(0, 6240).Select(i => $"vid{i:D8}"), videos);
        Assert.Single(logs, l => l.StartsWith("260 of the oldest YouTube mutes and seen videos were left out", StringComparison.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_copy_that_fails_leaves_every_row_and_the_next_start_repeats_it_once(DatabaseKind kind)
    {
        using var host = await CreateAsync(kind, postgres);
        var user = await host.AddUserAsync("""{"off":["youtube-video"]}""");
        await host.SetClientAsync(ClientId, host.EncryptedSecret);
        await host.SeedAsync(db =>
        {
            db.YouTubeAccountLinks.Add(host.Link(user));
            db.YouTubeChannelMutes.Add(new YouTubeChannelMute { UserId = user, ChannelId = ChannelA, CreatedAt = Now });
            db.UserNotifications.Add(Notification(user, "video000001"));
            db.Jobs.Add(new Job { Kind = "youtube-video-check", State = JobState.WaitingForApproval, CreatedAt = Now });
        });
        var before = await DatabaseRows.ReadAsync(host.Images.Db);

        await host.StartAsync(_ => Task.FromResult(0), s =>
        {
            s.RemoveAll<IFirstPartyDataCopy>();
            s.AddSingleton<YouTubeDataCopy>();
            s.AddSingleton<IFirstPartyDataCopy, FailingYouTubeCopy>();
        });
        var failed = await host.StateAsync();
        var afterFailure = (await DatabaseRows.ReadAsync(host.Images.Db)).ChangesSince(before);
        await host.StartAsync(_ => Task.FromResult(0));
        var copied = await DatabaseRows.ReadAsync(host.Images.Db);
        await host.StartAsync(_ => Task.FromResult(0));
        var afterSecond = (await DatabaseRows.ReadAsync(host.Images.Db)).ChangesSince(copied);

        string[] untouched = ["AddonData", "Job", "ServerSettings", "UserNotification", "YouTubeAccountLink", "YouTubeChannelMute", "YouTubeSeenVideo"];
        Assert.Equal((AddonStatus.Failed, 0), (failed.Status, failed.StoreSchemaVersion));
        Assert.DoesNotContain(afterFailure, c => untouched.Contains(c.Split(' ')[0]));
        Assert.Contains("User -0 +1", afterFailure);
        Assert.Equal(["link", "mutes"], (await host.StoredAsync(user)).Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(afterSecond, c => untouched.Contains(c.Split(' ')[0]));
        Assert.Contains("User -0 +1", afterSecond);
    }

    private sealed class FailingYouTubeCopy(YouTubeDataCopy copy) : IFirstPartyDataCopy
    {
        public string AddonId => copy.AddonId;

        public int LayoutVersion => copy.LayoutVersion;

        public async Task CopyAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
        {
            await copy.CopyAsync(db, cancellationToken);
            throw new InvalidOperationException("The test fails the copy.");
        }
    }
}
