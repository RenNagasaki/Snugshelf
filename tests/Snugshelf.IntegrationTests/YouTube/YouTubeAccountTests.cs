using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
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

    private static async Task<int> NotificationCountAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.UserNotifications.CountAsync(Ct);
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
        Assert.Equal((HttpStatusCode.Conflict, YouTubeCodes.OAuthNotConfigured), (unconfigured.StatusCode, await ItemHost.CodeAsync(unconfigured)));
        await ConfigureClientAsync(host);

        var url = await StartLinkAsync(host, user);
        var query = Query(url);
        Assert.StartsWith(FakeYouTube.AuthorizeUrl + "?", url, StringComparison.Ordinal);
        Assert.Equal((FakeYouTube.ClientId, "code", FakeYouTube.ReadOnlyScope, "S256", "offline", "consent", "http://localhost/api/v1/youtube/oauth/callback"),
            (query["client_id"], query["response_type"], query["scope"], query["code_challenge_method"], query["access_type"], query["prompt"], query["redirect_uri"]));

        var forged = await host.Client.GetAsync("/api/v1/youtube/oauth/callback?state=forged&code=abc", Ct);
        Assert.Equal($"/account/youtube?linkError={YouTubeCodes.OAuthStateInvalid}", forged.Headers.Location!.ToString());

        var callback = await host.Client.GetAsync($"/api/v1/youtube/oauth/callback?state={Uri.EscapeDataString(query["state"])}&code=auth-code-1", Ct);
        Assert.Equal((HttpStatusCode.Redirect, "/account/youtube"), (callback.StatusCode, callback.Headers.Location!.ToString()));
        await host.WaitForIdleAsync(YouTubeBackend.FeedsJobKind);

        var exchange = Assert.Single(fake.Calls, c => c.Url == FakeYouTube.TokenUrl && c.Body!.Contains("authorization_code", StringComparison.Ordinal));
        var form = exchange.Body!.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(query["code_challenge"], challenge);
        var replay = await host.Client.GetAsync($"/api/v1/youtube/oauth/callback?state={Uri.EscapeDataString(query["state"])}&code=auth-code-1", Ct);
        Assert.Equal($"/account/youtube?linkError={YouTubeCodes.OAuthStateInvalid}", replay.Headers.Location!.ToString());

        var link = await YouTubeBackend.StoredLinkAsync(host, user);
        Assert.NotNull(link);
        Assert.Equal("1//fake-rt", link.RefreshToken);
        Assert.DoesNotContain("fake-rt", link.RefreshTokenStored, StringComparison.Ordinal);
        Assert.Equal((LinkStates.Active, "UCownownownownownownownw", "Mein Kanal", FakeYouTube.ClientId),
            (link.State, link.ChannelId, link.Title, link.ClientId));
        var account = await AccountAsync(host, user);
        Assert.Equal(new AccountAnswer(true, LinkStates.Active, null, "Mein Kanal", link.LinkedAt), account);

        // The run right after the link saw the feed entry without notifying it.
        Assert.Equal([new StoredSeen(user, "AAAAAAAAAA1", ChannelA, Start)], await YouTubeBackend.SeenAsync(host));
        Assert.Equal(0, await NotificationCountAsync(host));

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user)).StatusCode);
        var audit = await YouTubeBackend.AuditAsync(host);
        Assert.Equal([AccountEvent.Linked, AccountEvent.Unlinked], audit.Select(a => a.Event));
        Assert.All(audit, a => Assert.Equal(user, a.UserId));
        Assert.All(audit, a => Assert.DoesNotContain("fake", a.Detail, StringComparison.Ordinal));
        Assert.False(Leaks(host, fake), host.Host.Messages);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_relink_replaces_the_token_clears_needs_relink_and_keeps_the_link_date(DatabaseKind kind)
    {
        var fake = new FakeYouTube { RefreshError = "invalid_grant", RefreshToken = "1//old-rt" };
        await using var scene = await LinkedSceneAsync(kind, postgres, fake, linkedAt: Start.AddDays(-3));
        var (host, user) = (scene.Host, scene.User);
        Assert.Equal("1//old-rt", (await YouTubeBackend.StoredLinkAsync(host, user))!.RefreshToken);

        var broken = await scene.SendAsync(HttpMethod.Get, "/channels");
        Assert.Equal((HttpStatusCode.Conflict, YouTubeCodes.NeedsRelink), (broken.StatusCode, await ItemHost.CodeAsync(broken)));
        fake.RefreshError = null;
        fake.RefreshToken = "1//new-rt";

        Assert.Equal("/account/youtube", await LinkAsync(host, user));

        var link = await YouTubeBackend.StoredLinkAsync(host, user);
        Assert.Equal((LinkStates.Active, null, null, Start.AddDays(-3), "1//new-rt"),
            (link!.State, link.Reason, link.NeedsRelinkSince, link.LinkedAt, link.RefreshToken));
        Assert.Equal(Start, link.FeedBaselineAt);
        var audit = await YouTubeBackend.AuditAsync(host);
        Assert.Equal([(AccountEvent.Linked, user), (AccountEvent.Relinked, user)], audit.Select(a => (a.Event, a.UserId!.Value)));
        Assert.Contains("\"previousState\":\"needs-relink\"", audit[1].Detail, StringComparison.Ordinal);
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

        var link = await YouTubeBackend.StoredLinkAsync(host, user);
        Assert.Equal((LinkStates.Active, null, null), (link!.State, link.ChannelId, link.Title));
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

        Assert.Equal($"/account/youtube?linkError={YouTubeCodes.OAuthFailed}", noRefresh);
        Assert.Equal($"/account/youtube?linkError={YouTubeCodes.OAuthDenied}", denied.Headers.Location!.ToString());
        Assert.Null(await YouTubeBackend.StoredLinkAsync(host, user));
        Assert.Empty(await YouTubeBackend.AuditAsync(host));
    }

    public static TheoryData<DatabaseKind, string, string> Reasons()
    {
        var data = new TheoryData<DatabaseKind, string, string>();
        foreach (var k in new[] { DatabaseKind.Postgres, DatabaseKind.Sqlite })
        {
            data.Add(k, "invalid_grant", YouTubeCodes.GrantRevoked);
            data.Add(k, "invalid_client", YouTubeCodes.ClientInvalid);
            data.Add(k, "unauthorized_client", YouTubeCodes.ClientUnauthorized);
            data.Add(k, "unreadable", YouTubeCodes.TokenUnreadable);
            data.Add(k, "client-change", YouTubeCodes.ClientChanged);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Reasons))]
    public async Task Each_broken_grant_marks_the_link_needs_relink_with_its_reason(DatabaseKind kind, string cause, string reason)
    {
        var fake = new FakeYouTube();
        await using var scene = await LinkedSceneAsync(kind, postgres, fake);
        var (host, user) = (scene.Host, scene.User);
        switch (cause)
        {
            case "unreadable":
                await YouTubeBackend.BreakStoredTokenAsync(host, user);
                break;
            case "client-change":
                await ConfigureClientAsync(host, "client-2.apps.example");
                break;
            default:
                fake.RefreshError = cause;
                break;
        }

        var answer = await scene.SendAsync(HttpMethod.Get, "/channels");
        var account = await AccountAsync(host, user);

        Assert.Equal((HttpStatusCode.Conflict, YouTubeCodes.NeedsRelink), (answer.StatusCode, await ItemHost.CodeAsync(answer)));
        Assert.Equal((LinkStates.NeedsRelink, reason), (account.State, account.Reason));
        Assert.Equal(Start, (await YouTubeBackend.StoredLinkAsync(host, user))!.NeedsRelinkSince);
        Assert.Equal(0, fake.DataCallsTo("subscriptions"));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_network_failure_of_the_refresh_keeps_the_link_active(DatabaseKind kind)
    {
        var fake = new FakeYouTube { RefreshError = "server_error" };
        await using var scene = await LinkedSceneAsync(kind, postgres, fake);
        var (host, user) = (scene.Host, scene.User);

        var answer = await scene.SendAsync(HttpMethod.Get, "/channels");

        Assert.Equal((HttpStatusCode.BadGateway, YouTubeCodes.Unreachable), (answer.StatusCode, await ItemHost.CodeAsync(answer)));
        Assert.Equal(LinkStates.Active, (await YouTubeBackend.StoredLinkAsync(host, user))!.State);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unlink_with_a_failing_revoke_deletes_link_mutes_seen_states_and_notifications(DatabaseKind kind)
    {
        var fake = new FakeYouTube
        {
            RevokeStatus = HttpStatusCode.BadRequest,
            Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1)), new(ChannelB, "Garten", Start.AddYears(-1))],
        };
        await using var scene = await LinkedSceneAsync(kind, postgres, fake);
        var (host, user) = (scene.Host, scene.User);
        var other = await UserAsync(host, scene.Library);
        Assert.Equal("/account/youtube", await LinkAsync(host, other));
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Neu", Start.AddMinutes(5)));
        fake.Feed(ChannelB, "Garten", null, ("BBBBBBBBBB1", "Neu", Start.AddMinutes(5)));
        foreach (var who in new[] { user, other })
        {
            await scene.BellAsync(ChannelA, on: false, who);
            await scene.WatchedAsync("AAAAAAAAAA1", who);
        }
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromMinutes(10));
        await YouTubeBackend.RunFeedsAsync(host);
        var both = new[] { user, other }.Order().ToList();
        Assert.Equal(both, await YouTubeBackend.LinkedUsersAsync(host));
        Assert.Equal(both.Select(u => new StoredMute(u, ChannelA)), await YouTubeBackend.MutesAsync(host));
        Assert.Equal(both.SelectMany(u => new[] { (u, "AAAAAAAAAA1"), (u, "BBBBBBBBBB1") }), (await YouTubeBackend.SeenAsync(host)).Select(v => (v.UserId, v.VideoId)));
        Assert.Equal(both.Select(u => (u, YouTubeBackend.SourceKind, "AAAAAAAAAA1")), await StatesAsync(host));
        Assert.Equal(both.Select(u => (u, "yt:BBBBBBBBBB1")), await NotifiedAsync(host));

        var unlink = await host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user);
        var again = await host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user);

        Assert.Equal(HttpStatusCode.NoContent, unlink.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, YouTubeCodes.NotLinked), (again.StatusCode, await ItemHost.CodeAsync(again)));
        var revoke = Assert.Single(fake.Calls, c => c.Url == FakeYouTube.RevokeUrl);
        Assert.Equal("token=1%2F%2Ffake-rt", revoke.Body);
        Assert.Equal([other], await YouTubeBackend.LinkedUsersAsync(host));
        Assert.Equal([new StoredMute(other, ChannelA)], await YouTubeBackend.MutesAsync(host));
        Assert.Equal([(other, "AAAAAAAAAA1"), (other, "BBBBBBBBBB1")], (await YouTubeBackend.SeenAsync(host)).Select(v => (v.UserId, v.VideoId)));
        Assert.Equal([(other, YouTubeBackend.SourceKind, "AAAAAAAAAA1")], await StatesAsync(host));
        Assert.Equal([(other, "yt:BBBBBBBBBB1")], await NotifiedAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unlink_waits_for_a_running_ticker_of_the_user_and_leaves_nothing_behind(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Neu", Start.AddHours(-1)));
        WaitSignalingJobLock locks = null!;
        await using var scene = await LinkedSceneAsync(kind, postgres, fake, services: s => locks = TestHost.SignalLockWaits(s));
        var (host, user) = (scene.Host, scene.User);

        var feeds = fake.HoldFeeds();
        var job = await YouTubeBackend.StartFeedsAsync(host);
        await feeds.Arrived.WaitAsync(ItemHost.Wait, Ct);
        var unlink = host.SendAsync(HttpMethod.Delete, "/youtube/account", userId: user);
        await locks.WaitingAsync(YouTubeBackend.LinkLockKey(user)).WaitAsync(ItemHost.Wait, Ct);
        Assert.False(unlink.IsCompleted);
        Assert.Equal([user], await YouTubeBackend.LinkedUsersAsync(host));
        feeds.Release();

        Assert.Equal(HttpStatusCode.NoContent, (await unlink).StatusCode);
        var counters = await YouTubeBackend.CountersAsync(host, job);
        Assert.Equal((1L, 1L), (counters["new-videos"], counters["notifications"]));
        Assert.Empty(await YouTubeBackend.SeenAsync(host));
        Assert.Equal(0, await NotificationCountAsync(host));
        Assert.Empty(await YouTubeBackend.LinkedUsersAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Thirty_days_in_needs_relink_clear_the_title_and_the_mutes(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        await using var scene = await LinkedSceneAsync(kind, postgres, fake, now: Start.AddHours(-2));
        var (host, user) = (scene.Host, scene.User);
        await scene.BellAsync(ChannelA, on: false);
        YouTubeBackend.MoveClock(scene.Clock, Start);
        fake.RefreshError = "invalid_grant";
        Assert.Equal(HttpStatusCode.Conflict, (await scene.SendAsync(HttpMethod.Get, "/channels")).StatusCode);

        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromDays(29));
        await YouTubeBackend.RunRetentionAsync(host);
        var early = await YouTubeBackend.StoredLinkAsync(host, user);
        var earlyMutes = await YouTubeBackend.MutesAsync(host);
        YouTubeBackend.MoveClock(scene.Clock, TimeSpan.FromDays(1));
        await YouTubeBackend.RunRetentionAsync(host);
        var late = await YouTubeBackend.StoredLinkAsync(host, user);

        Assert.Equal(("Mein Kanal", "UCownownownownownownownw", Start), (early!.Title, early.ChannelId, early.NeedsRelinkSince));
        Assert.Equal([new StoredMute(user, ChannelA)], earlyMutes);
        Assert.Equal((null, null, LinkStates.NeedsRelink), (late!.Title, late.ChannelId, late.State));
        Assert.Empty(await YouTubeBackend.MutesAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_deletion_leaves_no_youtube_row_and_revokes_once_after_the_commit(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Neu", Start.AddHours(-1)));
        await using var scene = await LinkedSceneAsync(kind, postgres, fake);
        var (host, user) = (scene.Host, scene.User);
        await YouTubeBackend.RunFeedsAsync(host);
        await scene.BellAsync(ChannelA, on: false);
        await scene.WatchedAsync("AAAAAAAAAA1");
        Assert.Equal([new StoredMute(user, ChannelA)], await YouTubeBackend.MutesAsync(host));
        Assert.Equal([new StoredSeen(user, "AAAAAAAAAA1", ChannelA, Start)], await YouTubeBackend.SeenAsync(host));
        Assert.Equal([(user, YouTubeBackend.SourceKind, "AAAAAAAAAA1")], await StatesAsync(host));
        Assert.Equal([(user, "yt:AAAAAAAAAA1")], await NotifiedAsync(host));
        bool? userAtRevoke = null;
        fake.BeforeRevoke = async () =>
        {
            await using var db = await host.ContextAsync();
            userAtRevoke = await db.Users.AnyAsync(u => u.Id == user, Ct);
        };

        Assert.Equal(HttpStatusCode.NoContent, (await host.SendAsync(HttpMethod.Delete, $"/users/{user}?purgeHistory=false")).StatusCode);
        await fake.Revoked.WaitAsync(ItemHost.Wait, Ct);

        Assert.Equal("token=1%2F%2Ffake-rt", Assert.Single(fake.Calls, c => c.Url == FakeYouTube.RevokeUrl).Body);
        Assert.False(userAtRevoke);
        Assert.Empty(await YouTubeBackend.LinkedUsersAsync(host));
        Assert.Empty(await YouTubeBackend.MutesAsync(host));
        Assert.Empty(await YouTubeBackend.SeenAsync(host));
        Assert.Empty(await StatesAsync(host));
        Assert.Equal(0, await NotificationCountAsync(host));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_export_has_the_link_mutes_and_seen_ids_as_addon_rows_and_no_token(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [new(ChannelA, "Werkstatt", Start.AddYears(-1))] };
        fake.Feed(ChannelA, "Werkstatt", null, ("AAAAAAAAAA1", "Neu", Start.AddHours(-1)));
        await using var scene = await LinkedSceneAsync(kind, postgres, fake);
        var (host, user) = (scene.Host, scene.User);
        await YouTubeBackend.RunFeedsAsync(host);
        await scene.BellAsync(ChannelA, on: false);
        await scene.WatchedAsync("AAAAAAAAAA1");
        await YouTubeBackend.SeedOldRowsAsync(host, user);
        var stored = await YouTubeBackend.StoredLinkAsync(host, user);

        var response = await host.SendAsync(HttpMethod.Get, "/users/me/export?scope=full", userId: user);
        var text = await response.Content.ReadAsStringAsync(Ct);
        var export = JsonNode.Parse(text)!.AsObject();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(export.ContainsKey("youTube"));
        Assert.Equal(["snugshelf.youtube"], export["addons"]!.AsObject().Select(a => a.Key));
        var rows = export["addons"]!["snugshelf.youtube"]!["user"]!.AsObject();
        Assert.Equal(["link", "mutes", "seen/8"], rows.Select(r => r.Key).Order(StringComparer.Ordinal));
        Assert.Equal(("active", "Mein Kanal", Start.AddDays(-1)),
            (rows["link"]!["state"]!.GetValue<string>(), rows["link"]!["title"]!.GetValue<string>(), rows["link"]!["linkedAt"]!.GetValue<DateTimeOffset>()));
        Assert.Equal([(ChannelA, Start)], rows["mutes"]!.AsObject().Select(m => (m.Key, m.Value!.GetValue<DateTimeOffset>())));
        Assert.Equal([("AAAAAAAAAA1", Start)], rows["seen/8"]![ChannelA]!.AsObject().Select(v => (v.Key, v.Value!.GetValue<DateTimeOffset>())));
        Assert.Equal(["AAAAAAAAAA1"], YouTubeBackend.ExportedStates(export).Select(v => v!["videoId"]!.GetValue<string>()));
        string[] secrets = [fake.RefreshToken, fake.AccessToken, FakeYouTube.ClientSecret, stored!.RefreshTokenStored, "refresh-token", "refreshToken"];
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, text, StringComparison.Ordinal));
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

        var stored = await host.ReadAsync<SettingsAnswer>(await host.SendAsync(HttpMethod.Put, "/youtube/settings",
            new { clientId = FakeYouTube.ClientId, clientSecret = FakeYouTube.ClientSecret }));
        Assert.Equal("/account/youtube", await LinkAsync(host, user));
        var same = await host.ReadAsync<SettingsAnswer>(await host.SendAsync(HttpMethod.Put, "/youtube/settings", new { clientSecret = "GOCSPX-other" }));
        var unchanged = await YouTubeBackend.StoredLinkAsync(host, user);
        var removed = await host.ReadAsync<SettingsAnswer>(await host.SendAsync(HttpMethod.Put, "/youtube/settings", new { clientId = "" }));
        var invalid = await host.SendAsync(HttpMethod.Put, "/youtube/settings", new { clientSecret = "has space" });
        var asUser = await host.SendAsync(HttpMethod.Get, "/youtube/settings", userId: user);
        var raw = await (await host.SendAsync(HttpMethod.Get, "/youtube/settings")).Content.ReadAsStringAsync(Ct);
        var account = await AccountAsync(host, user);

        Assert.Equal((FakeYouTube.ClientId, true, "http://localhost/api/v1/youtube/oauth/callback"), (stored.ClientId, stored.HasSecret, stored.RedirectUri));
        Assert.Equal((FakeYouTube.ClientId, true), (same.ClientId, same.HasSecret));
        Assert.Equal(LinkStates.Active, unchanged!.State);
        Assert.Equal((null, true), (removed.ClientId, removed.HasSecret));
        Assert.Equal((HttpStatusCode.BadRequest, YouTubeCodes.SettingsInvalid), (invalid.StatusCode, await ItemHost.CodeAsync(invalid)));
        Assert.Equal(HttpStatusCode.Forbidden, asUser.StatusCode);
        Assert.DoesNotContain("GOCSPX", raw, StringComparison.Ordinal);
        Assert.Equal(new AccountAnswer(false, LinkStates.NeedsRelink, YouTubeCodes.OAuthNotConfigured, "Mein Kanal", Start), account);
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
