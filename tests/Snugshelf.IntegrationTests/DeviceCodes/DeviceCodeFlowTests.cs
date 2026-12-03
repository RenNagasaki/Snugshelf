using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.DeviceCodes;
using Snugshelf.Server.Http;
using static Snugshelf.IntegrationTests.DeviceCodes.DeviceCodeRig;

namespace Snugshelf.IntegrationTests.DeviceCodes;

/// <summary>Device code login end to end through the API (D138 decision 7). Both providers.</summary>
public sealed class DeviceCodeFlowTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_start_answers_both_codes_and_links_to_the_request_host(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var now = rig.Host.Clock.GetUtcNow();

        using var response = await rig.StartResponseAsync(Tv);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var started = (await response.Content.ReadFromJsonAsync<DeviceCodeStarted>(AuthHost.Json, Ct))!;

        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$", started.UserCode);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", started.DeviceCode);
        Assert.Equal(("http://localhost/#/link", "http://localhost/#/link?code=" + started.UserCode, 600, 5),
            (started.VerificationUri, started.VerificationUriComplete, started.ExpiresIn, started.Interval));
        var row = await rig.CodeRowAsync(started.DeviceCode);
        Assert.Equal(
            (AccessCodes.HashInput(started.UserCode, 8), "Living room TV", "android-tv", "2.1.0", "203.0.113.10", "203.0.113.10", now, now.AddSeconds(600)),
            (row.UserCodeHash, row.DeviceName, row.Platform, row.AppVersion, row.RequestIp, row.RequestPartition, row.CreatedAt, row.ExpiresAt));
        Assert.Equal((null, null, null, null, null, null), (row.LastPolledAt, row.ApprovedBy, row.ApprovedAt, row.DeniedAt, row.RedeemedAt, row.DeviceId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Under_a_base_url_the_links_carry_it_also_when_the_proxy_strips_the_prefix(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres, settings: ("Http:BaseUrl", "/snugshelf"));

        var uris = new List<string>();
        foreach (var path in new[] { "/snugshelf/api/v1/auth/device-code", "/api/v1/auth/device-code" })
        {
            using var response = await rig.StartResponseAsync(Tv, path: path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var started = (await response.Content.ReadFromJsonAsync<DeviceCodeStarted>(AuthHost.Json, Ct))!;
            uris.Add(started.VerificationUri);
            Assert.Equal("http://localhost/snugshelf/#/link?code=" + started.UserCode, started.VerificationUriComplete);
        }
        Assert.Equal(["http://localhost/snugshelf/#/link", "http://localhost/snugshelf/#/link"], uris);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_start_without_a_clean_name_or_with_a_reserved_or_malformed_platform_or_app_version_is_refused(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        object[] bodies =
        [
            new { deviceName = "TV", platform = "api-key" },
            new { deviceName = "TV", platform = "web" },
            new { deviceName = "TV", platform = "Android-TV" },
            new { deviceName = "TV", platform = "android tv" },
            new { deviceName = "TV", platform = "android\n" },
            new { deviceName = "TV", platform = "" },
            new { deviceName = "TV", platform = new string('a', 41) },
            new { deviceName = "TV" },
            new { deviceName = "  ", platform = "android-tv" },
            new { platform = "android-tv" },
            new { deviceName = "Living room \u202Evt", platform = "android-tv" },
            new { deviceName = "TV\u0007", platform = "android-tv" },
            new { deviceName = "TV\u2066x\u2069", platform = "android-tv" },
            new { deviceName = "TV\u200E", platform = "android-tv" },
            new { deviceName = "TV\u061C", platform = "android-tv" },
            new { deviceName = "TV", platform = "android-tv", appVersion = "1.0\u202E" },
            new { deviceName = "TV", platform = "android-tv", appVersion = "1.0\u001B[2J" },
        ];

        var outcomes = new List<(HttpStatusCode, string?)>();
        foreach (var body in bodies)
        {
            using var response = await rig.StartResponseAsync(Tv, body);
            outcomes.Add(await OutcomeAsync(response));
        }

        Assert.Equal(Enumerable.Repeat((HttpStatusCode.BadRequest, (string?)ProblemCodes.BadRequest), bodies.Length), outcomes);
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.Equal(0, await db.DeviceCodes.CountAsync(Ct));
        using var longest = await rig.StartResponseAsync(Tv, new { deviceName = "TV", platform = new string('a', 40) });
        Assert.Equal(HttpStatusCode.OK, longest.StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Polls_before_the_interval_get_slow_down_without_moving_the_last_poll(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();

        var outcomes = new List<(HttpStatusCode, string?)>();
        var firstPoll = rig.Host.Clock.GetUtcNow();
        using (var first = await rig.PollAsync(started.DeviceCode))
            outcomes.Add(await OutcomeAsync(first));
        for (var i = 0; i < 3; i++)
        {
            rig.Host.Clock.Advance(TimeSpan.FromSeconds(1));
            using var early = await rig.PollAsync(started.DeviceCode);
            outcomes.Add(await OutcomeAsync(early));
        }
        Assert.Equal(firstPoll, (await rig.CodeRowAsync(started.DeviceCode)).LastPolledAt);
        rig.Host.Clock.Advance(Interval);
        using (var later = await rig.PollAsync(started.DeviceCode))
            outcomes.Add(await OutcomeAsync(later));

        Assert.Equal(
        [
            (HttpStatusCode.BadRequest, ProblemCodes.DeviceCodePending),
            (HttpStatusCode.BadRequest, ProblemCodes.DeviceCodeSlowDown),
            (HttpStatusCode.BadRequest, ProblemCodes.DeviceCodeSlowDown),
            (HttpStatusCode.BadRequest, ProblemCodes.DeviceCodeSlowDown),
            (HttpStatusCode.BadRequest, ProblemCodes.DeviceCodePending),
        ], outcomes);
        Assert.Equal(rig.Host.Clock.GetUtcNow(), (await rig.CodeRowAsync(started.DeviceCode)).LastPolledAt);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_lookup_shows_what_the_device_said_and_the_address_it_started_from(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var now = rig.Host.Clock.GetUtcNow();
        var started = await rig.StartCodeAsync();
        // Typed by a person: lower case, a space instead of the hyphen, O for 0 and I or L for 1 all count.
        var typed = started.UserCode.ToLowerInvariant().Replace('-', ' ').Replace('0', 'o').Replace('1', 'l');

        using var response = await rig.UserCodeAsync("lookup", rig.AliceTokens.AccessToken, typed);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var lookup = (await response.Content.ReadFromJsonAsync<DeviceCodeLookup>(AuthHost.Json, Ct))!;
        Assert.Equal(new DeviceCodeLookup("Living room TV", "android-tv", "2.1.0", "203.0.113.10", now, now.AddSeconds(600)), lookup);
        Assert.Empty(await rig.AuditsAsync(SecurityAuditKind.LoginFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_approved_code_signs_in_a_new_device_of_the_approver_exactly_once(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();
        using (var pending = await rig.PollAsync(started.DeviceCode))
            Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.DeviceCodePending), await OutcomeAsync(pending));

        await rig.ApproveAsync(rig.AliceTokens.AccessToken, started.UserCode);
        var approvedAt = rig.Host.Clock.GetUtcNow();
        var approval = Assert.Single(await rig.AuditsAsync(SecurityAuditKind.DeviceCodeApproved));
        Assert.Equal((rig.Alice.Id, rig.Alice.Id, "198.51.100.20", "Living room TV", "203.0.113.10"),
            (approval.Row.UserId, approval.Row.ActorId, approval.Row.Ip, approval.Detail["deviceName"]!.GetValue<string>(), approval.Detail["ip"]!.GetValue<string>()));
        var approved = await rig.CodeRowAsync(started.DeviceCode);
        Assert.Equal((rig.Alice.Id, approvedAt, rig.Alice.TokenGeneration), (approved.ApprovedBy, approved.ApprovedAt, approved.ApprovedUserGeneration));

        rig.Host.Clock.Advance(Interval);
        AuthTokens tokens;
        using (var redeemed = await rig.PollAsync(started.DeviceCode))
        {
            Assert.Equal(HttpStatusCode.OK, redeemed.StatusCode);
            Assert.Equal("no-store", redeemed.Headers.CacheControl?.ToString());
            tokens = (await redeemed.Content.ReadFromJsonAsync<AuthTokens>(AuthHost.Json, Ct))!;
        }

        Assert.Equal((rig.Alice.Id, "user"), (tokens.UserId, tokens.Role));
        Assert.NotEqual(rig.AliceTokens.DeviceId, tokens.DeviceId);
        Assert.Equal(tokens.DeviceId.ToString(), AccessTokenClaim(tokens.AccessToken, "did"));
        await using (var db = await rig.Host.DbAsync(Ct))
        {
            var device = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == tokens.DeviceId, Ct);
            Assert.Equal((rig.Alice.Id, "Living room TV", "android-tv", "2.1.0"), (device.UserId, device.Name, device.Platform, device.AppVersion));
        }
        var code = await rig.CodeRowAsync(started.DeviceCode);
        Assert.Equal((rig.Host.Clock.GetUtcNow(), tokens.DeviceId), (code.RedeemedAt, code.DeviceId));
        var login = Assert.Single(await rig.AuditsAsync(SecurityAuditKind.Login), a => a.Detail["deviceCode"] is not null);
        Assert.Equal((rig.Alice.Id, (Guid?)null, "203.0.113.10", tokens.DeviceId.ToString(), true),
            (login.Row.UserId, login.Row.ActorId, login.Row.Ip, login.Detail["deviceId"]!.GetValue<string>(), login.Detail["deviceCode"]!.GetValue<bool>()));

        using (var me = await rig.Host.SendAsync(HttpMethod.Get, "/api/v1/users/me", tokens.AccessToken, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            using var body = JsonDocument.Parse(await me.Content.ReadAsStringAsync(Ct));
            Assert.Equal((rig.Alice.Id.ToString(), "alice"), (body.RootElement.GetProperty("id").GetString(), body.RootElement.GetProperty("name").GetString()));
        }
        var refreshed = await rig.Host.RefreshAsync(tokens.RefreshToken, Ct);
        Assert.Equal(tokens.DeviceId, refreshed.DeviceId);

        rig.Host.Clock.Advance(Interval);
        using var again = await rig.PollAsync(started.DeviceCode);
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.DeviceCodeInvalid), await OutcomeAsync(again));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_denied_code_answers_denied_and_cannot_be_looked_up_again(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var started = await rig.StartCodeAsync();

        using (var deny = await rig.UserCodeAsync("deny", rig.AliceTokens.AccessToken, started.UserCode))
            Assert.Equal(HttpStatusCode.NoContent, deny.StatusCode);
        using var poll = await rig.PollAsync(started.DeviceCode);
        using var lookup = await rig.UserCodeAsync("lookup", rig.AliceTokens.AccessToken, started.UserCode);

        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.DeviceCodeDenied), await OutcomeAsync(poll));
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid), await OutcomeAsync(lookup));
        Assert.Equal(rig.Host.Clock.GetUtcNow(), (await rig.CodeRowAsync(started.DeviceCode)).DeniedAt);
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.Equal(0, await db.Devices.CountAsync(d => d.Platform == "android-tv", Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_code_expires_ten_minutes_after_the_start_also_when_approved(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        var approved = await rig.StartCodeAsync();
        var open = await rig.StartCodeAsync(IPAddress.Parse("203.0.113.11"));

        rig.Host.Clock.Advance(TimeSpan.FromSeconds(599));
        await rig.ApproveAsync(rig.AliceTokens.AccessToken, approved.UserCode);
        rig.Host.Clock.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromMilliseconds(1));

        using var poll = await rig.PollAsync(approved.DeviceCode);
        using var lookup = await rig.UserCodeAsync("lookup", rig.AliceTokens.AccessToken, open.UserCode);
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.DeviceCodeInvalid), await OutcomeAsync(poll));
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid), await OutcomeAsync(lookup));
        await using var db = await rig.Host.DbAsync(Ct);
        Assert.Equal(0, await db.Devices.CountAsync(d => d.Platform == "android-tv", Ct));
    }

    private static string? AccessTokenClaim(string jwt, string claim)
    {
        var payload = jwt.Split('.')[1];
        using var doc = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(payload));
        return doc.RootElement.GetProperty(claim).GetString();
    }
}
