using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// Rows an image before the addon stored under the old core names stay readable: the notification kind
/// <c>youtube-video</c> as switch and as entry, the job kind <c>youtube-feeds</c> and the three audit kinds. Both providers.
/// </summary>
public sealed class YouTubeOldNamesTests(PostgresFixture postgres)
{
    private const string OldKind = "youtube-video";

    private const string OldJob = "youtube-feeds";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SeedAsync(ItemHost host, params object[] rows)
    {
        await using var db = await host.ContextAsync();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    private static UserNotification Notification(Guid user, string key, string kind, DateTimeOffset createdAt) =>
        new() { UserId = user, Kind = kind, DedupeKey = key, PayloadJson = """{"videoId":"AAAAAAAAAA1"}""", CreatedAt = createdAt };

    private static async Task<JsonElement> GetAsync(ItemHost host, string path, Guid? user = null) =>
        await host.ReadAsync<JsonElement>(await host.SendAsync(HttpMethod.Get, path, userId: user));

    private static List<string> Strings(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_old_switch_stays_stored_through_a_change_and_is_not_offered(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube());
        var user = await UserAsync(host);
        await using (var db = await host.ContextAsync())
        {
            await db.Users.Where(u => u.Id == user)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.NotificationPrefs, """{"off":["youtube-video","recommendation"]}"""), Ct);
        }

        var before = await GetAsync(host, "/users/me/notification-prefs", user);
        var refused = await host.SendAsync(HttpMethod.Put, "/users/me/notification-prefs", new { off = new[] { OldKind } }, user);
        var changed = await host.ReadAsync<JsonElement>(
            await host.SendAsync(HttpMethod.Put, "/users/me/notification-prefs", new { off = new[] { NotificationKinds.EpisodeAired } }, user));

        string[] offered = ["recommendation", "request-available", "episode-on-shelf", "episode-aired", "feed-entry", YouTubeBackend.NotificationKind];
        Assert.Equal(offered, Strings(before.GetProperty("kinds")));
        Assert.Equal(offered, before.GetProperty("switches").EnumerateArray().Select(s => s.GetProperty("kind").GetString()!));
        Assert.Equal(["recommendation"], Strings(before.GetProperty("off")));
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (refused.StatusCode, await ItemHost.CodeAsync(refused)));
        Assert.Equal(["episode-aired"], Strings(changed.GetProperty("off")));
        await using var check = await host.ContextAsync();
        var stored = await check.Users.Where(u => u.Id == user).Select(u => u.NotificationPrefs).SingleAsync(Ct);
        Assert.Equal(["episode-aired", OldKind], NotificationPrefsJson.Stored(stored));
    }

    /// <summary>The user keeps the copied link, so the check of the old rows leaves the notifications to their retention.</summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Old_notifications_are_neither_listed_nor_counted_and_go_after_90_days(DatabaseKind kind)
    {
        await using var scene = await LinkedSceneAsync(kind, postgres, new FakeYouTube());
        var (host, user) = (scene.Host, scene.User);
        await YouTubeBackend.SeedOldRowsAsync(host, user);
        await SeedAsync(host,
            Notification(user, "yt:old", OldKind, Start.AddDays(-91)),
            Notification(user, "yt:young", OldKind, Start.AddDays(-89)),
            Notification(user, "request:1:standard", NotificationKinds.RequestAvailable, Start.AddDays(-88)));

        var box = await BoxAsync(host, user);
        await YouTubeBackend.RunRetentionAsync(host);

        Assert.Equal(["request-available"], box.Items.Select(n => n.Kind));
        Assert.Equal((1, null), (box.Unread, box.NextBefore));
        await using var db = await host.ContextAsync();
        Assert.Equal(["request:1:standard", "yt:young"], (await db.UserNotifications.Select(n => n.DedupeKey).ToListAsync(Ct)).Order(StringComparer.Ordinal));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Old_jobs_stay_in_the_job_list_and_cannot_be_started(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube());
        var done = new Job { Kind = OldJob, State = JobState.Succeeded, CreatedAt = Start.AddHours(-3), FinishedAt = Start.AddHours(-2), Result = """{"new-videos":2}""" };
        var ended = new Job { Kind = OldJob, State = JobState.Interrupted, CreatedAt = Start.AddHours(-1), FinishedAt = Start, Error = "jobs.restarted" };
        await SeedAsync(host, done, ended);

        var all = await GetAsync(host, "/jobs?limit=500");
        var filtered = await GetAsync(host, "/jobs?kind=" + OldJob);
        var single = await GetAsync(host, $"/jobs/{done.Id}");
        var started = await host.SendAsync(HttpMethod.Post, "/jobs", new { kind = OldJob });

        Assert.Equal([ended.Id, done.Id], all.EnumerateArray().Where(j => j.GetProperty("kind").GetString() == OldJob).Select(j => j.GetProperty("id").GetGuid()));
        Assert.Equal([ended.Id, done.Id], filtered.EnumerateArray().Select(j => j.GetProperty("id").GetGuid()));
        Assert.Equal((OldJob, "succeeded"), (single.GetProperty("kind").GetString(), single.GetProperty("state").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "jobs.kind_not_allowed"), (started.StatusCode, await ItemHost.CodeAsync(started)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Old_audit_entries_show_with_their_old_names(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube());
        var user = await UserAsync(host);
        await SeedAsync(host,
            Audit(SecurityAuditKind.YouTubeAccountLinked, -3, """{"channelId":"UCown"}"""),
            Audit(SecurityAuditKind.YouTubeAccountRelinked, -2, """{"previousState":"needs-relink"}"""),
            Audit(SecurityAuditKind.YouTubeAccountUnlinked, -1, "{}"));

        var response = await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user);
        var export = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            [("YouTubeAccountLinked", """{"channelId":"UCown"}"""), ("YouTubeAccountRelinked", """{"previousState":"needs-relink"}"""), ("YouTubeAccountUnlinked", "{}")],
            export["securityAudit"]!.AsArray().Select(a => (a!["kind"]!.GetValue<string>(), a["detail"]!.ToJsonString())));

        SecurityAudit Audit(SecurityAuditKind name, int hours, string detail) =>
            new() { Kind = name, UserId = user, At = Start.AddHours(hours), Detail = detail };
    }
}
