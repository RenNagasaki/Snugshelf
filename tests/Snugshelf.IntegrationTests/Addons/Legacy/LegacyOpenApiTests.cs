using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Integrations.YouTube;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Legacy;
using Snugshelf.Server.Views.Enrichment;
using static Snugshelf.IntegrationTests.Views.Enrichment.EnrichmentRequests;

namespace Snugshelf.IntegrationTests.Addons.Legacy;

/// <summary>
/// Four YouTube operations mapped a second time through <see cref="ILegacyEndpoints"/> keep their OpenAPI operation object
/// except path and operation id, so an addon can take them over without a change of the API.
/// </summary>
public sealed class LegacyOpenApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Operations_declared_through_legacy_endpoints_have_the_operation_objects_of_the_originals()
    {
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s => s.AddSingleton<ILegacyEndpoints, YouTubeCopies>());
        var document = await JsonAsync(await host.Client.GetAsync("/api/v1/openapi.json", Ct));
        var operations = document["paths"]!.AsObject().SelectMany(p => p.Value!.AsObject())
            .Select(o => o.Value!.AsObject()).Where(o => o.ContainsKey("operationId"))
            .ToDictionary(o => o["operationId"]!.GetValue<string>());

        var pairs = new[] { "getYouTubeVideo", "setYouTubeChannelBell", "getNextYouTubeVideo", "youTubeOAuthCallback" }
            .Select(id => (Original: Text(operations[id]), Copy: Text(operations["copy-" + id]))).ToList();

        Assert.Equal(pairs.Select(p => p.Original), pairs.Select(p => p.Copy));
        Assert.Contains("Snugshelf-Catalogue", pairs[0].Copy, StringComparison.Ordinal);
    }

    /// <summary>The operation in document order without its id, so a reordered member fails too.</summary>
    private static string Text(JsonObject operation)
    {
        var copy = operation.DeepClone().AsObject();
        copy.Remove("operationId");
        return copy.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private sealed class YouTubeCopies : ILegacyEndpoints
    {
        private const string LinkErrors = "409 youtube.not_linked: no linked account. 409 youtube.needs_relink: the link has to be renewed (reason in getYouTubeAccount). "
            + "409 youtube.quota_exceeded: the server's daily Data API quota is used up (resets at midnight Pacific time). 502 youtube.unreachable: YouTube did not answer.";

        public string AddonId => "snugshelf.copies";

        public IReadOnlyList<LegacyOperation> Operations { get; } =
            [new("copy-getYouTubeVideo"), new("copy-setYouTubeChannelBell"), new("copy-getNextYouTubeVideo"), new("copy-youTubeOAuthCallback")];

        public void Map(RouteGroupBuilder api)
        {
            var youtube = api.MapGroup("/copies").WithTags("YouTube");
            youtube.MapGet("/oauth/callback", CallbackAsync).AllowAnonymous()
                .WithName("copy-youTubeOAuthCallback")
                .WithSummary("Redirect target of the Google consent (anonymous). Takes the state once, exchanges the code for a refresh token, stores the link and "
                    + "redirects (302) to /account/youtube; failures redirect with linkError (youtube.oauth_state_invalid, youtube.oauth_denied, youtube.oauth_failed, "
                    + "youtube.oauth_not_configured, youtube.busy).")
                .Produces(StatusCodes.Status302Found);
            var libraries = youtube.MapGroup("/libraries/{libraryId:guid}").RequireAuthorization()
                .ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status404NotFound);
            libraries.MapPut("/channels/{channelId}/bell", SetBellAsync)
                .WithName("copy-setYouTubeChannelBell")
                .WithEnrichedModel(EnrichedModels.YouTubeSubscriptionView)
                .WithSummary("Switch the notifications of one subscribed channel on or off (body { \"on\": bool }); YouTube itself is not changed.")
                .WithDescription("400 youtube.state_invalid: no body. 404 youtube.not_subscribed: the linked account does not subscribe to the channel. " + LinkErrors)
                .Produces<YouTubeSubscriptionView>()
                .ProducesProblem(StatusCodes.Status400BadRequest)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .ProducesProblem(StatusCodes.Status502BadGateway);
            libraries.MapGet("/videos/{videoId}", GetVideoAsync)
                .WithName("copy-getYouTubeVideo")
                .WithEnrichedModel(EnrichedModels.YouTubeVideoView)
                .WithSummary("One video of a subscribed channel, or with from=playlist:<id> an entry of that own playlist (position picks the entry when the video is in "
                    + "it twice), with the caller's state.")
                .WithDescription("400 youtube.source_invalid: from is not feed, channel:<id> or playlist:<id>. 404 youtube.video_not_found: unknown, removed or not "
                    + "reachable for the caller. " + LinkErrors)
                .Produces<YouTubeVideoView>()
                .ProducesProblem(StatusCodes.Status400BadRequest)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .ProducesProblem(StatusCodes.Status502BadGateway);
            libraries.MapGet("/videos/{videoId}/next", GetNextVideoAsync)
                .WithName("copy-getNextYouTubeVideo")
                .WithEnrichedModel(EnrichedModels.YouTubeVideoView)
                .WithSummary("The video to play after this one: from=feed or channel:<id> the next older one not watched, from=playlist:<id> the next position "
                    + "(position = the current entry's). 204: end of the list or the video is not in it.")
                .WithDescription("400 youtube.source_invalid. 404 youtube.source_not_found: the channel is not subscribed or the playlist not own. " + LinkErrors)
                .Produces<YouTubeVideoView>()
                .Produces(StatusCodes.Status204NoContent)
                .ProducesProblem(StatusCodes.Status400BadRequest)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .ProducesProblem(StatusCodes.Status502BadGateway);
        }

        private static Task<IResult> CallbackAsync(HttpContext context, ILegacyDispatcher addon, string? state = null, string? code = null, string? error = null) =>
            addon.DispatchAsync(context, "copy-youTubeOAuthCallback");

        private static Task<IResult> SetBellAsync(Guid libraryId, string channelId,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] YouTubeBellInput? input, HttpContext context, ILegacyDispatcher addon) =>
            addon.DispatchAsync(context, "copy-setYouTubeChannelBell", input);

        private static Task<IResult> GetVideoAsync(Guid libraryId, string videoId, HttpContext context, ILegacyDispatcher addon,
            string? from = null, int? position = null) =>
            addon.DispatchAsync(context, "copy-getYouTubeVideo");

        private static Task<IResult> GetNextVideoAsync(Guid libraryId, string videoId, HttpContext context, ILegacyDispatcher addon,
            string? from = null, int? position = null) =>
            addon.DispatchAsync(context, "copy-getNextYouTubeVideo");
    }
}
