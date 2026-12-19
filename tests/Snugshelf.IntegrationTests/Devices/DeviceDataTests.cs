using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Devices;

/// <summary>Deleting a user through the API with an API key and an approved device code (D138 decisions 7 and 8). Both providers.</summary>
public sealed class DeviceDataTests(PostgresFixture postgres)
{
    private const string Password = "correct horse battery";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Deleting_a_user_removes_its_key_and_key_device_and_keeps_its_approved_code_without_approver(DatabaseKind kind)
    {
        await using var host = await AuthHost.StartAsync(kind, postgres, Ct);
        await host.CreateUserAsync("root", Password, UserRole.Admin, Ct);
        var anna = await host.CreateUserAsync("anna", Password, UserRole.User, Ct);
        var root = await host.LoginAsync("root", Password, Ct);
        var now = host.Clock.GetUtcNow();
        var keyDevice = new Device { UserId = anna.Id, Name = "IPTV", Platform = "api-key", CreatedAt = now, LastSeenAt = now };
        var key = new ApiKey { UserId = anna.Id, DeviceId = keyDevice.Id, Name = "IPTV", Hash = new string('a', 64), CreatedAt = now };
        var code = new DeviceCode
        {
            DeviceCodeHash = new string('c', 64),
            UserCodeHash = new string('u', 64),
            DeviceName = "Living room",
            Platform = "android-tv",
            RequestIp = "198.51.100.7",
            RequestPartition = "198.51.100.7",
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(10),
            ApprovedBy = anna.Id,
            ApprovedAt = now,
            ApprovedUserGeneration = anna.TokenGeneration,
        };
        await using (var db = await host.DbAsync(Ct))
        {
            db.Devices.Add(keyDevice);
            db.ApiKeys.Add(key);
            db.DeviceCodes.Add(code);
            await db.SaveChangesAsync(Ct);
        }

        using (var delete = await host.SendAsync(HttpMethod.Delete, $"/api/v1/users/{anna.Id}", root.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        await using var check = await host.DbAsync(Ct);
        Assert.Equal(0, await check.ApiKeys.CountAsync(Ct));
        Assert.Equal(0, await check.Devices.CountAsync(d => d.Id == keyDevice.Id, Ct));
        var kept = await check.DeviceCodes.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((code.Id, (Guid?)null, (DateTimeOffset?)now), (kept.Id, kept.ApprovedBy, kept.ApprovedAt));
    }
}
