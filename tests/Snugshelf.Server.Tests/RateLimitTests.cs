using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Tests;

/// <summary>Rate-Limit-Policies (§11, M0-Sicherheitstest T9): Partition je User bzw. IP, 429 als problem+json mit <c>Retry-After</c>.</summary>
public sealed class RateLimitTests
{
    private const string Info = "/api/v1/system/info";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PublicAccessFactory WithApiLimit(int permits, IReadOnlyDictionary<string, string?>? settings = null) =>
        new(settings, s => s.Configure<RateLimitOptions>(o => o.Api.PermitLimit = permits));

    private static async Task<HttpStatusCode> GetAsync(HttpClient client, string? forwardedFor = null, System.Net.Http.Headers.AuthenticationHeaderValue? auth = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Info);
        if (forwardedFor is not null)
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        request.Headers.Authorization = auth;
        using var response = await client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task Api_limit_answers_429_problem_with_retry_after()
    {
        using var factory = WithApiLimit(2);
        using var client = factory.CreateClientFrom("198.51.100.1");

        Assert.Equal(HttpStatusCode.OK, await GetAsync(client));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(client));
        using var rejected = await client.GetAsync(Info, Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.TooManyRequests, doc.RootElement.GetProperty("code").GetString());
        Assert.True(int.Parse(rejected.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture) >= 1);
    }

    [Fact]
    public async Task Api_limit_follows_the_setting()
    {
        // D69: ohne services.Configure, nur über die Einstellung (settings.json bzw. SNUGSHELF__-Env).
        using var factory = new PublicAccessFactory(new Dictionary<string, string?> { ["Http:RateLimits:Api:PermitLimit"] = "2" });
        using var client = factory.CreateClientFrom("198.51.100.1");

        Assert.Equal(HttpStatusCode.OK, await GetAsync(client));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(client));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(client));
    }

    [Fact]
    public void Options_take_every_limit_from_the_settings()
    {
        var values = new Dictionary<string, string?> { ["Database:Provider"] = "sqlite" };
        var n = 1;
        foreach (var name in new[] { "Auth", "Api", "Media", "Hooks", "Search" })
            values[$"Http:RateLimits:{name}:PermitLimit"] = (n++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var loaded = Snugshelf.Server.Configuration.SettingsLoader.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        Assert.True(loaded.IsValid, string.Join(Environment.NewLine, loaded.Errors));
        using var services = new ServiceCollection()
            .AddSingleton(loaded)
            .AddSnugshelfRateLimiting()
            .BuildServiceProvider();

        var o = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<RateLimitOptions>>().Value;

        Assert.Equal([1, 2, 3, 4, 5], new[] { o.Auth, o.Api, o.Media, o.Hooks, o.Search }.Select(w => w.PermitLimit));
    }

    [Fact]
    public async Task Api_limit_counts_per_address()
    {
        using var factory = WithApiLimit(1);
        using var first = factory.CreateClientFrom("198.51.100.1");
        using var second = factory.CreateClientFrom("198.51.100.2");

        Assert.Equal(HttpStatusCode.OK, await GetAsync(first));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(first));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(second));
    }

    [Fact]
    public async Task Api_limit_counts_per_user_not_per_address()
    {
        using var factory = WithApiLimit(1);
        using var client = factory.CreateClientFrom("198.51.100.1");
        var alice = TestAuth.User(Guid.NewGuid());
        var bob = TestAuth.User(Guid.NewGuid());

        Assert.Equal(HttpStatusCode.OK, await GetAsync(client, auth: alice));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(client, auth: alice));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(client, auth: bob));
    }

    [Fact]
    public async Task Spoofed_forwarded_for_does_not_escape_the_limit_without_trusted_proxies()
    {
        using var factory = WithApiLimit(2);
        using var client = factory.CreateClientFrom("198.51.100.1");

        Assert.Equal(HttpStatusCode.OK, await GetAsync(client, forwardedFor: "10.0.0.1"));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(client, forwardedFor: "10.0.0.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(client, forwardedFor: "10.0.0.3"));
    }

    [Fact]
    public async Task Clients_behind_a_trusted_proxy_get_their_own_limit()
    {
        using var factory = WithApiLimit(1, new Dictionary<string, string?> { ["Http:TrustedProxies"] = "198.51.100.1" });
        using var proxy = factory.CreateClientFrom("198.51.100.1");

        Assert.Equal(HttpStatusCode.OK, await GetAsync(proxy, forwardedFor: "10.0.0.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync(proxy, forwardedFor: "10.0.0.1"));
        Assert.Equal(HttpStatusCode.OK, await GetAsync(proxy, forwardedFor: "10.0.0.2"));
    }

    [Fact]
    public async Task Health_is_not_rate_limited()
    {
        using var factory = WithApiLimit(1);
        using var client = factory.CreateClientFrom("198.51.100.1");

        for (var i = 0; i < 3; i++)
        {
            using var response = await client.GetAsync("/health/live", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("198.51.100.7", "198.51.100.7")]
    [InlineData("::ffff:198.51.100.7", "198.51.100.7")]
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:bbbb::9", "2001:db8:1:2::/64")]
    public void Partition_key_groups_ipv6_by_64(string address, string expected) =>
        Assert.Equal(expected, NetworkPolicy.PartitionKey(IPAddress.Parse(address)));

    /// <summary>
    /// Jede Policy für sich, auf einer kleinen App mit denselben Diensten: <c>auth</c> und <c>hooks</c> zählen je IP,
    /// auch für angemeldete User, <c>api</c>, <c>media</c> und <c>search</c> je User.
    /// </summary>
    [Theory]
    [InlineData(RateLimitPolicies.Auth, false)]
    [InlineData(RateLimitPolicies.Hooks, false)]
    [InlineData(RateLimitPolicies.Api, true)]
    [InlineData(RateLimitPolicies.Media, true)]
    [InlineData(RateLimitPolicies.Search, true)]
    public async Task Each_policy_limits_and_partitions(string policy, bool perUser)
    {
        await using var app = await StartPolicyAppAsync();
        using var client = app.GetTestClient();

        async Task<HttpStatusCode> Call(string user)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/" + policy);
            request.Headers.Add("X-Test-User", user);
            using var response = await client.SendAsync(request, Ct);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await Call("a"));
        Assert.Equal(HttpStatusCode.OK, await Call("a"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Call("a"));
        // Derselbe Absender (TestServer ohne Adresse), anderer User.
        Assert.Equal(perUser ? HttpStatusCode.OK : HttpStatusCode.TooManyRequests, await Call("b"));
    }

    [Fact]
    public void Every_policy_has_a_limit()
    {
        var options = new RateLimitOptions();
        var windows = new[] { options.Auth, options.Api, options.Media, options.Hooks, options.Search };

        Assert.Equal(RateLimitPolicies.All.Count, windows.Length);
        Assert.All(windows, w => Assert.True(w.PermitLimit > 0));
        Assert.True(options.Auth.PermitLimit < options.Api.PermitLimit, "auth is the strict policy");
    }

    private static async Task<WebApplication> StartPolicyAppAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails();
        builder.Services.AddSnugshelfRateLimiting();
        builder.Services.Configure<RateLimitOptions>(o =>
        {
            foreach (var window in new[] { o.Auth, o.Api, o.Media, o.Hooks, o.Search })
                window.PermitLimit = 2;
        });
        var app = builder.Build();
        // Anmeldung nur zum Schein: sub aus einem Header, wie es UseAuthentication täte.
        app.Use((HttpContext context, RequestDelegate next) =>
        {
            var user = context.Request.Headers["X-Test-User"].ToString();
            // "a" und "b" sind Hex-Ziffern, also zwei feste GUIDs.
            var id = new Guid(user.PadLeft(32, '0'));
            context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim(Auth.SnugshelfClaims.Subject, id.ToString())], "test"));
            return next(context);
        });
        app.UseRateLimiter();
        foreach (var policy in RateLimitPolicies.All)
            app.MapGet("/" + policy, () => "ok").RequireRateLimiting(policy);
        await app.StartAsync(Ct);
        return app;
    }
}
