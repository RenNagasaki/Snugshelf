using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Playback;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /system/transcoding</c> und <c>POST /system/transcoding/selftest</c> (PLAYBACK „Hardware“), Eigentümer <c>m3-transcode</c>.</summary>
public static class TranscodingEndpoints
{
    public static RouteGroupBuilder MapTranscodingEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var system = api.MapGroup("/system/transcoding").WithTags("Admin").RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        system.MapGet("", (ITranscodeManager manager) => TypedResults.Ok(manager.Status()))
            .WithName("getTranscodingStatus")
            .WithSummary("Detected encoders, running transcode processes and space used under /transcode.");
        system.MapPost("/selftest", SelfTest)
            .WithName("runTranscodingSelftest")
            .WithSummary("Test the configured hardware encoder and suggest a Transcode:Hardware value (result in selfTest).");
        return api;
    }

    private static async Task<Ok<TranscodingStatus>> SelfTest(ITranscodeManager manager, CancellationToken cancellationToken) =>
        TypedResults.Ok(await manager.SelfTestAsync(cancellationToken));
}
