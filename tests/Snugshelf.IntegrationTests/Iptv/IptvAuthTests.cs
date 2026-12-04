using System.Net;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Devices;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.Iptv;

/// <summary>
/// Key transport and check of the <c>/iptv</c> routes (work package m6-iptv, decision 5, Scope 2): only API keys, the
/// header key checked once by the auth handler, else <c>api_key</c>; a JWT never counts there, and <c>api_key</c> on any
/// other route leaves the request anonymous. Both providers.
/// </summary>
public sealed class IptvAuthTests(PostgresFixture postgres)
{
    private static readonly IPAddress Client = IPAddress.Parse("192.0.2.10");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The key the M3U header line carries in its guide URL.</summary>
    private static string GuideKeyOf(string playlist)
    {
        var line = playlist.Split('\n')[0];
        var start = line.IndexOf("api_key=", StringComparison.Ordinal) + "api_key=".Length;
        return Uri.UnescapeDataString(line[start..line.IndexOf('"', start)]);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task No_key_and_a_jwt_alone_are_unauthorized_and_a_jwt_with_a_query_key_is_served_as_the_key(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        var key = await iptv.KeyAsync(iptv.Anna);

        var none = await iptv.ReadAsync(IptvHost.PlaylistPath, null);
        var jwt = await iptv.ReadAsync(IptvHost.GuidePath, null, iptv.Anna.AccessToken);
        var emptyKey = await iptv.ReadAsync(IptvHost.PlaylistPath, "");
        var jwtAndKey = await iptv.ReadAsync(IptvHost.PlaylistPath, key.Key, iptv.Admin.AccessToken);

        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.Unauthorized), (none.Status, none.Code));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.Unauthorized), (jwt.Status, jwt.Code));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.Unauthorized), (emptyKey.Status, emptyKey.Code));
        Assert.Equal(HttpStatusCode.OK, jwtAndKey.Status);
        Assert.Equal(key.Key, GuideKeyOf(jwtAndKey.Body));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Malformed_and_unknown_query_keys_are_unauthorized_and_throttled_after_four_failures(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);

        var answers = new List<(HttpStatusCode, string?)>();
        foreach (var bad in new[] { "0123456789", ApiKeyText.Generate(), "snk1_short", ApiKeyText.Generate() })
        {
            var answer = await iptv.ReadAsync(IptvHost.PlaylistPath, bad, from: Client);
            answers.Add((answer.Status, answer.Code));
        }
        using var throttled = await iptv.GetAsync(IptvHost.GuidePath, ApiKeyText.Generate(), from: Client);

        Assert.Equal(Enumerable.Repeat((HttpStatusCode.Unauthorized, (string?)ProblemCodes.Unauthorized), 4), answers);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal(ProblemCodes.TooManyAttempts, await AuthHost.CodeAsync(throttled, Ct));
        Assert.True(throttled.Headers.RetryAfter?.Delta is { } wait && wait > TimeSpan.Zero, throttled.Headers.RetryAfter?.ToString());
        var audit = Assert.Single(await ApiKeyApi.AuditsAsync(iptv.Host, SecurityAuditKind.LoginFailed));
        Assert.Equal(4, ApiKeyApi.Detail(audit)["count"]!.GetValue<int>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unknown_header_key_counts_once_per_request_and_its_throttle_answers_like_the_handler(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);

        var answers = new List<(HttpStatusCode, string?)>();
        for (var i = 0; i < 4; i++)
        {
            var answer = await iptv.ReadAsync(IptvHost.PlaylistPath, null, ApiKeyText.Generate(), Client);
            answers.Add((answer.Status, answer.Code));
        }
        using var throttledHeader = await iptv.GetAsync(IptvHost.PlaylistPath, null, ApiKeyText.Generate(), Client);
        using var throttledQuery = await iptv.GetAsync(IptvHost.PlaylistPath, ApiKeyText.Generate(), from: Client);

        Assert.Equal(Enumerable.Repeat((HttpStatusCode.Unauthorized, (string?)ProblemCodes.Unauthorized), 4), answers);
        foreach (var throttled in new[] { throttledHeader, throttledQuery })
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
            Assert.Equal(ProblemCodes.TooManyAttempts, await AuthHost.CodeAsync(throttled, Ct));
            Assert.True(throttled.Headers.RetryAfter?.Delta is { } wait && wait > TimeSpan.Zero, throttled.Headers.RetryAfter?.ToString());
        }
        var audit = Assert.Single(await ApiKeyApi.AuditsAsync(iptv.Host, SecurityAuditKind.LoginFailed));
        Assert.Equal(4, ApiKeyApi.Detail(audit)["count"]!.GetValue<int>());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_deleted_key_is_api_key_invalid_in_the_query_and_in_the_header(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        var key = await iptv.KeyAsync(iptv.Anna);
        Assert.Equal(HttpStatusCode.OK, (await iptv.ReadAsync(IptvHost.PlaylistPath, key.Key)).Status);

        using (var deleted = await iptv.Host.SendAsync(HttpMethod.Delete, $"{ApiKeyApi.KeysPath}/{key.Id}", iptv.Anna.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var query = await iptv.ReadAsync(IptvHost.PlaylistPath, key.Key);
        var header = await iptv.ReadAsync(IptvHost.GuidePath, null, key.Key);

        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.ApiKeyInvalid), (query.Status, query.Code));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.ApiKeyInvalid), (header.Status, header.Code));
        Assert.Empty(await ApiKeyApi.AuditsAsync(iptv.Host, SecurityAuditKind.LoginFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_header_key_is_accepted_and_wins_over_a_query_key(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        var headerKey = await iptv.KeyAsync(iptv.Anna, "Header");
        var queryKey = await iptv.KeyAsync(iptv.Admin, "Query");

        var headerOnly = await iptv.ReadAsync(IptvHost.PlaylistPath, null, headerKey.Key);
        var both = await iptv.ReadAsync(IptvHost.PlaylistPath, queryKey.Key, headerKey.Key);
        var headerWithBadQuery = await iptv.ReadAsync(IptvHost.PlaylistPath, "0123456789", headerKey.Key, Client);

        Assert.Equal(HttpStatusCode.OK, headerOnly.Status);
        Assert.Equal(headerKey.Key, GuideKeyOf(headerOnly.Body));
        Assert.Equal(HttpStatusCode.OK, both.Status);
        Assert.Equal(headerKey.Key, GuideKeyOf(both.Body));
        Assert.Equal(HttpStatusCode.OK, headerWithBadQuery.Status);
        Assert.Empty(await ApiKeyApi.AuditsAsync(iptv.Host, SecurityAuditKind.LoginFailed));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Api_key_on_another_route_leaves_the_request_anonymous(DatabaseKind kind)
    {
        await using var iptv = await IptvHost.StartAsync(kind, postgres);
        var key = await iptv.KeyAsync(iptv.Anna);

        var channels = await iptv.ReadAsync("/api/v1/channels", key.Key);
        var me = await iptv.ReadAsync("/api/v1/users/me", key.Key);

        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.Unauthorized), (channels.Status, channels.Code));
        Assert.Equal((HttpStatusCode.Unauthorized, ProblemCodes.Unauthorized), (me.Status, me.Code));
    }
}
