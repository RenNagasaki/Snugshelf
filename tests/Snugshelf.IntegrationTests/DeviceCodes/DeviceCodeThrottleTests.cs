using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.DeviceCodes;
using Snugshelf.Server.Http;
using static Snugshelf.IntegrationTests.DeviceCodes.DeviceCodeRig;

namespace Snugshelf.IntegrationTests.DeviceCodes;

/// <summary>
/// Brute force against user codes and floods of starts (D138 decision 7): wrong user codes are throttled per user and
/// per address, open codes are capped per client partition and in total. Both providers.
/// </summary>
public sealed class DeviceCodeThrottleTests(PostgresFixture postgres)
{
    private const string WrongCode = "ZZZZ-ZZZZ";

    private static readonly (HttpStatusCode, string?) Invalid = (HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid);
    private static readonly (HttpStatusCode, string?) Throttled = (HttpStatusCode.TooManyRequests, ProblemCodes.TooManyAttempts);
    private static readonly (HttpStatusCode, string?) Ok = (HttpStatusCode.OK, null);

    private static async Task<(HttpStatusCode, string?)> TryAsync(DeviceCodeRig rig, string action, string accessToken, string userCode,
        IPAddress? from = null)
    {
        using var response = await rig.UserCodeAsync(action, accessToken, userCode, from);
        return await OutcomeAsync(response);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Wrong_user_codes_are_throttled_with_retry_after_and_audited(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        var token = rig.AliceTokens.AccessToken;

        var outcomes = new List<(HttpStatusCode, string?)>();
        foreach (var action in new[] { "lookup", "approve", "deny", "lookup" })
            outcomes.Add(await TryAsync(rig, action, token, WrongCode));
        using var throttled = await rig.UserCodeAsync("approve", token, started.UserCode);
        outcomes.Add(await OutcomeAsync(throttled));

        Assert.Equal([Invalid, Invalid, Invalid, Invalid, Throttled], outcomes);
        Assert.Equal("1", throttled.Headers.RetryAfter?.ToString());
        var failed = Assert.Single(await rig.AuditsAsync(SecurityAuditKind.LoginFailed));
        Assert.Equal((rig.Alice.Id, "198.51.100.20", "user_code", 4),
            (failed.Row.UserId, failed.Row.Ip, failed.Detail["reason"]!.GetValue<string>(), failed.Detail["count"]!.GetValue<int>()));
        Assert.Null((await rig.CodeRowAsync(started.DeviceCode)).ApprovedBy);

        rig.Host.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal((HttpStatusCode.NoContent, (string?)null), await TryAsync(rig, "approve", token, started.UserCode));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Looking_up_an_own_code_does_not_reset_the_failures(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        var token = rig.AliceTokens.AccessToken;

        var outcomes = new List<(HttpStatusCode, string?)>();
        for (var i = 0; i < 3; i++)
            outcomes.Add(await TryAsync(rig, "lookup", token, WrongCode));
        outcomes.Add(await TryAsync(rig, "lookup", token, started.UserCode));
        outcomes.Add(await TryAsync(rig, "lookup", token, WrongCode));
        outcomes.Add(await TryAsync(rig, "lookup", token, started.UserCode));

        Assert.Equal([Invalid, Invalid, Invalid, Ok, Invalid, Throttled], outcomes);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Wrong_codes_count_per_address_over_all_users_and_an_approval_keeps_the_address_count(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        var elsewhere = IPAddress.Parse("192.0.2.40");

        var outcomes = new List<(HttpStatusCode, string?)>();
        for (var i = 0; i < 4; i++)
            outcomes.Add(await TryAsync(rig, "lookup", rig.AliceTokens.AccessToken, WrongCode));
        outcomes.Add(await TryAsync(rig, "lookup", rig.BobTokens.AccessToken, started.UserCode));
        outcomes.Add(await TryAsync(rig, "lookup", rig.BobTokens.AccessToken, started.UserCode, elsewhere));

        Assert.Equal([Invalid, Invalid, Invalid, Invalid, Throttled, Ok], outcomes);

        // An approval clears the user's key, not the address key: 3 + 1 failures there throttle the next try.
        var other = IPAddress.Parse("192.0.2.41");
        for (var i = 0; i < 3; i++)
            Assert.Equal(Invalid, await TryAsync(rig, "lookup", rig.AliceTokens.AccessToken, WrongCode, other));
        Assert.Equal((HttpStatusCode.NoContent, (string?)null), await TryAsync(rig, "approve", rig.AliceTokens.AccessToken, started.UserCode, other));
        var second = await rig.StartCodeAsync();
        Assert.Equal(Invalid, await TryAsync(rig, "lookup", rig.AliceTokens.AccessToken, WrongCode, other));
        Assert.Equal(Throttled, await TryAsync(rig, "lookup", rig.AliceTokens.AccessToken, second.UserCode, other));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Open_codes_are_capped_per_client_partition(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var ipv4 = IPAddress.Parse("203.0.113.5");
        var firstOfNetwork = IPAddress.Parse("2001:db8:1:1::1");
        var secondOfNetwork = IPAddress.Parse("2001:db8:1:1::2");

        var first = await rig.StartCodeAsync(ipv4);
        for (var i = 1; i < DeviceCodeRules.MaxOpenPerPartition; i++)
            await rig.StartCodeAsync(ipv4);
        for (var i = 0; i < DeviceCodeRules.MaxOpenPerPartition; i++)
            await rig.StartCodeAsync(firstOfNetwork);
        rig.Host.Clock.Advance(TimeSpan.FromSeconds(100));

        using var eleventh = await rig.StartResponseAsync(ipv4);
        using var sameNetwork = await rig.StartResponseAsync(secondOfNetwork);
        using var otherPartition = await rig.StartResponseAsync(IPAddress.Parse("198.51.100.7"));

        Assert.Equal([Throttled, Throttled, Ok], [await OutcomeAsync(eleventh), await OutcomeAsync(sameNetwork), await OutcomeAsync(otherPartition)]);
        Assert.Equal(("500", "500"), (eleventh.Headers.RetryAfter?.ToString(), sameNetwork.Headers.RetryAfter?.ToString()));

        // A denied code is no longer open and frees its place.
        Assert.Equal((HttpStatusCode.NoContent, (string?)null), await TryAsync(rig, "deny", rig.AliceTokens.AccessToken, first.UserCode));
        using var afterDeny = await rig.StartResponseAsync(ipv4);
        Assert.Equal(Ok, await OutcomeAsync(afterDeny));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Open_codes_are_capped_in_total_until_the_oldest_expires(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres,
            s => s.AddSingleton(new DeviceCodeLimits { MaxOpenTotal = 3 }));
        for (var i = 0; i < 3; i++)
            await rig.StartCodeAsync(IPAddress.Parse($"203.0.113.{20 + i}"));

        using var full = await rig.StartResponseAsync(IPAddress.Parse("203.0.113.30"));
        Assert.Equal(Throttled, await OutcomeAsync(full));
        Assert.Equal("600", full.Headers.RetryAfter?.ToString());

        rig.Host.Clock.Advance(TimeSpan.FromSeconds(600));
        using var afterExpiry = await rig.StartResponseAsync(IPAddress.Parse("203.0.113.30"));
        Assert.Equal(Ok, await OutcomeAsync(afterExpiry));
    }
}
