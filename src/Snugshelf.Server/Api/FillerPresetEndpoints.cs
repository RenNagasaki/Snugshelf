using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.LiveTv;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.LiveTv.Schedule.Api;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/filler-presets</c> (LIVE_TV "API"): reusable rules that pick clips for one filler role, through
/// <see cref="IFillerPresets"/> (<c>m6-schedule</c>). Owners and admins edit; creating needs the right to create channels.
/// A field path of a validation error is in the problem extension <c>field</c>.
/// </summary>
public static class FillerPresetEndpoints
{
    public static RouteGroupBuilder MapFillerPresetEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var presets = api.MapGroup("/filler-presets").WithTags(ChannelEndpoints.Tag)
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        presets.MapGet("/", ListAsync)
            .WithName("listFillerPresets")
            .WithSummary("Own filler presets; admins see all.")
            .Produces<IReadOnlyList<FillerPresetView>>();
        presets.MapPost("/", CreateAsync)
            .WithName("createFillerPreset")
            .WithSummary("Create a filler preset. minSpacingMinutes defaults to 8.")
            .WithDescription("400 request.invalid. 403 channel.create_forbidden.")
            .Produces<FillerPresetView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        presets.MapGet("/{id:guid}", GetAsync)
            .WithName("getFillerPreset")
            .WithSummary("A filler preset with canEdit.")
            .WithDescription("404 filler_preset.not_found.")
            .Produces<FillerPresetView>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        presets.MapPut("/{id:guid}", ReplaceAsync)
            .WithName("replaceFillerPreset")
            .WithSummary("Replace a filler preset with the version last read; channels using it rebuild their future programs.")
            .WithDescription("400 request.invalid (also a role change while a channel uses the preset, field role). 404 filler_preset.not_found. 409 filler_preset.version_conflict (also when channels keep starting to use the preset during the write).")
            .Produces<FillerPresetView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        presets.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deleteFillerPreset")
            .WithSummary("Delete a filler preset and its assignments; channels using it rebuild their future programs.")
            .WithDescription("404 filler_preset.not_found. 409 filler_preset.version_conflict (channels keep starting to use the preset during the delete).")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<FillerPresetView>>, ProblemHttpResult>> ListAsync(
        ClaimsPrincipal user, ItemService items, IFillerPresets presets, CancellationToken cancellationToken) =>
        await ChannelEndpoints.ViewerAsync(user, items, cancellationToken) is { } viewer
            ? TypedResults.Ok(await presets.ListAsync(viewer, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Created<FillerPresetView>, ProblemHttpResult>> CreateAsync(
        FillerPresetInput request, ClaimsPrincipal user, ItemService items, IFillerPresets presets, CancellationToken cancellationToken)
    {
        if (await ChannelEndpoints.ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await presets.CreateAsync(viewer, request, cancellationToken);
        return result.Value is { } preset ? TypedResults.Created($"filler-presets/{preset.Id}", preset) : ChannelEndpoints.Problem(result);
    }

    private static async Task<Results<Ok<FillerPresetView>, ProblemHttpResult>> GetAsync(
        Guid id, ClaimsPrincipal user, ItemService items, IFillerPresets presets, CancellationToken cancellationToken) =>
        await ChannelEndpoints.ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await presets.GetAsync(viewer, id, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<Ok<FillerPresetView>, ProblemHttpResult>> ReplaceAsync(
        Guid id, FillerPresetInput request, ClaimsPrincipal user, ItemService items, IFillerPresets presets, CancellationToken cancellationToken) =>
        await ChannelEndpoints.ViewerAsync(user, items, cancellationToken) is { } viewer
            ? OkOrProblem(await presets.ReplaceAsync(viewer, id, request, cancellationToken))
            : ApiProblem.NotSignedIn();

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id, ClaimsPrincipal user, ItemService items, IFillerPresets presets, CancellationToken cancellationToken)
    {
        if (await ChannelEndpoints.ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await presets.DeleteAsync(viewer, id, cancellationToken);
        return result.Succeeded ? TypedResults.NoContent() : ChannelEndpoints.Problem(result);
    }

    private static Results<Ok<FillerPresetView>, ProblemHttpResult> OkOrProblem(LiveTvResult<FillerPresetView> result) =>
        result.Succeeded ? TypedResults.Ok(result.Value!) : ChannelEndpoints.Problem(result);
}
