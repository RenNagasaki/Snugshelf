using System.Net;
using System.Text.RegularExpressions;
using Snugshelf.Server.Web;

namespace Snugshelf.Server.Tests;

/// <summary>
/// Auslieferung der WebUI (ARCHITECTURE §8, §11): Laufzeit-Konfiguration als JSON-Datenblock, <c>&lt;base&gt;</c> für
/// <c>Http:BaseUrl</c>, <c>Cache-Control</c> für gehashte Assets, kein Inline-Script (CSP ohne <c>unsafe-inline</c>).
/// </summary>
public sealed partial class SpaHostingTests : IDisposable
{
    /// <summary>So sieht der Vite-Build aus (gekürzt).</summary>
    private const string BuiltIndex = """
        <!doctype html>
        <html lang="de">
          <head>
            <meta charset="UTF-8" />
            <title>Snugshelf</title>
            <script type="application/json" id="snugshelf-config">{"baseUrl":""}</script>
            <script type="module" crossorigin src="./assets/index-B1a2C3d4.js"></script>
            <link rel="stylesheet" crossorigin href="./assets/index-E5f6G7h8.css">
          </head>
          <body><div id="root"></div></body>
        </html>
        """;

    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "snugshelf-tests", "wwwroot-" + Guid.NewGuid().ToString("N"));

    public SpaHostingTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), BuiltIndex);
        File.WriteAllText(Path.Combine(_webRoot, "assets", "index-B1a2C3d4.js"), "console.log('app');");
        File.WriteAllText(Path.Combine(_webRoot, "favicon.svg"), "<svg/>");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PublicAccessFactory Factory(string? baseUrl = null) =>
        new(baseUrl is null ? null : new Dictionary<string, string?> { ["Http:BaseUrl"] = baseUrl }, webRoot: _webRoot);

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/library/0195f3a0-0000-7000-8000-000000000001")]
    public async Task Spa_routes_get_index_with_config_and_no_cache(string path)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
        Assert.Contains("""<script type="application/json" id="snugshelf-config">{"baseUrl":""}</script>""", html, StringComparison.Ordinal);
        Assert.Contains("""<base href="/">""", html, StringComparison.Ordinal);
        Assert.True(response.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task Base_url_goes_into_config_block_and_base_tag()
    {
        using var factory = Factory("/snugshelf/");
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync("/snugshelf/library/1", Ct);

        Assert.Contains("""{"baseUrl":"/snugshelf"}""", html, StringComparison.Ordinal);
        Assert.Contains("""<base href="/snugshelf/">""", html, StringComparison.Ordinal);
        Assert.Single(BaseTags().Matches(html));
        Assert.True(html.IndexOf("<base", StringComparison.Ordinal) < html.IndexOf("./assets/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/snugshelf/api/v1/system/info")]
    [InlineData("/api/v1/system/info")]
    [InlineData("/health/live")]
    [InlineData("/snugshelf/assets/index-B1a2C3d4.js")]
    public async Task With_base_url_prefixed_and_stripped_paths_both_work(string path)
    {
        using var factory = Factory("/snugshelf");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Hashed_assets_are_cached_for_a_year_other_files_revalidate()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var asset = await client.GetAsync("/assets/index-B1a2C3d4.js", Ct);
        using var favicon = await client.GetAsync("/favicon.svg", Ct);

        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        // immutable wirkt laut MDN nur im Secure Context, max-age auch unter http://<LAN-IP> (D36).
        Assert.Equal(SpaHosting.ImmutableCacheControl, asset.Headers.CacheControl?.ToString());
        Assert.Equal("no-cache", favicon.Headers.CacheControl?.ToString());
    }

    [Theory]
    [InlineData("/assets/missing-0000.js")]
    [InlineData("/api/v1/not-there")]
    [InlineData("/health/unknown")]
    public async Task Missing_files_and_api_paths_are_404_not_index(string path)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("snugshelf-config", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public void Config_value_cannot_close_the_script_block()
    {
        const string hostile = "/a</script><script>alert(1)</script>";
        var html = SpaIndex.Render(BuiltIndex, hostile);

        // Der Block endet am ersten </script>: Was davor steht, muss das ganze JSON sein.
        var start = html.IndexOf("id=\"snugshelf-config\">", StringComparison.Ordinal) + "id=\"snugshelf-config\">".Length;
        var json = html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)];
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(hostile, doc.RootElement.GetProperty("baseUrl").GetString());
        Assert.DoesNotContain("<script>alert", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_config_block_is_added_to_head()
    {
        var html = SpaIndex.Render("<html><head><title>x</title></head><body></body></html>", "/x");

        Assert.Contains("""<script type="application/json" id="snugshelf-config">{"baseUrl":"/x"}</script></head>""", html, StringComparison.Ordinal);
        Assert.Contains("""<head><base href="/x/">""", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// No inline script in <c>index.html</c> (M0 T9): the rendered page and, when built, the output in <c>wwwroot</c>.
    /// Only scripts with <c>src</c> and the JSON data block, which the browser never runs, are allowed. The source
    /// <c>web/index.html</c> is checked by <c>web/tests/index-html.test.ts</c>, so no .NET test reads <c>web/</c>.
    /// </summary>
    [Fact]
    public void Index_html_has_no_inline_script()
    {
        var files = new[] { Path.Combine(RepoRoot(), "src", "Snugshelf.Server", "wwwroot", "index.html") }
            .Where(File.Exists)
            .ToList();

        foreach (var file in files.Append("rendered"))
        {
            var html = file == "rendered" ? SpaIndex.Render(BuiltIndex, "/p") : File.ReadAllText(file);
            var scripts = ScriptTags().Matches(html);
            Assert.NotEmpty(scripts);
            foreach (Match script in scripts)
            {
                var attributes = script.Groups["attrs"].Value;
                var isData = attributes.Contains("type=\"application/json\"", StringComparison.Ordinal);
                var hasSource = SrcAttribute().IsMatch(attributes);
                Assert.True(isData || (hasSource && string.IsNullOrWhiteSpace(script.Groups["body"].Value)), $"{file}: inline script {script.Value}");
            }
            Assert.DoesNotMatch(EventHandlerAttribute(), html);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Snugshelf.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Snugshelf.slnx not found above the test output.");
    }

    public void Dispose()
    {
        if (Directory.Exists(_webRoot))
            Directory.Delete(_webRoot, recursive: true);
    }

    [GeneratedRegex("""<script\b(?<attrs>[^>]*)>(?<body>.*?)</script\s*>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptTags();

    [GeneratedRegex("""\bsrc\s*=""", RegexOptions.IgnoreCase)]
    private static partial Regex SrcAttribute();

    [GeneratedRegex("""\son[a-z]+\s*=""", RegexOptions.IgnoreCase)]
    private static partial Regex EventHandlerAttribute();

    [GeneratedRegex("""<base\b""", RegexOptions.IgnoreCase)]
    private static partial Regex BaseTags();
}
