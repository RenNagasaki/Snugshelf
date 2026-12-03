using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Http;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Auth;

/// <summary>
/// Policy <c>interactive</c> (D138 decision 1): an API key principal gets 403 <c>auth.api_key_forbidden</c> on account
/// management and the event stream; the same request with an access token passes the policy. Both providers.
/// </summary>
public sealed class InteractivePolicyTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid SomeId = Guid.Parse("0191a2b3-c4d5-7e6f-8091-a2b3c4d5e6f7");

    /// <summary>Route, body and the status with an access token (no device claim in the test sign-in, unknown ids and codes).</summary>
    private static readonly (HttpMethod Method, string Path, object? Body, HttpStatusCode WithToken)[] Interactive =
    [
        (HttpMethod.Post, "/api/v1/auth/logout", null, HttpStatusCode.Unauthorized),
        (HttpMethod.Put, "/api/v1/users/me/password", new { currentPassword = "old password 1", newPassword = "new password 22" }, HttpStatusCode.Unauthorized),
        (HttpMethod.Get, "/api/v1/users/me/export", null, HttpStatusCode.OK),
        (HttpMethod.Get, "/api/v1/users/me/api-keys", null, HttpStatusCode.OK),
        (HttpMethod.Post, "/api/v1/users/me/api-keys", new { name = "IPTV" }, HttpStatusCode.Created),
        (HttpMethod.Delete, $"/api/v1/users/me/api-keys/{SomeId}", null, HttpStatusCode.NotFound),
        (HttpMethod.Get, "/api/v1/users/me/devices", null, HttpStatusCode.OK),
        (HttpMethod.Delete, $"/api/v1/users/me/devices/{SomeId}", null, HttpStatusCode.NotFound),
        (HttpMethod.Post, "/api/v1/auth/device-code/lookup", new { userCode = "ABCD-EFGH" }, HttpStatusCode.BadRequest),
        (HttpMethod.Post, "/api/v1/auth/device-code/approve", new { userCode = "ABCD-EFGH" }, HttpStatusCode.BadRequest),
        (HttpMethod.Post, "/api/v1/auth/device-code/deny", new { userCode = "ABCD-EFGH" }, HttpStatusCode.BadRequest),
        // Last: it raises the generation of the user.
        (HttpMethod.Post, "/api/v1/auth/logout-all", null, HttpStatusCode.NoContent),
    ];

    private static async Task<HttpResponseMessage> SendAsync(ItemHost host, HttpMethod method, string path, object? body, AuthenticationHeaderValue auth)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = auth;
        return await host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_api_key_principal_gets_403_on_every_interactive_route_and_a_token_passes(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        var results = new List<(string Route, HttpStatusCode Status, string? Code)>();
        var expected = new List<(string Route, HttpStatusCode Status, string? Code)>();

        foreach (var (method, path, body, _) in Interactive)
        {
            using var response = await SendAsync(host, method, path, body, TestAuth.ApiKey(user));
            results.Add(($"{method} {path}", response.StatusCode, await AuthHost.CodeAsync(response, Ct)));
            expected.Add(($"{method} {path}", HttpStatusCode.Forbidden, ProblemCodes.ApiKeyForbidden));
        }
        using (var events = await SendAsync(host, HttpMethod.Get, "/api/v1/events", null, TestAuth.ApiKey(user)))
        {
            results.Add(("GET /api/v1/events", events.StatusCode, await AuthHost.CodeAsync(events, Ct)));
            expected.Add(("GET /api/v1/events", HttpStatusCode.Forbidden, ProblemCodes.ApiKeyForbidden));
        }
        Assert.Equal(expected, results);

        var passed = new List<(string Route, HttpStatusCode Status)>();
        foreach (var (method, path, body, _) in Interactive)
        {
            using var response = await SendAsync(host, method, path, body, TestAuth.User(user));
            passed.Add(($"{method} {path}", response.StatusCode));
        }
        using (var events = await SendAsync(host, HttpMethod.Get, "/api/v1/events", null, TestAuth.User(user)))
            passed.Add(("GET /api/v1/events", events.StatusCode));
        Assert.Equal([.. Interactive.Select(r => ($"{r.Method} {r.Path}", r.WithToken)), ("GET /api/v1/events", HttpStatusCode.OK)], passed);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_api_key_principal_keeps_the_anonymous_device_code_routes_and_gets_403_on_admin_routes(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var admin = host.AdminId;

        using var start = await SendAsync(host, HttpMethod.Post, "/api/v1/auth/device-code", new { deviceName = "TV", platform = "android-tv" }, TestAuth.ApiKey(admin));
        using var token = await SendAsync(host, HttpMethod.Post, "/api/v1/auth/device-code/token", new { deviceCode = "x" }, TestAuth.ApiKey(admin));
        using var devices = await SendAsync(host, HttpMethod.Get, "/api/v1/devices", null, TestAuth.ApiKey(admin));
        using var asAdmin = await SendAsync(host, HttpMethod.Get, "/api/v1/devices", null, TestAuth.Admin(admin));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (start.StatusCode, token.StatusCode));
        Assert.Equal(ProblemCodes.DeviceCodeInvalid, await AuthHost.CodeAsync(token, Ct));
        Assert.Equal(HttpStatusCode.Forbidden, devices.StatusCode);
        Assert.Equal(ProblemCodes.Forbidden, await AuthHost.CodeAsync(devices, Ct));
        Assert.Equal(HttpStatusCode.OK, asAdmin.StatusCode);
    }
}
