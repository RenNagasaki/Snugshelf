using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.LiveTv;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/channels</c> (LIVE_TV "API"): channels, schedule, reset, logo and <c>now</c>, filled by <c>m6-schedule</c> through
/// <see cref="ILiveTvChannels"/>; until then 501. Signed in through the group; owner and admin checks come with the
/// implementation. The logo GET is anonymous with a signed URL like <c>/images</c>.
/// </summary>
public static class ChannelEndpoints
{
    public const string Tag = "livetv";

    public static RouteGroupBuilder MapChannelEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var channels = api.MapGroup("/channels").WithTags(Tag)
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        channels.MapGet("/", List)
            .WithName("listChannels")
            .WithSummary("Channels the user may see, by number, each with the running and the next content program.")
            .Produces<IReadOnlyList<ChannelSummary>>();
        channels.MapPost("/", Create)
            .WithName("createChannel")
            .WithSummary("Create a channel. Without number the next free one, without timeZone LiveTv:DefaultTimeZone.")
            .WithDescription("400 request.invalid. 403 channel.create_forbidden (not an admin and not allowed by liveTvCreators and "
                + "canCreateChannels). 409 channel.number_taken.")
            .Produces<ChannelView>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);
        channels.MapGet("/{id:guid}", Get)
            .WithName("getChannel")
            .WithSummary("A channel with canEdit and its logo URL signed for the caller.")
            .WithDescription("404 channel.not_found (also for a channel the caller may not see).")
            .Produces<ChannelView>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapPatch("/{id:guid}", Update)
            .WithName("updateChannel")
            .WithSummary("Change a channel with the version last read. Missing fields stay, clear names nullable fields to empty; ownerUserId admins only.")
            .WithDescription("400 request.invalid (also an unknown name in clear). 403 channel.edit_forbidden. 404 channel.not_found. "
                + "409 channel.version_conflict, channel.number_taken.")
            .Produces<ChannelView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        channels.MapDelete("/{id:guid}", Delete)
            .WithName("deleteChannel")
            .WithSummary("Delete a channel with its schedule, programs and logo; open sessions of it end.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapGet("/{id:guid}/schedule", GetSchedule)
            .WithName("getChannelSchedule")
            .WithSummary("The editable schedule: blocks with entries and fillers, channel-wide fillers and the schedule version. Owner and admins only.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces<ScheduleView>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapPut("/{id:guid}/schedule", ReplaceSchedule)
            .WithName("replaceChannelSchedule")
            .WithSummary("Replace the whole schedule with the version last read; programs are rebuilt from the end of the running one.")
            .WithDescription("400 schedule.invalid (with field paths). 403 channel.edit_forbidden, channel.source_forbidden. "
                + "404 channel.not_found. 409 channel.version_conflict.")
            .Produces<ScheduleView>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        channels.MapPost("/{id:guid}/reset", Reset)
            .WithName("resetChannel")
            .WithSummary("Set every source position back to the start and rebuild from now: 202 { jobId } (job channel-schedule).")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces<JobEnqueueResult>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapPut("/{id:guid}/logo", SetLogo)
            .WithName("setChannelLogo")
            .WithSummary("Replace the logo with a PNG or WebP body of at most 1 MiB and 1024 px per side. Returns the new signed logo URL.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found. 413 logo.too_large. 415 logo.unsupported.")
            .Accepts<Stream>("image/png", "image/webp")
            .Produces<LogoResult>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);
        channels.MapDelete("/{id:guid}/logo", DeleteLogo)
            .WithName("deleteChannelLogo")
            .WithSummary("Remove the logo.")
            .WithDescription("403 channel.edit_forbidden. 404 channel.not_found.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapGet("/{id:guid}/logo", GetLogo)
            .WithName("getChannelLogo")
            .WithSummary("The logo image. Use logoUrl (v and st from a signed URL with a time window), no header. Cache-Control: private, max-age=31536000, immutable.")
            .WithDescription("404 channel.not_found (also an invalid or expired signature, or a channel the signer may not see).")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: "image/png", additionalContentTypes: ["image/webp"])
            .ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapGet("/{id:guid}/now", Now)
            .WithName("getChannelNow")
            .WithSummary("The program at the server time (or at, UTC), the offset into it in ms and the next program. Reads one materialized row.")
            .WithDescription("404 channel.not_found. 503 channel.schedule_pending (no program at that time yet, a channel-schedule job is enqueued).")
            .Produces<NowView>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return api;
    }

    private static ProblemHttpResult List() => ApiProblem.NotImplemented();

    private static ProblemHttpResult Create(ChannelCreate request) => ApiProblem.NotImplemented();

    private static ProblemHttpResult Get(Guid id) => ApiProblem.NotImplemented();

    private static ProblemHttpResult Update(Guid id, ChannelPatch request) => ApiProblem.NotImplemented();

    private static ProblemHttpResult Delete(Guid id) => ApiProblem.NotImplemented();

    private static ProblemHttpResult GetSchedule(Guid id) => ApiProblem.NotImplemented();

    private static ProblemHttpResult ReplaceSchedule(Guid id, ScheduleView request) => ApiProblem.NotImplemented();

    private static ProblemHttpResult Reset(Guid id) => ApiProblem.NotImplemented();

    private static ProblemHttpResult SetLogo(Guid id) => ApiProblem.NotImplemented();

    private static ProblemHttpResult DeleteLogo(Guid id) => ApiProblem.NotImplemented();

    private static ProblemHttpResult GetLogo(Guid id, string? v, string? st) => ApiProblem.NotImplemented();

    private static ProblemHttpResult Now(Guid id, DateTimeOffset? at) => ApiProblem.NotImplemented();
}
