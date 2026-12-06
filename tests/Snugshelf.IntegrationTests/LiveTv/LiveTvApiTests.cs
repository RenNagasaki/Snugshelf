using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Http;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// Wave 0 skeleton of the Live TV API (LIVE_TV "API" and "Stream URL forms"): every route exists under tag
/// <c>livetv</c>; a route whose plan has not implemented it yet answers 501 <c>request.not_implemented</c>, signed-in
/// routes give 401 without sign-in, the logo GET and the stream routes are anonymous. A plan sets <c>Implemented</c> on
/// its own rows and tests their behavior in its own classes. The live routes (<c>m6-livehls</c>) check the viewer token
/// (stream routes) or the sign-in (viewer routes) first. Both providers.
/// </summary>
public sealed class LiveTvApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private enum Body
    {
        None,
        Json,
        JsonArray,
        Image,
    }

    private sealed record Route(string Method, string Template, string Path, bool Anonymous, Body Body = Body.None, bool Implemented = false);

    private static readonly Guid Id = Guid.CreateVersion7();

    private static readonly Route[] Routes =
    [
        new("GET", "/api/v1/channels/", "/channels", false, Implemented: true),
        new("POST", "/api/v1/channels/", "/channels", false, Body.Json, Implemented: true),
        new("GET", "/api/v1/channels/{id:guid}", $"/channels/{Id}", false, Implemented: true),
        new("PATCH", "/api/v1/channels/{id:guid}", $"/channels/{Id}", false, Body.Json, Implemented: true),
        new("DELETE", "/api/v1/channels/{id:guid}", $"/channels/{Id}", false, Implemented: true),
        new("GET", "/api/v1/channels/{id:guid}/schedule", $"/channels/{Id}/schedule", false, Implemented: true),
        new("PUT", "/api/v1/channels/{id:guid}/schedule", $"/channels/{Id}/schedule", false, Body.Json, Implemented: true),
        new("POST", "/api/v1/channels/{id:guid}/reset", $"/channels/{Id}/reset", false, Implemented: true),
        new("PUT", "/api/v1/channels/{id:guid}/logo", $"/channels/{Id}/logo", false, Body.Image, Implemented: true),
        new("DELETE", "/api/v1/channels/{id:guid}/logo", $"/channels/{Id}/logo", false, Implemented: true),
        new("GET", "/api/v1/channels/{id:guid}/logo", $"/channels/{Id}/logo?v=abc&st=x", true, Implemented: true),
        new("GET", "/api/v1/channels/{id:guid}/now", $"/channels/{Id}/now", false, Implemented: true),
        new("GET", "/api/v1/channels/{id:guid}/audio-pins", $"/channels/{Id}/audio-pins", false, Implemented: true),
        new("GET", "/api/v1/channels/{id:guid}/audio-pins/{itemId:guid}", $"/channels/{Id}/audio-pins/{Id}", false, Implemented: true),
        new("PUT", "/api/v1/channels/{id:guid}/audio-pins/{itemId:guid}", $"/channels/{Id}/audio-pins/{Id}", false, Body.Json, Implemented: true),
        new("DELETE", "/api/v1/channels/{id:guid}/audio-pins/{itemId:guid}", $"/channels/{Id}/audio-pins/{Id}", false, Implemented: true),
        new("POST", "/api/v1/channels/{id:guid}/play", $"/channels/{Id}/play", false, Body.Json, Implemented: true),
        new("GET", "/api/v1/guide", "/guide?from=2026-12-01T00:00:00Z&to=2026-12-01T06:00:00Z", false, Implemented: true),
        new("GET", "/api/v1/filler-presets/", "/filler-presets", false, Implemented: true),
        new("POST", "/api/v1/filler-presets/", "/filler-presets", false, Body.Json, Implemented: true),
        new("GET", "/api/v1/filler-presets/{id:guid}", $"/filler-presets/{Id}", false, Implemented: true),
        new("PUT", "/api/v1/filler-presets/{id:guid}", $"/filler-presets/{Id}", false, Body.Json, Implemented: true),
        new("DELETE", "/api/v1/filler-presets/{id:guid}", $"/filler-presets/{Id}", false, Implemented: true),
        new("GET", "/api/v1/clips", $"/clips?libraryId={Id}&tag=ident&q=x&cursor=c&limit=10", false, Implemented: true),
        new("GET", "/api/v1/clips/tags", $"/clips/tags?libraryId={Id}", false, Implemented: true),
        new("PUT", "/api/v1/clips/{itemId:guid}/tags", $"/clips/{Id}/tags", false, Body.JsonArray, Implemented: true),
        new("GET", "/api/v1/livetv/options", "/livetv/options", false, Implemented: true),
        new("GET", "/api/v1/livetv/users", "/livetv/users", false, Implemented: true),
        new("GET", "/api/v1/live/{channelId:guid}/{lt}/{profile}/live.m3u8", $"/live/{Id}/l1.x/720p/live.m3u8", true, Implemented: true),
        new("GET", "/api/v1/live/{channelId:guid}/{lt}/{profile}/{initHash}/init.mp4", $"/live/{Id}/l1.x/720p/abc/init.mp4", true, Implemented: true),
        new("GET", "/api/v1/live/{channelId:guid}/{lt}/{profile}/seg/{mediaSequence:long}.m4s", $"/live/{Id}/l1.x/720p/seg/42.m4s", true, Implemented: true),
        new("GET", "/api/v1/live/{channelId:guid}/{lt}/shift/{rev}/live.m3u8", $"/live/{Id}/l1.x/shift/r1/live.m3u8", true, Implemented: true),
        new("GET", "/api/v1/live/{channelId:guid}/{lt}/shift/{rev}/{initHash}/init.mp4", $"/live/{Id}/l1.x/shift/r1/abc/init.mp4", true, Implemented: true),
        new("GET", "/api/v1/live/{channelId:guid}/{lt}/shift/{rev}/seg/{n:long}.m4s", $"/live/{Id}/l1.x/shift/r1/seg/7.m4s", true, Implemented: true),
        new("POST", "/api/v1/live/{channelId:guid}/viewers/{viewerId:guid}/progress", $"/live/{Id}/viewers/{Id}/progress", false, Body.Json, Implemented: true),
        new("POST", "/api/v1/live/{channelId:guid}/viewers/{viewerId:guid}/timeshift", $"/live/{Id}/viewers/{Id}/timeshift", false, Body.Json, Implemented: true),
        new("DELETE", "/api/v1/live/{channelId:guid}/viewers/{viewerId:guid}/timeshift", $"/live/{Id}/viewers/{Id}/timeshift", false, Implemented: true),
        new("DELETE", "/api/v1/live/{channelId:guid}/viewers/{viewerId:guid}", $"/live/{Id}/viewers/{Id}", false, Implemented: true),
    ];

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Every_live_tv_route_answers_not_implemented_with_its_authorization(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var failures = new List<string>();
        foreach (var route in Routes.Where(r => !r.Implemented))
        {
            var signedIn = await SendAsync(host, route, signedIn: true);
            var signedInCode = await CodeAsync(signedIn);
            if (signedIn.StatusCode != HttpStatusCode.NotImplemented || signedInCode != ProblemCodes.NotImplemented)
                failures.Add($"{route.Method} {route.Path} signed in: {(int)signedIn.StatusCode} {signedInCode}");

            var anonymous = await SendAsync(host, route, signedIn: false);
            var anonymousCode = await CodeAsync(anonymous);
            if (route.Anonymous && anonymous.StatusCode != HttpStatusCode.NotImplemented)
                failures.Add($"{route.Method} {route.Path} anonymous: {(int)anonymous.StatusCode} {anonymousCode}, expected 501");
            if (!route.Anonymous && anonymous.StatusCode != HttpStatusCode.Unauthorized)
                failures.Add($"{route.Method} {route.Path} anonymous: {(int)anonymous.StatusCode} {anonymousCode}, expected 401");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Live_routes_check_the_viewer_token_or_the_sign_in_before_anything_else(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var failures = new List<string>();
        foreach (var route in Routes.Where(r => r.Template.StartsWith("/api/v1/live/", StringComparison.Ordinal)))
        {
            var anonymous = await SendAsync(host, route, signedIn: false);
            var code = await CodeAsync(anonymous);
            var expected = route.Anonymous ? "media.token_invalid" : ProblemCodes.Unauthorized;
            if (anonymous.StatusCode != HttpStatusCode.Unauthorized || code != expected)
                failures.Add($"{route.Method} {route.Path} anonymous: {(int)anonymous.StatusCode} {code}, expected 401 {expected}");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_route_table_lists_exactly_the_endpoints_tagged_livetv(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var tagged = host.Host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<ITagsMetadata>()?.Tags.Contains(ChannelEndpoints.Tag) == true)
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => $"{m} {e.RoutePattern.RawText}"))
            .Order(StringComparer.Ordinal);

        Assert.Equal(Routes.Select(r => $"{r.Method} {r.Template}").Order(StringComparer.Ordinal), tagged);
    }

    private static Task<HttpResponseMessage> SendAsync(ItemHost host, Route route, bool signedIn)
    {
        var request = new HttpRequestMessage(new HttpMethod(route.Method), "/api/v1" + route.Path)
        {
            Content = route.Body switch
            {
                Body.Json => JsonContent.Create(new { }),
                Body.JsonArray => JsonContent.Create(Array.Empty<string>()),
                Body.Image => new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } },
                _ => null,
            },
        };
        if (signedIn)
            request.Headers.Authorization = TestAuth.Admin(host.AdminId);
        return host.Client.SendAsync(request, Ct);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        return text.Length > 0 && System.Text.Json.JsonDocument.Parse(text).RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
