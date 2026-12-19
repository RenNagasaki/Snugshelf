using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Devices;

/// <summary>Calls of the API key and device routes shared by the device test classes.</summary>
internal static class ApiKeyApi
{
    public const string KeysPath = "/api/v1/users/me/api-keys";
    public const string OwnDevicesPath = "/api/v1/users/me/devices";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<ApiKeyCreated> CreateAsync(AuthHost host, string accessToken, string name = "IPTV")
    {
        using var response = await host.SendJsonAsync(HttpMethod.Post, KeysPath, accessToken, new { name }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ApiKeyCreated>(AuthHost.Json, Ct))!;
    }

    public static async Task<List<ApiKeyView>> ListAsync(AuthHost host, string accessToken)
    {
        using var response = await host.SendAsync(HttpMethod.Get, KeysPath, accessToken, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<ApiKeyView>>(AuthHost.Json, Ct))!;
    }

    public static async Task<List<DeviceView>> OwnDevicesAsync(AuthHost host, string accessToken)
    {
        using var response = await host.SendAsync(HttpMethod.Get, OwnDevicesPath, accessToken, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<DeviceView>>(AuthHost.Json, Ct))!;
    }

    /// <summary>Status and problem code of <c>GET /users/me</c> with this access token or key.</summary>
    public static async Task<(HttpStatusCode Status, string? Code)> MeAsync(AuthHost host, string credential, IPAddress? from = null)
    {
        using var response = await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", credential, Ct, from);
        return (response.StatusCode, await AuthHost.CodeAsync(response, Ct));
    }

    /// <summary>A key as the token of <see cref="PlaybackHarness"/> calls (only <c>AccessToken</c> is sent).</summary>
    public static AuthTokens AsTokens(ApiKeyCreated key, Guid userId) =>
        new(key.Key, DateTimeOffset.MaxValue, string.Empty, DateTimeOffset.MaxValue, userId, key.DeviceId, SnugshelfClaims.UserRole);

    public static async Task<List<SecurityAudit>> AuditsAsync(AuthHost host, SecurityAuditKind kind)
    {
        await using var db = await host.DbAsync(Ct);
        return await db.SecurityAudits.AsNoTracking().Where(a => a.Kind == kind).OrderBy(a => a.At).ThenBy(a => a.Id).ToListAsync(Ct);
    }

    public static JsonObject Detail(SecurityAudit audit) => JsonNode.Parse(audit.Detail)!.AsObject();
}

/// <summary>
/// API keys end to end (D138 decisions 2 and 4): create shows the key once, name rules, the key as its own device on
/// <c>/users/me</c>, <c>decide</c> and channel play, the limit of 25, delete, validity in the list, last use. Both providers.
/// </summary>
public sealed class ApiKeyTests(PostgresFixture postgres)
{
    private const string Password = PlaybackHarness.AdminPassword;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(AuthHost Host, User User, AuthTokens Tokens)> SignedInAsync(DatabaseKind kind)
    {
        var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var user = await host.CreateUserAsync("anna", Password, UserRole.User, Ct);
        return (host, user, await host.LoginAsync("anna", Password, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Create_returns_the_key_once_with_no_store_and_writes_device_key_and_audit(DatabaseKind kind)
    {
        var (host, user, tokens) = await SignedInAsync(kind);
        await using var _ = host;

        using var response = await host.SendJsonAsync(HttpMethod.Post, ApiKeyApi.KeysPath, tokens.AccessToken, new { name = "  Living room IPTV  " }, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        var created = JsonSerializer.Deserialize<ApiKeyCreated>(body, AuthHost.Json)!;
        using var list = await host.SendAsync(HttpMethod.Get, ApiKeyApi.KeysPath, tokens.AccessToken, Ct);
        var listBody = await list.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.True(ApiKeyText.IsWellFormed(created.Key), created.Key);
        Assert.Equal(("Living room IPTV", host.Clock.GetUtcNow()), (created.Name, created.CreatedAt));
        Assert.DoesNotContain(created.Key, listBody, StringComparison.Ordinal);
        var listed = Assert.Single(JsonNode.Parse(listBody)!.AsArray())!.AsObject();
        Assert.Equal(new[] { "createdAt", "deviceId", "id", "lastUsedAt", "name", "valid" }, listed.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal((created.Id, created.DeviceId, true), (listed["id"]!.GetValue<Guid>(), listed["deviceId"]!.GetValue<Guid>(), listed["valid"]!.GetValue<bool>()));

        await using (var db = await host.DbAsync(Ct))
        {
            var key = await db.ApiKeys.AsNoTracking().SingleAsync(Ct);
            var device = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == created.DeviceId, Ct);
            Assert.Equal((created.Id, user.Id, created.DeviceId, "Living room IPTV", AuthService.HashToken(created.Key), 0L, (DateTimeOffset?)null),
                (key.Id, key.UserId, key.DeviceId, key.Name, key.Hash, key.UserTokenGeneration, key.DeletedAt));
            Assert.Equal((user.Id, "Living room IPTV", DevicePlatforms.ApiKey, (DateTimeOffset?)null), (device.UserId, device.Name, device.Platform, device.AccessRevokedAt));
            Assert.Equal(key.UserId, device.UserId);
        }
        var audit = Assert.Single(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.ApiKeyCreated));
        Assert.Equal((user.Id, user.Id), (audit.UserId, audit.ActorId));
        Assert.Equal(new JsonObject { ["deviceId"] = created.DeviceId.ToString(), ["name"] = "Living room IPTV" }.ToJsonString(), audit.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Names_must_have_1_to_64_characters_without_control_or_format_characters(DatabaseKind kind)
    {
        var (host, _, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var results = new List<(string Name, HttpStatusCode Status, string? Code)>();

        foreach (var name in new[] { "", "   ", new string('a', 65), "Tab\there", "Line\nbreak", "Nul\0", "Bell\u0007", "evil\u202Etxt.exe", "a\u2066b\u2069", "rtl\u200Fmark", "arabic\u061Cmark", "zero\u200Bwidth" })
        {
            using var response = await host.SendJsonAsync(HttpMethod.Post, ApiKeyApi.KeysPath, tokens.AccessToken, new { name }, Ct);
            results.Add((name, response.StatusCode, await AuthHost.CodeAsync(response, Ct)));
        }
        using (var missing = await host.SendJsonAsync(HttpMethod.Post, ApiKeyApi.KeysPath, tokens.AccessToken, new { }, Ct))
            results.Add(("(missing)", missing.StatusCode, await AuthHost.CodeAsync(missing, Ct)));
        var longest = await ApiKeyApi.CreateAsync(host, tokens.AccessToken, " " + new string('b', 64) + " ");

        Assert.All(results, r => Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest), (r.Status, r.Code)));
        Assert.Equal(new string('b', 64), longest.Name);
        Assert.Equal([longest.Id], (await ApiKeyApi.ListAsync(host, tokens.AccessToken)).Select(k => k.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_key_authenticates_users_me_decide_and_channel_play_as_its_own_device(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        Guid libraryId;
        await using (var db = await host.DbAsync(Ct))
            libraryId = await db.Items.Where(i => i.Id == media.ItemId).Select(i => i.LibraryId).SingleAsync(Ct);
        var (userId, tokens) = await PlaybackHarness.AddUserAsync(host, admin, "anna", [libraryId], Ct);
        var key = await ApiKeyApi.CreateAsync(host, tokens.AccessToken);

        using var me = await host.SendAsync(HttpMethod.Get, "/api/v1/users/me", key.Key, Ct);
        var meId = JsonDocument.Parse(await me.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        var decided = await PlaybackHarness.DecideAsync(host, ApiKeyApi.AsTokens(key, userId), media.ItemId, Ct);
        using var play = await host.SendJsonAsync(HttpMethod.Post, $"/api/v1/channels/{Guid.CreateVersion7()}/play", key.Key, new { }, Ct);

        Assert.Equal((HttpStatusCode.OK, userId), (me.StatusCode, meId));
        await using (var db = await host.DbAsync(Ct))
        {
            var session = await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == decided.SessionId, Ct);
            Assert.Equal((userId, key.DeviceId, (DateTimeOffset?)null), (session.UserId, session.DeviceId, session.EndedAt));
        }
        // The handler ran: the caller check passed and the channel lookup answered.
        Assert.Equal(HttpStatusCode.NotFound, play.StatusCode);
        Assert.Equal(LiveTvErrors.ChannelNotFound, await AuthHost.CodeAsync(play, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_26th_key_is_refused_until_one_is_deleted(DatabaseKind kind)
    {
        var (host, _, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var keys = new List<ApiKeyCreated>();
        for (var n = 0; n < ApiKeyFormat.MaxKeysPerUser; n++)
            keys.Add(await ApiKeyApi.CreateAsync(host, tokens.AccessToken, $"Key {n}"));

        using var refused = await host.SendJsonAsync(HttpMethod.Post, ApiKeyApi.KeysPath, tokens.AccessToken, new { name = "One more" }, Ct);
        using (var deleted = await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{keys[3].Id}", tokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var again = await ApiKeyApi.CreateAsync(host, tokens.AccessToken, "One more");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemCodes.ApiKeyLimitReached, await AuthHost.CodeAsync(refused, Ct));
        Assert.Equal(ApiKeyFormat.MaxKeysPerUser, (await ApiKeyApi.ListAsync(host, tokens.AccessToken)).Count);
        Assert.Contains(again.Id, (await ApiKeyApi.ListAsync(host, tokens.AccessToken)).Select(k => k.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_revokes_the_device_hides_the_key_and_audits_ApiKeyDeleted_only(DatabaseKind kind)
    {
        var (host, user, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var bobTokens = await host.LoginAsync("bob", Password, Ct);
        var key = await ApiKeyApi.CreateAsync(host, tokens.AccessToken);
        var other = await ApiKeyApi.CreateAsync(host, tokens.AccessToken, "Other");
        Assert.Equal((HttpStatusCode.OK, (string?)null), await ApiKeyApi.MeAsync(host, key.Key));
        host.Clock.Advance(TimeSpan.FromSeconds(1));

        using (var foreign = await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{key.Id}", bobTokens.AccessToken, Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            Assert.Equal(ProblemCodes.DeviceNotFound, await AuthHost.CodeAsync(foreign, Ct));
        }
        using var deleted = await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{key.Id}", tokens.AccessToken, Ct);
        var afterDelete = await ApiKeyApi.MeAsync(host, key.Key);
        using var twice = await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{key.Id}", tokens.AccessToken, Ct);
        using var unknown = await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{Guid.CreateVersion7()}", tokens.AccessToken, Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.ApiKeyInvalid), afterDelete);
        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.DeviceNotFound), (twice.StatusCode, await AuthHost.CodeAsync(twice, Ct)));
        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.DeviceNotFound), (unknown.StatusCode, await AuthHost.CodeAsync(unknown, Ct)));
        Assert.Equal([other.Id], (await ApiKeyApi.ListAsync(host, tokens.AccessToken)).Select(k => k.Id));
        Assert.Equal((HttpStatusCode.OK, (string?)null), await ApiKeyApi.MeAsync(host, other.Key));
        await using (var db = await host.DbAsync(Ct))
        {
            var row = await db.ApiKeys.AsNoTracking().SingleAsync(k => k.Id == key.Id, Ct);
            var device = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == key.DeviceId, Ct);
            Assert.Equal((host.Clock.GetUtcNow(), host.Clock.GetUtcNow()), (row.DeletedAt, device.AccessRevokedAt));
        }
        var audit = Assert.Single(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.ApiKeyDeleted));
        Assert.Equal((user.Id, user.Id), (audit.UserId, audit.ActorId));
        Assert.Equal(new JsonObject { ["deviceId"] = key.DeviceId.ToString() }.ToJsonString(), audit.Detail);
        Assert.Empty(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.DeviceRevoked));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_key_gets_403_on_interactive_routes(DatabaseKind kind)
    {
        var (host, _, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var key = await ApiKeyApi.CreateAsync(host, tokens.AccessToken);
        var results = new List<(string Route, HttpStatusCode Status, string? Code)>();

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, ApiKeyApi.KeysPath), (HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{key.Id}"),
            (HttpMethod.Get, ApiKeyApi.OwnDevicesPath), (HttpMethod.Delete, $"{ApiKeyApi.OwnDevicesPath}/{key.DeviceId}"),
            (HttpMethod.Post, "/api/v1/auth/logout-all"),
        })
        {
            using var response = await host.SendAsync(method, path, key.Key, Ct);
            results.Add(($"{method} {path}", response.StatusCode, await AuthHost.CodeAsync(response, Ct)));
        }
        using (var create = await host.SendJsonAsync(HttpMethod.Post, ApiKeyApi.KeysPath, key.Key, new { name = "From a key" }, Ct))
            results.Add(("POST keys", create.StatusCode, await AuthHost.CodeAsync(create, Ct)));

        Assert.All(results, r => Assert.Equal((HttpStatusCode.Forbidden, ProblemCodes.ApiKeyForbidden), (r.Status, r.Code)));
        Assert.Equal([(key.Id, true)], (await ApiKeyApi.ListAsync(host, tokens.AccessToken)).Select(k => (k.Id, k.Valid)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task After_logout_all_the_key_is_listed_invalid_and_can_still_be_deleted(DatabaseKind kind)
    {
        var (host, _, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var key = await ApiKeyApi.CreateAsync(host, tokens.AccessToken);
        using (var logoutAll = await host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout-all", tokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, logoutAll.StatusCode);
        var fresh = await host.LoginAsync("anna", Password, Ct);

        var listed = await ApiKeyApi.ListAsync(host, fresh.AccessToken);
        var use = await ApiKeyApi.MeAsync(host, key.Key);
        using var deleted = await host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{key.Id}", fresh.AccessToken, Ct);

        Assert.Equal([(key.Id, false)], listed.Select(k => (k.Id, k.Valid)));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.ApiKeyInvalid), use);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await ApiKeyApi.ListAsync(host, fresh.AccessToken));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task LastUsedAt_is_the_last_seen_time_of_the_key_device_after_the_activity_flush(DatabaseKind kind)
    {
        var (host, user, tokens) = await SignedInAsync(kind);
        await using var _ = host;
        var key = await ApiKeyApi.CreateAsync(host, tokens.AccessToken);
        host.Clock.Advance(TimeSpan.FromHours(2));
        var usedAt = host.Clock.GetUtcNow();
        var fresh = await host.RefreshAsync(tokens.RefreshToken, Ct);

        Assert.Equal((HttpStatusCode.OK, (string?)null), await ApiKeyApi.MeAsync(host, key.Key));
        var beforeFlush = Assert.Single(await ApiKeyApi.ListAsync(host, fresh.AccessToken)).LastUsedAt;
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await host.Service<ActivityBuffer>().FlushAsync(Ct);
        var afterFlush = Assert.Single(await ApiKeyApi.ListAsync(host, fresh.AccessToken)).LastUsedAt;

        Assert.Equal(key.CreatedAt, beforeFlush);
        Assert.Equal(usedAt, afterFlush);
        await using var db = await host.DbAsync(Ct);
        Assert.Equal(usedAt, await db.Devices.Where(d => d.Id == key.DeviceId).Select(d => d.LastSeenAt).SingleAsync(Ct));
        Assert.Equal(usedAt, await db.Users.Where(u => u.Id == user.Id).Select(u => u.LastActivityAt).SingleAsync(Ct));
    }
}
