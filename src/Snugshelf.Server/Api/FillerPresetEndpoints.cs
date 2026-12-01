using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/filler-presets</c> (LIVE_TV "API"): reusable rules that pick clips for one filler role, <c>m6-schedule</c>; until
/// then 501. Owners and admins edit; creating needs the right to create channels.
/// </summary>
public static class FillerPresetEndpoints
{
    public static RouteGroupBuilder MapFillerPresetEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var presets = api.MapGroup("/filler-presets").WithTags(ChannelEndpoints.Tag)
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        presets.MapGet("/", List)
            .WithName("listFillerPresets")
            .WithSummary("Own filler presets; admins see all.")
            .Produces<IReadOnlyList<FillerPresetView>>();
        presets.MapPost("/", Create)
            .WithName("createFillerPreset")
            .WithSummary("Create a filler preset. minSpacingMinutes defaults to 8.")
            .WithDescription("400 request.invalid. 403 channel.create_forbidden.")
            .Produces<FillerPresetView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        presets.MapGet("/{id:guid}", Get)
            .WithName("getFillerPreset")
            .WithSummary("A filler preset with canEdit.")
            .WithDescription("404 filler_preset.not_found.")
            .Produces<FillerPresetView>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        presets.MapPut("/{id:guid}", Replace)
            .WithName("replaceFillerPreset")
            .WithSummary("Replace a filler preset with the version last read; channels using it rebuild their future programs.")
            .WithDescription("400 request.invalid. 403 channel.create_forbidden. 404 filler_preset.not_found. 409 filler_preset.version_conflict.")
            .Produces<FillerPresetView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        presets.MapDelete("/{id:guid}", Delete)
            .WithName("deleteFillerPreset")
            .WithSummary("Delete a filler preset and its assignments; channels using it rebuild their future programs.")
            .WithDescription("403 channel.create_forbidden. 404 filler_preset.not_found.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static ProblemHttpResult List() => ApiProblem.NotImplemented();

    private static ProblemHttpResult Create(FillerPresetInput request) => ApiProblem.NotImplemented();

    private static ProblemHttpResult Get(Guid id) => ApiProblem.NotImplemented();

    private static ProblemHttpResult Replace(Guid id, FillerPresetInput request) => ApiProblem.NotImplemented();

    private static ProblemHttpResult Delete(Guid id) => ApiProblem.NotImplemented();
}
