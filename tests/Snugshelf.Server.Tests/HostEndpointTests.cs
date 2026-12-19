using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Snugshelf.Server.Api;

namespace Snugshelf.Server.Tests;

public sealed class HostEndpointTests : IClassFixture<SnugshelfFactory>
{
    private readonly SnugshelfFactory _factory;

    public HostEndpointTests(SnugshelfFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task System_info_reports_version_license_and_source()
    {
        using var client = _factory.CreateClient();

        var info = await client.GetFromJsonAsync<SystemInfoResponse>("/api/v1/system/info", Ct);

        Assert.NotNull(info);
        Assert.Equal("AGPL-3.0-only", info.License);
        Assert.Equal(SystemInfo.MinClientVersion, info.MinClientVersion);
        // Standard aus Snugshelf.Server.csproj (öffentlicher Mirror, AGPL §13), Tests bauen ohne SOURCE_URL.
        Assert.Equal("https://github.com/RenNagasaki/Snugshelf", info.SourceUrl);
        Assert.DoesNotContain('+', info.Version);
        Assert.False(string.IsNullOrWhiteSpace(info.Version));
    }

    [Fact]
    public async Task System_info_is_camel_case_json()
    {
        using var client = _factory.CreateClient();

        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/v1/system/info", Ct));

        Assert.True(doc.RootElement.TryGetProperty("minClientVersion", out _));
    }

    [Fact]
    public async Task Unknown_api_path_is_problem_json_with_code()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/does-not-exist", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("request.not_found", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal(404, doc.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Wrong_method_is_problem_json_with_code()
    {
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync("/api/v1/system/info", null, Ct);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("request.method_not_allowed", doc.RootElement.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_are_green_after_start(string path)
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OpenApi_document_lists_system_info()
    {
        using var client = _factory.CreateClient();

        using var doc = JsonDocument.Parse(await client.GetStringAsync("/api/v1/openapi.json", Ct));

        Assert.StartsWith("3.1", doc.RootElement.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        Assert.True(doc.RootElement.GetProperty("paths").TryGetProperty("/api/v1/system/info", out _));
    }

    /// <summary>M0-Sicherheitstest T5 (ARCHITECTURE §10): Das Request-Log enthält kein <c>st</c>.</summary>
    [Fact]
    public async Task Request_log_contains_no_tokens()
    {
        using var client = _factory.CreateClient();

        using var a = await client.GetAsync("/api/v1/files/abc?st=SECRET-ST-1&x=1", Ct);
        using var b = await client.GetAsync("/api/v1/images/abc?w=300&token=SECRET-TOKEN-2", Ct);
        using var c = await client.GetAsync("/api/v1/stream/0190a1b2-0000-7000-8000-000000000001/SECRET-SEGMENT-3/master.m3u8", Ct);
        using var d = await client.GetAsync("/api/v1/files/abc?ST=SECRET-ST-4", Ct);

        var lines = _factory.Logs.RenderedWithProperties().ToList();
        Assert.Contains(lines, l => l.Contains("/api/v1/files/abc", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("/stream/0190a1b2-0000-7000-8000-000000000001/***/master.m3u8", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("SECRET", StringComparison.Ordinal));
    }
}
