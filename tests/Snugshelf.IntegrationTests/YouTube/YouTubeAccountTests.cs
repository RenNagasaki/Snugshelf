using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Security;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Integrations.YouTube;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// The YouTube account link per user (D164 (2)): consent with PKCE and offline access, the encrypted refresh token,
/// relink reasons, audit, unlink with revoke, the link lock, retention of a long broken link, export and user deletion.
/// Both providers.
/// </summary>
public sealed class YouTubeAccountTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Decrypt(ItemHost host, string encrypted) =>
        host.Host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(YouTubeAccountService.TokenPurpose).Unprotect(encrypted);

    private static async Task<List<SecurityAudit>> AuditAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.SecurityAudits.AsNoTracking().Where(a => a.Kind == SecurityAuditKind.YouTubeAccountLinked || a.Kind == SecurityAuditKind.YouTubeAccountRelinked
            || a.Kind == SecurityAuditKind.YouTubeAccountUnlinked).OrderBy(a => a.At).ThenBy(a => a.Kind).ToListAsync(Ct);
    }

    private static bool Leaks(ItemHost host, FakeYouTube fake) =>
        host.Host.Logs.RenderedWithProperties().Any(line => line.Contains(fake.RefreshToken, StringComparison.Ordinal)
            || line.Contains(fake.AccessToken, StringComparison.Ordinal) || line.Contains("auth-code-1", StringComparison.Ordinal)
            || line.Contains(FakeYouTube.ClientSecret, StringComparison.Ordinal));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Linking_stores_the_encrypted_refresh_token_with_pkce_and_offline_access_and_leaks_no_token(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Regal", Start.AddDays(-1)));
        await using var host = await StartAsync(kind, postgres, fake, Clock());
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);

        var unconfigured = await host.SendAsync(HttpMethod.Post, "/youtube/account/link", userId: user);
        Assert.Equal((HttpStatusCode.Conflict, YouTubeErrors.OAuthNotConfigured), (unconfigured.StatusCode, await ItemHost.CodeAsync(unconfigured)));
        await ConfigureClientAsync(host);

        var url = await StartLinkAsync(host, user);
        var query = Query(url);
        Assert.StartsWith(YouTubeApi.AuthorizeUrl + "?", url, StringComparison.Ordinal);
        Assert.Equal((FakeYouTube.ClientId, "code", YouTubeApi.ReadOnlyScope, "S256", "offline", "consent", "http://localhost/api/v1/youtube/oauth/callback"),
            (query["client_id"], query["response_type"], query["scope"], query["code_challenge_method"], query["access_type"], query["prompt"], query["redirect_uri"]));

        var forged = await host.Client.GetAsync("/api/v1/youtube/oauth/callback?state=forged&code=abc", Ct);
        Assert.Equal($"/account/youtube?linkError={YouTubeErrors.OAuthStateInvalid}", forged.Headers.Location!.ToString());

        var callback = await host.Client.GetAsync($"/api/v1/youtube/oauth/callback?state={Uri.EscapeDataString(query["state"])}&code=auth-code-1", Ct);
        Assert.Equal((HttpStatusCode.Redirect, "/account/youtube"), (callback.StatusCode, callback.Headers.Location!.ToString()));
        await host.WaitForIdleAsync(Core.Jobs.JobKinds.YouTubeFeeds);

        var exchange = Assert.Single(fake.Calls, c => c.Url == YouTubeApi.TokenUrl && c.Body!.Contains("authorization_code", StringComparison.Ordinal));
        var form = exchange.Body!.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(query["code_challenge"], challenge);
        var replay = await host.Client.GetAsync($"/api/v1/youtube/oauth/callback?state={Uri.EscapeDataString(query["state"])}&code=auth-code-1", Ct);
        Assert.Equal($"/account/youtube?linkError={YouTubeErrors.OAuthStateInvalid}", replay.Headers.Location!.ToString());

        var link = await LinkRowAsync(host, user);
        Assert.NotNull(link);
        Assert.Equal("1//fake-rt", Decrypt(host, link.RefreshTokenEncrypted));
        Assert.DoesNotContain("fake-rt", link.RefreshTokenEncrypted, StringComparison.Ordinal);
        Assert.Equal((YouTubeAccountLink.Active, "UCownownownownownownownw", "Mein Kanal", FakeYouTube.ClientId),
            (link.State, link.GoogleChannelId, link.Title, link.ClientIdAtLink));
        var account = await host.ReadAsync<YouTubeAccountView>(await host.SendAsync(HttpMethod.Get, "/youtube/account", userId: user));
        Assert.Equal(new YouTubeAccountView(true, "active", null, "Mein Kanal", link.LinkedAt), account);

        // The run right after the link saw the feed entry without notifying it.
        Assert.Equal(1, await CountAsync(host, db => db.YouTubeSeenVideos));
        Assert.Equal(0, await CountAsync(host, db => db.UserNotifications));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user)).StatusCode);
        var audit = await AuditAsync(host);
        Assert.Equal([SecurityAuditKind.YouTubeAccountLinked, SecurityAuditKind.YouTubeAccountUnlinked], audit.Select(a => a.Kind));
        Assert.All(audit, a => Assert.Equal(user, a.UserId));
        Assert.All(audit, a => Assert.DoesNotContain("fake", a.Detail, StringComparison.Ordinal));
        Assert.False(Leaks(host, fake), host.Host.Messages);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_relink_replaces_the_token_clears_needs_relink_and_keeps_the_link_date(DatabaseKind kind)
    {
        var fake = new FakeYouTube { RefreshError = "invalid_grant" };
        var clock = Clock();
        await using var host = await StartAsync(kind, postgres, fake, clock);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start.AddDays(-3), refreshToken: "1//old-rt");
        clock.Advance(TimeSpan.FromHours(1));

        var broken = await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}/channels", userId: user);
        Assert.Equal((HttpStatusCode.Conflict, YouTubeErrors.NeedsRelink), (broken.StatusCode, await ItemHost.CodeAsync(broken)));
        fake.RefreshError = null;
        fake.RefreshToken = "1//new-rt";

        Assert.Equal("/account/youtube", await LinkAsync(host, user));

        var link = await LinkRowAsync(host, user);
        Assert.Equal((YouTubeAccountLink.Active, null, null, Start.AddDays(-3), "1//new-rt"),
            (link!.State, link.RelinkReason, link.NeedsRelinkSince, link.LinkedAt, Decrypt(host, link.RefreshTokenEncrypted)));
        Assert.Equal(clock.GetUtcNow(), link.FeedBaselineAt);
        var relinked = Assert.Single(await AuditAsync(host));
        Assert.Equal((SecurityAuditKind.YouTubeAccountRelinked, user), (relinked.Kind, relinked.UserId));
        Assert.Contains("\"previousState\":\"needs-relink\"", relinked.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_account_without_an_own_channel_links_with_a_null_title(DatabaseKind kind)
    {
        var fake = new FakeYouTube { OwnChannel = null };
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);

        await LinkAsync(host, user);

        var link = await LinkRowAsync(host, user);
        Assert.Equal((YouTubeAccountLink.Active, null, null), (link!.State, link.GoogleChannelId, link.Title));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_consent_without_a_refresh_token_or_a_denial_stores_nothing(DatabaseKind kind)
    {
        var fake = new FakeYouTube { ExchangeWithoutRefreshToken = true };
        await using var host = await StartAsync(kind, postgres, fake);
        var user = await UserAsync(host);
        await ConfigureClientAsync(host);

        var noRefresh = await LinkAsync(host, user);
        var denied = await host.Client.GetAsync(
            $"/api/v1/youtube/oauth/callback?error=access_denied&state={Uri.EscapeDataString(Query(await StartLinkAsync(host, user))["state"])}", Ct);

        Assert.Equal($"/account/youtube?linkError={YouTubeErrors.OAuthFailed}", noRefresh);
        Assert.Equal($"/account/youtube?linkError={YouTubeErrors.OAuthDenied}", denied.Headers.Location!.ToString());
        Assert.Null(await LinkRowAsync(host, user));
        Assert.Empty(await AuditAsync(host));
    }

    public static TheoryData<DatabaseKind, string, string> Reasons()
    {
        var data = new TheoryData<DatabaseKind, string, string>();
        foreach (var k in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
        {
            data.Add(k, "invalid_grant", YouTubeErrors.GrantRevoked);
            data.Add(k, "invalid_client", YouTubeErrors.ClientInvalid);
            data.Add(k, "unauthorized_client", YouTubeErrors.ClientUnauthorized);
            data.Add(k, "unreadable", YouTubeErrors.TokenUnreadable);
            data.Add(k, "client-change", YouTubeErrors.ClientChanged);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Reasons))]
    public async Task Each_broken_grant_marks_the_link_needs_relink_with_its_reason(DatabaseKind kind, string cause, string reason)
    {
        var fake = new FakeYouTube();
        var clock = Clock();
        await using var host = await StartAsync(kind, postgres, fake, clock);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start);
        switch (cause)
        {
            case "unreadable":
                await using (var db = await host.ContextAsync())
                    await db.YouTubeAccountLinks.ExecuteUpdateAsync(u => u.SetProperty(l => l.RefreshTokenEncrypted, "CfDJ8garbage"), Ct);
                break;
            case "client-change":
                await ConfigureClientAsync(host, "client-2.apps.example");
                break;
            default:
                fake.RefreshError = cause;
                break;
        }

        var answer = await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}/channels", userId: user);
        var account = await host.ReadAsync<YouTubeAccountView>(await host.SendAsync(HttpMethod.Get, "/youtube/account", userId: user));

        Assert.Equal((HttpStatusCode.Conflict, YouTubeErrors.NeedsRelink), (answer.StatusCode, await ItemHost.CodeAsync(answer)));
        Assert.Equal(("needs-relink", reason), (account.State, account.Reason));
        Assert.Equal(Start, (await LinkRowAsync(host, user))!.NeedsRelinkSince);
        Assert.Equal(0, fake.DataCallsTo("subscriptions"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_network_failure_of_the_refresh_keeps_the_link_active(DatabaseKind kind)
    {
        var fake = new FakeYouTube { RefreshError = "server_error" };
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start);

        var answer = await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}/channels", userId: user);

        Assert.Equal((HttpStatusCode.BadGateway, YouTubeErrors.Unreachable), (answer.StatusCode, await ItemHost.CodeAsync(answer)));
        Assert.Equal(YouTubeAccountLink.Active, (await LinkRowAsync(host, user))!.State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unlink_with_a_failing_revoke_deletes_link_mutes_seen_states_and_notifications(DatabaseKind kind)
    {
        var fake = new FakeYouTube { RevokeStatus = HttpStatusCode.BadRequest };
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        var other = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start);
        await SeedLinkAsync(host, other, Start);
        await using (var db = await host.ContextAsync())
        {
            foreach (var who in new[] { user, other })
            {
                db.YouTubeChannelMutes.Add(new YouTubeChannelMute { UserId = who, ChannelId = ChannelA, CreatedAt = Start });
                db.YouTubeSeenVideos.Add(new YouTubeSeenVideo { UserId = who, VideoId = "AAAAAAAAAA1", ChannelId = ChannelA, SeenAt = Start });
                db.FeedEntryStates.Add(new FeedEntryState { UserId = who, SourceKind = TransitionalFeeds.YouTubeSourceKind, ExternalId = "AAAAAAAAAA1", WatchedAt = Start, UpdatedAt = Start });
                db.UserNotifications.Add(new UserNotification
                {
                    UserId = who, Kind = NotificationKinds.YouTubeVideo, DedupeKey = "yt:AAAAAAAAAA1", PayloadJson = """{"videoId":"AAAAAAAAAA1"}""", CreatedAt = Start,
                });
            }
            await db.SaveChangesAsync(Ct);
        }

        var unlink = await host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user);
        var again = await host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user);

        Assert.Equal(HttpStatusCode.NoContent, unlink.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, YouTubeErrors.NotLinked), (again.StatusCode, await ItemHost.CodeAsync(again)));
        var revoke = Assert.Single(fake.Calls, c => c.Url == YouTubeApi.RevokeUrl);
        Assert.Equal("token=1%2F%2Ffake-rt", revoke.Body);
        await using var check = await host.ContextAsync();
        Assert.Equal([other], await check.YouTubeAccountLinks.Select(l => l.UserId).ToListAsync(Ct));
        Assert.Equal([other], await check.YouTubeChannelMutes.Select(l => l.UserId).ToListAsync(Ct));
        Assert.Equal([other], await check.YouTubeSeenVideos.Select(l => l.UserId).ToListAsync(Ct));
        Assert.Equal([other], await check.FeedEntryStates.Select(l => l.UserId).ToListAsync(Ct));
        Assert.Equal([other], await check.UserNotifications.Select(l => l.UserId).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unlink_waits_for_a_running_ticker_of_the_user_and_leaves_nothing_behind(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Neu", Start.AddHours(-1)));
        var clock = Clock();
        await using var host = await StartAsync(kind, postgres, fake, clock);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start.AddDays(-1));
        var locks = host.Host.Services.GetRequiredService<IJobLock>();

        Task<HttpResponseMessage> unlink;
        Task<IReadOnlyDictionary<string, long>> run;
        await using (await locks.AcquireAsync(JobLockKeys.YouTubeAccount(user), Ct))
        {
            run = RunFeedsAsync(host);
            unlink = host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user);
            await Task.Yield();
            Assert.False(unlink.IsCompleted);
        }
        await run;
        Assert.Equal(HttpStatusCode.NoContent, (await unlink).StatusCode);

        Assert.Equal(0, await CountAsync(host, db => db.YouTubeSeenVideos));
        Assert.Equal(0, await CountAsync(host, db => db.UserNotifications));
        Assert.Equal(0, await CountAsync(host, db => db.YouTubeAccountLinks));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Thirty_days_in_needs_relink_clear_the_title_and_the_mutes(DatabaseKind kind)
    {
        var fake = new FakeYouTube { RefreshError = "invalid_grant" };
        var clock = Clock();
        await using var host = await StartAsync(kind, postgres, fake, clock);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start);
        await using (var db = await host.ContextAsync())
        {
            db.YouTubeChannelMutes.Add(new YouTubeChannelMute { UserId = user, ChannelId = ChannelA, CreatedAt = Start });
            await db.SaveChangesAsync(Ct);
        }
        await host.SendAsync(HttpMethod.Get, $"/youtube/libraries/{library.Id}/channels", userId: user);
        var step = host.Host.Services.GetServices<IHousekeepingStep>().OfType<YouTubeRetentionStep>().Single();

        clock.Advance(TimeSpan.FromDays(29));
        await RunAsync(host, step, clock.GetUtcNow());
        var early = await LinkRowAsync(host, user);
        var earlyMutes = await CountAsync(host, db => db.YouTubeChannelMutes);
        clock.Advance(TimeSpan.FromDays(1));
        await RunAsync(host, step, clock.GetUtcNow());
        var late = await LinkRowAsync(host, user);

        Assert.Equal(("Mein Kanal", 1), (early!.Title, earlyMutes));
        Assert.Equal((null, null, YouTubeAccountLink.NeedsRelink), (late!.Title, late.GoogleChannelId, late.State));
        Assert.Equal(0, await CountAsync(host, db => db.YouTubeChannelMutes));
    }

    internal static async Task<int> RunAsync(ItemHost host, IHousekeepingStep step, DateTimeOffset now)
    {
        var deleted = 0;
        HousekeepingStepResult result;
        do
        {
            await using var db = await host.ContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            result = await step.RunAsync(db, new HousekeepingContext(now), Ct);
            await transaction.CommitAsync(Ct);
            deleted += result.Deleted;
        }
        while (result.More);
        return deleted;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_deletion_leaves_no_youtube_row_and_revokes_once_after_the_commit(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        await using var host = await StartAsync(kind, postgres, fake);
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await ConfigureClientAsync(host);
        await SeedLinkAsync(host, user, Start);
        await using (var db = await host.ContextAsync())
        {
            db.YouTubeChannelMutes.Add(new YouTubeChannelMute { UserId = user, ChannelId = ChannelA, CreatedAt = Start });
            db.YouTubeSeenVideos.Add(new YouTubeSeenVideo { UserId = user, VideoId = "AAAAAAAAAA1", ChannelId = ChannelA, SeenAt = Start });
            db.FeedEntryStates.Add(new FeedEntryState { UserId = user, SourceKind = TransitionalFeeds.YouTubeSourceKind, ExternalId = "AAAAAAAAAA1", UpdatedAt = Start });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{user}?purgeHistory=false")).StatusCode);
        await host.Host.Services.GetRequiredService<YouTubeUserDeletionStep>().LastRevoke;

        Assert.Equal("token=1%2F%2Ffake-rt", Assert.Single(fake.Calls, c => c.Url == YouTubeApi.RevokeUrl).Body);
        Assert.Equal(0, await CountAsync(host, db => db.YouTubeAccountLinks));
        Assert.Equal(0, await CountAsync(host, db => db.YouTubeChannelMutes));
        Assert.Equal(0, await CountAsync(host, db => db.YouTubeSeenVideos));
        Assert.Equal(0, await CountAsync(host, db => db.FeedEntryStates));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_settings_keep_the_secret_write_only_and_a_client_change_marks_every_link(DatabaseKind kind)
    {
        var fake = new FakeYouTube();
        await using var host = await StartAsync(kind, postgres, fake);
        var user = await UserAsync(host);
        long version;
        await using (var db = await host.ContextAsync())
            version = await db.ServerSettings.Select(s => s.Version).SingleAsync(Ct);

        var stored = await host.ReadAsync<YouTubeSettingsResponse>(await host.SendAsync(HttpMethod.Put, "/youtube/settings",
            new { clientId = FakeYouTube.ClientId, clientSecret = FakeYouTube.ClientSecret }));
        await SeedLinkAsync(host, user, Start);
        var same = await host.ReadAsync<YouTubeSettingsResponse>(await host.SendAsync(HttpMethod.Put, "/youtube/settings", new { clientSecret = "GOCSPX-other" }));
        var unchanged = await LinkRowAsync(host, user);
        var removed = await host.ReadAsync<YouTubeSettingsResponse>(await host.SendAsync(HttpMethod.Put, "/youtube/settings", new { clientId = "" }));
        var invalid = await host.SendAsync(HttpMethod.Put, "/youtube/settings", new { clientSecret = "has space" });
        var asUser = await host.SendAsync(HttpMethod.Get, "/youtube/settings", userId: user);
        var raw = await (await host.SendAsync(HttpMethod.Get, "/youtube/settings")).Content.ReadAsStringAsync(Ct);
        var account = await host.ReadAsync<YouTubeAccountView>(await host.SendAsync(HttpMethod.Get, "/youtube/account", userId: user));

        Assert.Equal((FakeYouTube.ClientId, true, "http://localhost/api/v1/youtube/oauth/callback"), (stored.ClientId, stored.HasSecret, stored.RedirectUri));
        Assert.Equal((FakeYouTube.ClientId, true), (same.ClientId, same.HasSecret));
        Assert.Equal(YouTubeAccountLink.Active, unchanged!.State);
        Assert.Equal((null, true), (removed.ClientId, removed.HasSecret));
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeErrors.SettingsInvalid), (invalid.StatusCode, await ItemHost.CodeAsync(invalid)));
        Assert.Equal(HttpStatusCode.Forbidden, asUser.StatusCode);
        Assert.DoesNotContain("GOCSPX", raw, StringComparison.Ordinal);
        Assert.Equal(new YouTubeAccountView(false, "needs-relink", YouTubeErrors.OAuthNotConfigured, "Mein Kanal", Start), account);
        await using var check = await host.ContextAsync();
        Assert.Equal(version, await check.ServerSettings.Select(s => s.Version).SingleAsync(Ct));
        Assert.False(Leaks(host, fake), host.Host.Messages);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_csp_has_the_youtube_image_hosts_only_while_a_youtube_library_exists(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres, new FakeYouTube());
        await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", trailerEmbedEnabled = false });

        var before = await CspAsync(host);
        var library = await CreateLibraryAsync(host);
        var with = await CspAsync(host);
        Assert.Equal(HttpStatusCode.Accepted, (await host.SendAsync(HttpMethod.Delete, $"/libraries/{library.Id}")).StatusCode);
        var after = await CspAsync(host);

        Assert.DoesNotContain("ytimg", before, StringComparison.Ordinal);
        Assert.Contains("img-src 'self' data: blob: https://i.ytimg.com https://yt3.ggpht.com https://yt3.googleusercontent.com;", with, StringComparison.Ordinal);
        Assert.EndsWith("frame-src https://www.youtube-nocookie.com", with, StringComparison.Ordinal);
        Assert.DoesNotContain("yt3", after, StringComparison.Ordinal);
    }

    private static async Task<string> CspAsync(ItemHost host)
    {
        var response = await host.Client.GetAsync("/api/v1/system/info", Ct);
        return response.Headers.GetValues("Content-Security-Policy").Single();
    }
}
