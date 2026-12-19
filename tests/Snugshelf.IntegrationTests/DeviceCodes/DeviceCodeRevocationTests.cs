using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;
using static Snugshelf.IntegrationTests.DeviceCodes.DeviceCodeRig;

namespace Snugshelf.IntegrationTests.DeviceCodes;

/// <summary>
/// An approval holds only while the approver's sign-ins hold (D138 decision 7): a raised generation, a disable or the
/// deletion of the approver between approve and poll makes the code invalid. Both providers.
/// </summary>
public sealed class DeviceCodeRevocationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task AssertInvalidAsync(DeviceCodeRig rig, string deviceCode)
    {
        rig.Host.Clock.Advance(TimeSpan.FromSeconds(5));
        using var poll = await rig.PollAsync(deviceCode);
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.DeviceCodeInvalid), await OutcomeAsync(poll));
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.Equal(0, await db.Devices.CountAsync(d => d.Platform == "android-tv", Ct));
        Assert.Null((await rig.CodeRowAsync(deviceCode)).RedeemedAt);
        Assert.DoesNotContain(await rig.AuditsAsync(SecurityAuditKind.Login), a => a.Detail["deviceCode"] is not null);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Logout_all_of_the_approver_between_approve_and_poll_makes_the_code_invalid(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, started.UserCode);

        using (var logoutAll = await rig.Host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout-all", rig.AliceTokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, logoutAll.StatusCode);

        await AssertInvalidAsync(rig, started.DeviceCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_disabled_approver_makes_the_code_invalid(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, started.UserCode);

        using (var disable = await rig.Host.SendAsync(HttpMethod.Post, $"/api/v1/users/{rig.Alice.Id}/disable", rig.RootTokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);

        await AssertInvalidAsync(rig, started.DeviceCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleted_approver_makes_the_code_invalid(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, started.UserCode);

        using (var delete = await rig.Host.SendAsync(HttpMethod.Delete, $"/api/v1/users/{rig.Alice.Id}", rig.RootTokens.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        Assert.Null((await rig.CodeRowAsync(started.DeviceCode)).ApprovedBy);
        await AssertInvalidAsync(rig, started.DeviceCode);
    }
}
