using System.Net;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Tests;

/// <summary>Security-Header, CSP ohne <c>unsafe-inline</c> und <c>unsafe-eval</c> (WebAssembly only, D134) und CORS nur für <c>Http:CorsOrigins</c> (§11).</summary>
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

        AssertCsp(response);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        // Plain HTTP: nie HSTS.
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
        Assert.False(response.Headers.Contains("Server"));
    }

    /// <summary>The WebUI page and a hashed bundle (JASSUB compiles WebAssembly from it, D134) carry the same CSP.</summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/assets/index-B1a2C3d4.js")]
    public async Task Webui_page_and_hashed_assets_carry_the_csp(string path)
    {
        var webRoot = Path.Combine(Path.GetTempPath(), "snugshelf-tests", "wwwroot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(webRoot, "assets"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"),
                """<!doctype html><html><head><script type="module" src="./assets/index-B1a2C3d4.js"></script></head><body></body></html>""", Ct);
            await File.WriteAllTextAsync(Path.Combine(webRoot, "assets", "index-B1a2C3d4.js"), "console.log('app');", Ct);
            using var factory = new PublicAccessFactory(webRoot: webRoot);
            using var client = factory.CreateClient();

            using var response = await client.GetAsync(path, Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            AssertCsp(response);
        }
        finally
        {
            Directory.Delete(webRoot, recursive: true);
        }
    }

    /// <summary>
    /// <c>script-src</c> is exactly <c>'self' 'wasm-unsafe-eval'</c> (WebAssembly only), no directive has the token
    /// <c>'unsafe-eval'</c> and nothing allows <c>unsafe-inline</c>.
    /// </summary>
    private static void AssertCsp(HttpResponseMessage response)
    {
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        var directives = csp.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(d => d[0], d => d[1..], StringComparer.Ordinal);
        Assert.Equal(["'self'", "'wasm-unsafe-eval'"], directives["script-src"]);
        Assert.All(directives.Values, tokens => Assert.DoesNotContain("'unsafe-eval'", tokens));
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
        Assert.Equal(["'none'"], directives["frame-ancestors"]);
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
