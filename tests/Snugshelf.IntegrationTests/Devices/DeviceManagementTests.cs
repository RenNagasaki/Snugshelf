using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Devices;

/// <summary>
/// Device management (D138 decision 6): the own list with <c>current</c> and API key devices, revoking an own device
/// (sessions, access and refresh tokens end), the calling device and foreign ids, the admin list with user filter,
/// <c>includeRevoked</c> and cursor, admin revocation with its audits. Both providers.
/// </summary>
public sealed class DeviceManagementTests(PostgresFixture postgres)
{
    private const string Password = PlaybackHarness.AdminPassword;
    private const string AdminDevicesPath = "/api/v1/devices";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<DevicePage> AdminListAsync(AuthHost host, string accessToken, string query = "")
    {
        using var response = await host.SendAsync(HttpMethod.Get, AdminDevicesPath + query, accessToken, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<DevicePage>(AuthHost.Json, Ct))!;
    }

    private static async Task<(HttpStatusCode Status, string? Code)> DeleteAsync(AuthHost host, string path, string accessToken)
    {
        using var response = await host.SendAsync(HttpMethod.Delete, path, accessToken, Ct);
        return (response.StatusCode, await AuthHost.CodeAsync(response, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_own_list_marks_the_calling_device_and_the_api_key_device(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("anna", Password, UserRole.User, Ct);
        await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var first = await host.LoginAsync("anna", Password, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await host.LoginAsync("anna", Password, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var key = await ApiKeyApi.CreateAsync(host, first.AccessToken, "Script");
        await host.LoginAsync("bob", Password, Ct);

        var devices = await ApiKeyApi.OwnDevicesAsync(host, first.AccessToken);

        Assert.Equal(
            new[]
            {
                (key.DeviceId, "Script", DevicePlatforms.ApiKey, false, (Guid?)key.Id, (DateTimeOffset?)null),
                (second.DeviceId, "Test", "test", false, null, null),
                (first.DeviceId, "Test", "test", true, null, null),
            },
            devices.Select(d => (d.Id, d.Name, d.Platform, d.Current, d.ApiKeyId, d.RevokedAt)));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Revoking_an_own_device_ends_its_session_access_and_refresh_and_audits_DeviceRevoked(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        Guid libraryId;
        await using (var db = await host.DbAsync(Ct))
            libraryId = await db.Items.Where(i => i.Id == media.ItemId).Select(i => i.LibraryId).SingleAsync(Ct);
        var (userId, phone) = await PlaybackHarness.AddUserAsync(host, admin, "anna", [libraryId], Ct);
        var tv = await PlaybackHarness.NewDeviceAsync(host, "anna", Ct);
        var session = await PlaybackHarness.DecideAsync(host, tv, media.ItemId, Ct);
        host.Clock.Advance(TimeSpan.FromSeconds(1));

        var revoked = await DeleteAsync(host, $"{ApiKeyApi.OwnDevicesPath}/{tv.DeviceId}", phone.AccessToken);
        var access = await ApiKeyApi.MeAsync(host, tv.AccessToken);
        using var refresh = await host.RefreshResponseAsync(tv.RefreshToken, Ct);
        var listed = await ApiKeyApi.OwnDevicesAsync(host, phone.AccessToken);

        Assert.Equal((HttpStatusCode.NoContent, (string?)null), revoked);
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked), access);
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.RefreshRevoked), (refresh.StatusCode, await AuthHost.CodeAsync(refresh, Ct)));
        Assert.Equal((HttpStatusCode.OK, (string?)null), await ApiKeyApi.MeAsync(host, phone.AccessToken));
        Assert.Equal([(tv.DeviceId, (DateTimeOffset?)host.Clock.GetUtcNow()), (phone.DeviceId, null)],
            listed.OrderBy(d => d.Id == phone.DeviceId).Select(d => (d.Id, d.RevokedAt)));
        await using (var db = await host.DbAsync(Ct))
        {
            var row = await db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == session.SessionId, Ct);
            Assert.Equal(SessionEndReason.Revoked, row.EndReason);
        }
        var audit = Assert.Single(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.DeviceRevoked));
        Assert.Equal((userId, userId), (audit.UserId, audit.ActorId));
        Assert.Equal(new JsonObject { ["deviceId"] = tv.DeviceId.ToString(), ["platform"] = "test" }.ToJsonString(), audit.Detail);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Revoking_the_calling_device_signs_it_out_and_foreign_or_unknown_ids_are_404(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("anna", Password, UserRole.User, Ct);
        await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var anna = await host.LoginAsync("anna", Password, Ct);
        var bob = await host.LoginAsync("bob", Password, Ct);
        var bobKey = await ApiKeyApi.CreateAsync(host, bob.AccessToken);
        host.Clock.Advance(TimeSpan.FromSeconds(1));

        var foreign = await DeleteAsync(host, $"{ApiKeyApi.OwnDevicesPath}/{bob.DeviceId}", anna.AccessToken);
        var foreignKey = await DeleteAsync(host, $"{ApiKeyApi.OwnDevicesPath}/{bobKey.DeviceId}", anna.AccessToken);
        var unknown = await DeleteAsync(host, $"{ApiKeyApi.OwnDevicesPath}/{Guid.CreateVersion7()}", anna.AccessToken);
        var self = await DeleteAsync(host, $"{ApiKeyApi.OwnDevicesPath}/{anna.DeviceId}", anna.AccessToken);
        var afterwards = await ApiKeyApi.MeAsync(host, anna.AccessToken);

        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.DeviceNotFound), foreign);
        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.DeviceNotFound), foreignKey);
        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.DeviceNotFound), unknown);
        Assert.Equal((HttpStatusCode.NoContent, (string?)null), self);
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked), afterwards);
        Assert.Equal((HttpStatusCode.OK, (string?)null), await ApiKeyApi.MeAsync(host, bob.AccessToken));
        Assert.Equal((HttpStatusCode.OK, (string?)null), await ApiKeyApi.MeAsync(host, bobKey.Key));
        var audit = Assert.Single(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.DeviceRevoked));
        Assert.Equal((anna.UserId, anna.UserId, anna.DeviceId.ToString()), (audit.UserId, audit.ActorId, ApiKeyApi.Detail(audit)["deviceId"]!.GetValue<string>()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_admin_lists_devices_of_all_users_by_last_seen_with_filter_cursor_and_revoked_ones(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var root = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        var annaUser = await host.CreateUserAsync("anna", Password, UserRole.User, Ct);
        var bobUser = await host.CreateUserAsync("bob", Password, UserRole.User, Ct);
        var rootTokens = await host.LoginAsync("root", Password, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var anna1 = await host.LoginAsync("anna", Password, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var bob = await host.LoginAsync("bob", Password, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var anna2 = await host.LoginAsync("anna", Password, Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        // No clock step after the last request: a flush of the activity buffer would move bob's last seen time.
        var bobKey = await ApiKeyApi.CreateAsync(host, bob.AccessToken, "Bob script");

        var all = await AdminListAsync(host, rootTokens.AccessToken);
        var annas = await AdminListAsync(host, rootTokens.AccessToken, $"?userId={annaUser.Id}");
        var paged = new List<AdminDeviceView>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await AdminListAsync(host, rootTokens.AccessToken, "?limit=2" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            paged.AddRange(page.Items);
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(
            new[]
            {
                (bobKey.DeviceId, bobUser.Id, "bob", "Bob script", (Guid?)bobKey.Id, false),
                (anna2.DeviceId, annaUser.Id, "anna", "Test", null, false),
                (bob.DeviceId, bobUser.Id, "bob", "Test", null, false),
                (anna1.DeviceId, annaUser.Id, "anna", "Test", null, false),
                (rootTokens.DeviceId, root.Id, "root", "Test", null, false),
            },
            all.Items.Select(d => (d.Id, d.UserId, d.UserName, d.Name, d.ApiKeyId, d.ApiKeyDeleted)));
        Assert.Null(all.NextCursor);
        Assert.Equal([anna2.DeviceId, anna1.DeviceId], annas.Items.Select(d => d.Id));
        Assert.Equal(all.Items.Select(d => d.Id), paged.Select(d => d.Id));
        Assert.Equal(3, pages);

        foreach (var invalid in new[] { "?cursor=nonsense", "?limit=0", "?limit=201", $"?cursor={Uri.EscapeDataString(Convert.ToBase64String([1, 2, 3]))}" })
        {
            using var response = await host.SendAsync(HttpMethod.Get, AdminDevicesPath + invalid, rootTokens.AccessToken, Ct);
            Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest), (response.StatusCode, await AuthHost.CodeAsync(response, Ct)));
        }
        Assert.Equal(5, (await AdminListAsync(host, rootTokens.AccessToken, "?limit=200")).Items.Count);

        // Revoke bob's key device as admin: ApiKeyDeleted, hidden by default, marked with includeRevoked.
        Assert.Equal((HttpStatusCode.NoContent, (string?)null), await DeleteAsync(host, $"{AdminDevicesPath}/{bobKey.DeviceId}", rootTokens.AccessToken));
        var withoutRevoked = await AdminListAsync(host, rootTokens.AccessToken);
        var withRevoked = await AdminListAsync(host, rootTokens.AccessToken, "?includeRevoked=true");
        var bobsOwn = await ApiKeyApi.OwnDevicesAsync(host, bob.AccessToken);

        Assert.DoesNotContain(bobKey.DeviceId, withoutRevoked.Items.Select(d => d.Id));
        var revokedKeyDevice = Assert.Single(withRevoked.Items, d => d.Id == bobKey.DeviceId);
        Assert.Equal(((Guid?)bobKey.Id, true, (DateTimeOffset?)host.Clock.GetUtcNow()), (revokedKeyDevice.ApiKeyId, revokedKeyDevice.ApiKeyDeleted, revokedKeyDevice.RevokedAt));
        Assert.Equal(5, withRevoked.Items.Count);
        Assert.Equal([bob.DeviceId], bobsOwn.Select(d => d.Id));
        var deletedAudit = Assert.Single(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.ApiKeyDeleted));
        Assert.Equal((bobUser.Id, root.Id), (deletedAudit.UserId, deletedAudit.ActorId));
        Assert.Equal(new JsonObject { ["deviceId"] = bobKey.DeviceId.ToString() }.ToJsonString(), deletedAudit.Detail);
        Assert.Empty(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.DeviceRevoked));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Admin_revocation_of_a_plain_device_audits_once_and_a_second_one_changes_nothing(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var root = await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        var annaUser = await host.CreateUserAsync("anna", Password, UserRole.User, Ct);
        var rootTokens = await host.LoginAsync("root", Password, Ct);
        var anna = await host.LoginAsync("anna", Password, Ct);
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        var revokedAt = host.Clock.GetUtcNow();

        var first = await DeleteAsync(host, $"{AdminDevicesPath}/{anna.DeviceId}", rootTokens.AccessToken);
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        var second = await DeleteAsync(host, $"{AdminDevicesPath}/{anna.DeviceId}", rootTokens.AccessToken);
        var unknown = await DeleteAsync(host, $"{AdminDevicesPath}/{Guid.CreateVersion7()}", rootTokens.AccessToken);
        var access = await ApiKeyApi.MeAsync(host, anna.AccessToken);

        Assert.Equal((HttpStatusCode.NoContent, (string?)null), first);
        Assert.Equal((HttpStatusCode.NoContent, (string?)null), second);
        Assert.Equal((HttpStatusCode.NotFound, ProblemCodes.DeviceNotFound), unknown);
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked), access);
        await using (var db = await host.DbAsync(Ct))
            Assert.Equal(revokedAt, await db.Devices.Where(d => d.Id == anna.DeviceId).Select(d => d.AccessRevokedAt).SingleAsync(Ct));
        var audit = Assert.Single(await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.DeviceRevoked));
        Assert.Equal((annaUser.Id, root.Id), (audit.UserId, audit.ActorId));
        Assert.Equal(new JsonObject { ["deviceId"] = anna.DeviceId.ToString(), ["platform"] = "test" }.ToJsonString(), audit.Detail);

        // A later login adopts the signed-out device (D56); revoking it again then counts as a new revocation.
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        var adopted = await host.LoginAsync("anna", Password, Ct, anna.DeviceId);
        Assert.Equal(anna.DeviceId, adopted.DeviceId);
        Assert.Null(Assert.Single((await AdminListAsync(host, rootTokens.AccessToken, $"?userId={annaUser.Id}")).Items).RevokedAt);
        Assert.Equal((HttpStatusCode.NoContent, (string?)null), await DeleteAsync(host, $"{AdminDevicesPath}/{anna.DeviceId}", rootTokens.AccessToken));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.TokenRevoked), await ApiKeyApi.MeAsync(host, adopted.AccessToken));
        Assert.Equal(2, (await ApiKeyApi.AuditsAsync(host, SecurityAuditKind.DeviceRevoked)).Count);
    }
}
