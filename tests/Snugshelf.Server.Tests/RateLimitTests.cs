using System.Net;
using System.Runtime.CompilerServices;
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
        var windows = new[] { options.Auth, options.Api, options.Media, options.Hooks, options.Search, options.Report };

        Assert.Equal(RateLimitPolicies.All.Count, windows.Length);
        Assert.All(windows, w => Assert.True(w.PermitLimit > 0));
        Assert.True(options.Auth.PermitLimit < options.Api.PermitLimit, "auth is the strict policy");
        Assert.Equal((10, TimeSpan.FromHours(1)), (options.Report.PermitLimit, options.Report.Window));
        Assert.All(new[] { options.Auth, options.Api, options.Media, options.Hooks, options.Search }, w => Assert.Equal(TimeSpan.FromMinutes(1), w.Window));
    }

    [Fact]
    public async Task A_stopped_app_releases_its_services()
    {
        var services = await ServeOnceAndDisposeAsync();
        Assert.True(await Collectability.IsCollectedAsync(services, Ct), "a timer of the rate limiter still references the disposed app");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> ServeOnceAndDisposeAsync()
    {
        var app = await StartPolicyAppAsync();
        using (var client = app.GetTestClient())
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/" + RateLimitPolicies.Api))
        {
            request.Headers.Add("X-Test-User", "a");
            using var response = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        var services = new WeakReference(app.Services);
        await app.StopAsync(Ct);
        await app.DisposeAsync();
        return services;
    }

    [Fact]
    public async Task An_endpoint_policy_wins_over_its_group_policy()
    {
        await using var app = await StartPolicyAppAsync(
            o =>
            {
                o.Api.PermitLimit = 3;
                o.Auth.PermitLimit = 2;
            },
            a =>
            {
                var group = a.MapGroup("/g").RequireRateLimiting(RateLimitPolicies.Api);
                group.MapGet("/login", () => "ok").RequireRateLimiting(RateLimitPolicies.Auth);
                group.MapGet("/info", () => "ok");
            });
        using var client = app.GetTestClient();

        async Task<HttpStatusCode> Call(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Test-User", "a");
            using var response = await client.SendAsync(request, Ct);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await Call("/g/login"));
        Assert.Equal(HttpStatusCode.OK, await Call("/g/login"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Call("/g/login"));
        // Had the three login calls also counted against api (limit 3), this would be 429.
        Assert.Equal(HttpStatusCode.OK, await Call("/g/info"));
    }

    [Fact]
    public async Task A_policy_object_without_a_name_fails_closed()
    {
        await using var app = await StartPolicyAppAsync(
            map: a => a.MapGet("/object", () => "ok").RequireRateLimiting(new UnlimitedPolicy()));
        using var client = app.GetTestClient();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync(new Uri("/object", UriKind.Relative), Ct));

        Assert.Contains("must be named", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_request_after_the_limiter_is_disposed_gets_503()
    {
        await using var app = await StartPolicyAppAsync();
        using var client = app.GetTestClient();
        await app.Services.GetRequiredService<SnugshelfRateLimiter>().DisposeAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/" + RateLimitPolicies.Api);
        request.Headers.Add("X-Test-User", "a");
        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.Unavailable, doc.RootElement.GetProperty("code").GetString());
    }

    private sealed class UnlimitedPolicy : Microsoft.AspNetCore.RateLimiting.IRateLimiterPolicy<string>
    {
        public Func<Microsoft.AspNetCore.RateLimiting.OnRejectedContext, CancellationToken, ValueTask>? OnRejected => null;

        public System.Threading.RateLimiting.RateLimitPartition<string> GetPartition(HttpContext httpContext) =>
            System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("all");
    }

    private static async Task<WebApplication> StartPolicyAppAsync(Action<RateLimitOptions>? limits = null, Action<WebApplication>? map = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails();
        builder.Services.AddSnugshelfRateLimiting();
        builder.Services.Configure<RateLimitOptions>(o =>
        {
            foreach (var window in new[] { o.Auth, o.Api, o.Media, o.Hooks, o.Search })
                window.PermitLimit = 2;
            limits?.Invoke(o);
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
        app.UseSnugshelfRateLimiting();
        foreach (var policy in RateLimitPolicies.All)
            app.MapGet("/" + policy, () => "ok").RequireRateLimiting(policy);
        map?.Invoke(app);
        await app.StartAsync(Ct);
        return app;
    }
}
