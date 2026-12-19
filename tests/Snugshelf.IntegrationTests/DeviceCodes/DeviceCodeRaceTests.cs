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
/// Races of the device code flow (D138 decision 7): the second request runs inside the save of the first (before its
/// write transaction), after both have read the same <c>Version</c>. Both providers.
/// </summary>
public sealed class DeviceCodeRaceTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_parallel_redemptions_of_an_approved_code_sign_in_exactly_once(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, started.UserCode);
        (HttpStatusCode, string?) inner = default;
        rig.Hook.Arm(SaveHook.IsRedemption, async () =>
        {
            // The second poll is allowed again only after the interval since the first one.
            rig.Host.Clock.Advance(Interval);
            using var second = await rig.PollAsync(started.DeviceCode);
            inner = await OutcomeAsync(second);
        });

        using var first = await rig.PollAsync(started.DeviceCode);

        Assert.Equal(((HttpStatusCode.OK, (string?)null), (HttpStatusCode.BadRequest, (string?)ProblemCodes.DeviceCodeInvalid)),
            (inner, await OutcomeAsync(first)));
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.Equal(1, await db.Devices.CountAsync(d => d.Platform == "android-tv", Ct));
        Assert.Single(await rig.AuditsAsync(SecurityAuditKind.Login), a => a.Detail["deviceCode"] is not null);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Of_two_parallel_approvals_by_different_users_one_wins(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        (HttpStatusCode, string?) bob = default;
        rig.Hook.Arm(SaveHook.IsApproval, async () =>
        {
            using var response = await rig.UserCodeAsync("approve", rig.BobTokens.AccessToken, started.UserCode);
            bob = await OutcomeAsync(response);
        });

        using var alice = await rig.UserCodeAsync("approve", rig.AliceTokens.AccessToken, started.UserCode);

        Assert.Equal(((HttpStatusCode.NoContent, (string?)null), (HttpStatusCode.BadRequest, (string?)ProblemCodes.CodeInvalid)),
            (bob, await OutcomeAsync(alice)));
        Assert.Equal(rig.Bob.Id, (await rig.CodeRowAsync(started.DeviceCode)).ApprovedBy);
        var approval = Assert.Single(await rig.AuditsAsync(SecurityAuditKind.DeviceCodeApproved));
        Assert.Equal((rig.Bob.Id, rig.Bob.Id), (approval.Row.UserId, approval.Row.ActorId));

        rig.Host.Clock.Advance(Interval);
        using var poll = await rig.PollAsync(started.DeviceCode);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.Equal(rig.Bob.Id, (await db.Devices.SingleAsync(d => d.Platform == "android-tv", Ct)).UserId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Approved_and_denied_are_final(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var denied = await rig.StartCodeAsync();
        var redeemed = await rig.StartCodeAsync();
        var approved = await rig.StartCodeAsync();
        using (var deny = await rig.UserCodeAsync("deny", rig.AliceTokens.AccessToken, denied.UserCode))
            Assert.Equal(HttpStatusCode.NoContent, deny.StatusCode);
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, redeemed.UserCode);
        using (var poll = await rig.PollAsync(redeemed.DeviceCode))
            Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, approved.UserCode);

        var outcomes = new List<(HttpStatusCode, string?)>();
        var attempts = new[] { ("approve", denied), ("deny", redeemed), ("approve", redeemed), ("deny", approved), ("approve", approved) };
        for (var i = 0; i < attempts.Length; i++)
        {
            // Each from its own address, so the wrong-code throttle of decision 7 stays out of the way.
            var (action, code) = attempts[i];
            using var response = await rig.UserCodeAsync(action, rig.BobTokens.AccessToken, code.UserCode, IPAddress.Parse($"198.51.100.{30 + i}"));
            outcomes.Add(await OutcomeAsync(response));
        }

        Assert.Equal(Enumerable.Repeat((HttpStatusCode.BadRequest, (string?)ProblemCodes.CodeInvalid), attempts.Length), outcomes);
        var rows = new[] { await rig.CodeRowAsync(denied.DeviceCode), await rig.CodeRowAsync(redeemed.DeviceCode), await rig.CodeRowAsync(approved.DeviceCode) };
        Assert.Equal([((Guid?)null, true, false), (rig.Alice.Id, false, true), (rig.Alice.Id, false, false)],
            rows.Select(r => (r.ApprovedBy, r.DeniedAt is not null, r.RedeemedAt is not null)));
        rig.Host.Clock.Advance(Interval);
        using var stillApproved = await rig.PollAsync(approved.DeviceCode);
        Assert.Equal(HttpStatusCode.OK, stillApproved.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_parallel_login_of_the_approver_does_not_burn_the_code(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, started.UserCode);
        // Later than the sign-in of the rig, so both sign-ins move LastLoginAt of the same user.
        rig.Host.Clock.Advance(TimeSpan.FromSeconds(1));
        HttpStatusCode? login = null;
        rig.Hook.Arm(SaveHook.IsRedemption, async () =>
        {
            rig.Host.Clock.Advance(TimeSpan.FromMilliseconds(1));
            using var response = await rig.Host.LoginResponseAsync("alice", Password, null, Ct);
            login = response.StatusCode;
        });

        using var poll = await rig.PollAsync(started.DeviceCode);

        Assert.Equal(((HttpStatusCode?)HttpStatusCode.OK, HttpStatusCode.OK), (login, poll.StatusCode));
        var code = await rig.CodeRowAsync(started.DeviceCode);
        await using var db = await rig.Host.DbAsync(Ct);
        var tv = await db.Devices.AsNoTracking().SingleAsync(d => d.Platform == "android-tv", Ct);
        Assert.Equal((rig.Alice.Id, tv.Id), (tv.UserId, code.DeviceId));
        Assert.Equal(3, await db.Devices.CountAsync(d => d.UserId == rig.Alice.Id, Ct));
        Assert.Single(await rig.AuditsAsync(SecurityAuditKind.Login), a => a.Detail["deviceCode"] is not null);
    }
}
