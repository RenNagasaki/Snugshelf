using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;

namespace Snugshelf.IntegrationTests.Auth;

/// <summary>A login never takes or names an API key device (D138 decision 5). Both providers.</summary>
public sealed class LoginDeviceTests(PostgresFixture postgres)
{
    private const string Password = "correct horse battery";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AuthTokens> LoginAsync(AuthHost host, Guid? deviceId, string platform, string deviceName = "Phone")
    {
        using var response = await host.Client.PostAsJsonAsync("/api/v1/auth/login",
            new { username = "anna", password = Password, deviceId, deviceName, platform, appVersion = "1.0" }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AuthTokens>(AuthHost.Json, Ct))!;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_login_with_the_id_of_an_api_key_device_gets_a_new_device(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        var anna = await host.CreateUserAsync("anna", Password, UserRole.User, Ct);
        var now = host.Clock.GetUtcNow();
        var keyDevice = new Device { UserId = anna.Id, Name = "IPTV", Platform = "api-key", CreatedAt = now, LastSeenAt = now };
        await using (var db = await host.DbAsync(Ct))
        {
            db.Devices.Add(keyDevice);
            db.ApiKeys.Add(new ApiKey { UserId = anna.Id, DeviceId = keyDevice.Id, Name = "IPTV", Hash = new string('a', 64), CreatedAt = now });
            await db.SaveChangesAsync(Ct);
        }

        var tokens = await LoginAsync(host, keyDevice.Id, "ios");

        Assert.NotEqual(keyDevice.Id, tokens.DeviceId);
        await using var check = await host.DbAsync(Ct);
        var devices = await check.Devices.AsNoTracking().Where(d => d.UserId == anna.Id).OrderBy(d => d.Name).ToListAsync(Ct);
        Assert.Equal(
            [("IPTV", "api-key", keyDevice.Id), ("Phone", "ios", tokens.DeviceId)],
            devices.Select(d => (d.Name, d.Platform, d.Id)));
        Assert.Equal(0, await check.RefreshTokens.CountAsync(t => t.DeviceId == keyDevice.Id, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Platform_api_key_in_any_case_is_stored_as_unknown_for_a_new_and_an_adopted_device(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("anna", Password, UserRole.User, Ct);

        var created = await LoginAsync(host, null, "API-Key");
        var normal = await LoginAsync(host, null, "android-tv", "TV");
        var adopted = await LoginAsync(host, normal.DeviceId, " api-key ", "TV");

        Assert.Equal(normal.DeviceId, adopted.DeviceId);
        await using var check = await host.DbAsync(Ct);
        Assert.Equal("unknown", (await check.Devices.AsNoTracking().SingleAsync(d => d.Id == created.DeviceId, Ct)).Platform);
        Assert.Equal("unknown", (await check.Devices.AsNoTracking().SingleAsync(d => d.Id == normal.DeviceId, Ct)).Platform);
        Assert.Equal(2, await check.Devices.CountAsync(Ct));
    }
}
