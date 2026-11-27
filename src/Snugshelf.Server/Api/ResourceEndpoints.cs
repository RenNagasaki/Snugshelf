using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Monitoring;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /system/resources</c>: Verlauf von CPU, RAM, GPU und Bandbreite fürs Admin-Dashboard (D118).</summary>
public static class ResourceEndpoints
{
    public static RouteGroupBuilder MapResourceEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/system/resources", (IResourceMonitor monitor) => TypedResults.Ok(monitor.Snapshot()))
            .WithTags("Admin")
            .WithName("getSystemResources")
            .WithSummary("CPU, memory, GPU and bandwidth of the server and its FFmpeg processes for the last 10 minutes, oldest sample first.")
            .WithDescription("Samples are kept in memory only and start empty after a restart. cpuPercent is relative to cpuCores, gpu* values cover the whole device and are null without a reading (gpuUnavailable: notConfigured, unsupported, unavailable).")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return api;
    }
}
