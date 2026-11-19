using System.Net;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Tests;

/// <summary>Security-Header, CSP ohne <c>unsafe-inline</c> und CORS nur für <c>Http:CorsOrigins</c> (§11).</summary>
public sealed class SecurityHeaderTests
{
    private const string Info = "/api/v1/system/info";
    private const string AllowedOrigin = "https://app.example.org";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Info)]
    [InlineData("/health/live")]
    [InlineData("/api/v1/does-not-exist")]
    public async Task Every_response_carries_the_security_headers(string path)
    {
        using var factory = new PublicAccessFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Ct);

        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-eval", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        // Plain HTTP: nie HSTS.
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
        Assert.False(response.Headers.Contains("Server"));
    }

    [Fact]
    public async Task Cors_allows_only_configured_origins()
    {
        using var factory = new PublicAccessFactory(new Dictionary<string, string?> { ["Http:CorsOrigins"] = AllowedOrigin + "/" });
        using var client = factory.CreateClient();

        using var allowed = await PreflightAsync(client, AllowedOrigin);
        using var foreign = await PreflightAsync(client, "https://evil.example.org");

        Assert.Equal(AllowedOrigin, allowed.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.False(allowed.Headers.Contains("Access-Control-Allow-Credentials"));
        Assert.False(foreign.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Without_cors_origins_no_cross_origin_access()
    {
        using var factory = new PublicAccessFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Info);
        request.Headers.Add("Origin", AllowedOrigin);

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public void Csp_allows_what_the_webui_needs()
    {
        // hls.js: MediaSource-URLs (blob:) und Worker, Bilder aus dem Build als data:.
        Assert.Contains("media-src 'self' blob:", SnugshelfSecurity.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.Contains("worker-src 'self' blob:", SnugshelfSecurity.ContentSecurityPolicy, StringComparison.Ordinal);
        Assert.Contains("base-uri 'self'", SnugshelfSecurity.ContentSecurityPolicy, StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> PreflightAsync(HttpClient client, string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, Info);
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");
        return await client.SendAsync(request, Ct);
    }
}
