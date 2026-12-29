using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Http;
using Snugshelf.Server.Settings;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Security-Header, CSP ohne <c>unsafe-inline</c> und <c>unsafe-eval</c> (WebAssembly only, D134), <c>frame-src</c> only for the
/// YouTube player while trailers are embedded (<see cref="ServerSettingsSnapshot"/>) und CORS nur für <c>Http:CorsOrigins</c> (§11).
/// </summary>
public sealed class SecurityHeaderTests
{
    private const string Info = "/api/v1/system/info";
    private const string AllowedOrigin = "https://app.example.org";
    private const string YouTube = "https://www.youtube-nocookie.com";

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
        using var webRoot = new WebRoot();
        using var factory = new PublicAccessFactory(webRoot: webRoot.Path);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertCsp(response);
    }

    [Theory]
    [InlineData("/")]
    [InlineData(Info)]
    public async Task Trailer_embedding_off_removes_the_youtube_frame_source(string path)
    {
        using var webRoot = new WebRoot();
        using var factory = new PublicAccessFactory(webRoot: webRoot.Path);
        factory.Services.GetRequiredService<ServerSettingsSnapshot>().Set(false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AssertCsp(response, trailers: false);
        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicy, response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
    }

    [Theory]
    [InlineData("/")]
    [InlineData(Info)]
    public async Task Trailer_embedding_back_on_restores_the_youtube_frame_source(string path)
    {
        using var webRoot = new WebRoot();
        using var factory = new PublicAccessFactory(webRoot: webRoot.Path);
        var snapshot = factory.Services.GetRequiredService<ServerSettingsSnapshot>();
        snapshot.Set(false);
        snapshot.Set(true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicyWithTrailers, response.Headers.GetValues("Content-Security-Policy").Single());
    }

    /// <summary>The settings read fails (database not migrated yet): the response still has every header and the default CSP.</summary>
    [Theory]
    [InlineData("/health/live")]
    [InlineData(Info)]
    public async Task A_failing_settings_read_keeps_the_headers_and_the_status(string path)
    {
        using var factory = new PublicAccessFactory(services: s => s.AddSingleton(new ServerSettingsSnapshot(new FailingServices())));
        using var client = factory.CreateClient();

        using var first = await client.GetAsync(path, Ct);
        using var second = await client.GetAsync(path, Ct);

        foreach (var response in new[] { first, second })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            AssertCsp(response);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        }
    }

    [Fact]
    public async Task Without_a_database_trailers_count_as_embedded()
    {
        await using var empty = new ServiceCollection().BuildServiceProvider();
        var snapshot = new ServerSettingsSnapshot(empty);

        Assert.True(await snapshot.TrailerEmbedEnabledAsync(Ct));
        snapshot.Set(false);
        Assert.False(await snapshot.TrailerEmbedEnabledAsync(Ct));
    }

    /// <summary>
    /// YouTube library (D155 (i)): the player frame and video and channel images (<c>i.ytimg.com</c>, <c>yt3.ggpht.com</c>, <c>yt3.googleusercontent.com</c>) only while one exists, with or
    /// without trailers; never an external script source.
    /// </summary>
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, true, true)]
    public void The_youtube_sources_apply_only_with_a_library(bool trailers, bool youTubeLibrary, bool frame, bool thumbnails)
    {
        var directives = Directives(Policy(trailers, youTubeLibrary));

        Assert.Equal(frame ? [YouTube] : null, directives.GetValueOrDefault("frame-src"));
        Assert.Equal(thumbnails ? ["'self'", "data:", "blob:", "https://i.ytimg.com", "https://yt3.ggpht.com", "https://yt3.googleusercontent.com"] : ["'self'", "data:", "blob:"], directives["img-src"]);
        Assert.Equal(["'self'", "'wasm-unsafe-eval'"], directives["script-src"]);
        Assert.Equal(["'self'"], directives["connect-src"]);
        Assert.Equal(["'none'"], directives["frame-ancestors"]);
    }

    /// <summary>The whole policy per combination, written out: the server sends exactly these bytes.</summary>
    [Theory]
    [InlineData(false, false,
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; connect-src 'self'; font-src 'self'; worker-src 'self' blob:; manifest-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'")]
    [InlineData(true, false,
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; connect-src 'self'; font-src 'self'; worker-src 'self' blob:; manifest-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'; frame-src https://www.youtube-nocookie.com")]
    [InlineData(false, true, YouTubePolicy)]
    [InlineData(true, true, YouTubePolicy)]
    public void The_policy_is_pinned_for_every_combination_of_trailers_and_youtube_library(bool trailers, bool youTubeLibrary, string expected) =>
        Assert.Equal(expected, Policy(trailers, youTubeLibrary));

    /// <summary>What <c>snugshelf.youtube</c> declares for its library type, in its order.</summary>
    private static readonly AddonCspSource[] YouTubeSources =
    [
        new(AddonCspDirective.ImgSrc, "i.ytimg.com"), new(AddonCspDirective.ImgSrc, "yt3.ggpht.com"), new(AddonCspDirective.ImgSrc, "yt3.googleusercontent.com"),
        new(AddonCspDirective.FrameSrc, "www.youtube-nocookie.com"),
    ];

    private static string Policy(bool trailers, bool youTubeLibrary) =>
        SnugshelfSecurity.WithSources(SnugshelfSecurity.ContentSecurityPolicyFor(trailers), youTubeLibrary ? YouTubeSources : []);

    private const string YouTubePolicy =
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data: blob: https://i.ytimg.com https://yt3.ggpht.com https://yt3.googleusercontent.com; media-src 'self' blob:; connect-src 'self'; font-src 'self'; worker-src 'self' blob:; manifest-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'; frame-src https://www.youtube-nocookie.com";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Without_a_source_the_policy_stays_the_same(bool trailers)
    {
        var policy = SnugshelfSecurity.ContentSecurityPolicyFor(trailers);

        Assert.Equal(policy, SnugshelfSecurity.WithSources(policy, []));
    }

    [Fact]
    public void Sources_follow_the_hosts_of_their_directive_in_order_and_each_host_once()
    {
        AddonCspSource[] sources =
        [
            new(AddonCspDirective.ImgSrc, "b.example.org"), new(AddonCspDirective.FrameSrc, "www.youtube-nocookie.com"),
            new(AddonCspDirective.ImgSrc, "i.ytimg.com"), new(AddonCspDirective.ImgSrc, "*.a.example.org:8443"),
            new(AddonCspDirective.ImgSrc, "b.example.org"), new(AddonCspDirective.ConnectSrc, "b.example.org"), new(AddonCspDirective.MediaSrc, "b.example.org"),
        ];

        Assert.Equal(
            YouTubePolicy
                .Replace("https://yt3.googleusercontent.com;", "https://yt3.googleusercontent.com https://b.example.org https://*.a.example.org:8443;", StringComparison.Ordinal)
                .Replace("connect-src 'self';", "connect-src 'self' https://b.example.org;", StringComparison.Ordinal)
                .Replace("media-src 'self' blob:;", "media-src 'self' blob: https://b.example.org;", StringComparison.Ordinal),
            SnugshelfSecurity.WithSources(YouTubePolicy, sources));
    }

    [Fact]
    public void Frame_sources_open_one_frame_directive_when_the_policy_has_none() =>
        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicy + "; frame-src https://a.example.org https://b.example.org",
            SnugshelfSecurity.WithSources(SnugshelfSecurity.ContentSecurityPolicy,
                [new(AddonCspDirective.FrameSrc, "a.example.org"), new(AddonCspDirective.FrameSrc, "b.example.org")]));

    private static Dictionary<string, string[]> Directives(string csp) =>
        csp.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(d => d[0], d => d[1..], StringComparer.Ordinal);

    /// <summary>
    /// <c>script-src</c> is exactly <c>'self' 'wasm-unsafe-eval'</c> (WebAssembly only), no directive has the token
    /// <c>'unsafe-eval'</c> and nothing allows <c>unsafe-inline</c>.
    /// </summary>
    private static void AssertCsp(HttpResponseMessage response, bool trailers = true)
    {
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        var directives = csp.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(d => d[0], d => d[1..], StringComparer.Ordinal);
        Assert.Equal(["'self'", "'wasm-unsafe-eval'"], directives["script-src"]);
        Assert.All(directives.Values, tokens => Assert.DoesNotContain("'unsafe-eval'", tokens));
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
        Assert.Equal(["'none'"], directives["frame-ancestors"]);
        if (trailers)
            Assert.Equal([YouTube], directives["frame-src"]);
        else
            Assert.False(directives.ContainsKey("frame-src"));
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
    public async Task Cors_lets_a_view_client_send_its_catalogue_and_read_etag_and_vary()
    {
        using var factory = new PublicAccessFactory(new Dictionary<string, string?> { ["Http:CorsOrigins"] = AllowedOrigin });
        using var client = factory.CreateClient();

        using var preflight = await PreflightAsync(client, AllowedOrigin, "authorization, snugshelf-catalogue, if-none-match");
        using var request = new HttpRequestMessage(HttpMethod.Get, Info);
        request.Headers.Add("Origin", AllowedOrigin);
        using var response = await client.SendAsync(request, Ct);

        var allowed = preflight.Headers.GetValues("Access-Control-Allow-Headers").SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries));
        Assert.Contains("Snugshelf-Catalogue", allowed, StringComparer.OrdinalIgnoreCase);
        var exposed = response.Headers.GetValues("Access-Control-Expose-Headers").SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries)).ToList();
        Assert.Contains("ETag", exposed, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Vary", exposed, StringComparer.OrdinalIgnoreCase);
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
        Assert.Equal(SnugshelfSecurity.ContentSecurityPolicy + "; frame-src " + YouTube, SnugshelfSecurity.ContentSecurityPolicyWithTrailers);
    }

    private static async Task<HttpResponseMessage> PreflightAsync(HttpClient client, string origin, string headers = "authorization")
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, Info);
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", headers);
        return await client.SendAsync(request, Ct);
    }

    private sealed class FailingServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => throw new InvalidOperationException("database not migrated");
    }

    private sealed class WebRoot : IDisposable
    {
        public WebRoot()
        {
            Directory.CreateDirectory(System.IO.Path.Combine(Path, "assets"));
            File.WriteAllText(System.IO.Path.Combine(Path, "index.html"),
                """<!doctype html><html><head><script type="module" src="./assets/index-B1a2C3d4.js"></script></head><body></body></html>""");
            File.WriteAllText(System.IO.Path.Combine(Path, "assets", "index-B1a2C3d4.js"), "console.log('app');");
        }

        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "snugshelf-tests", "wwwroot-" + Guid.NewGuid().ToString("N"));

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
