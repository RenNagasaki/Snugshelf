using Microsoft.AspNetCore.Http.HttpResults;

namespace Snugshelf.Server.Api;

public static class SystemEndpoints
{
    public static RouteGroupBuilder MapSystemEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var system = api.MapGroup("/system").WithTags("System");
        system.MapGet("/info", GetInfo)
            .WithName("getSystemInfo")
            .WithSummary("Server version, minimum client version, license and source code link.")
            .AllowAnonymous();
        return api;
    }

    private static Ok<SystemInfoResponse> GetInfo(ISystemInfo info) => TypedResults.Ok(info.Get());
}
