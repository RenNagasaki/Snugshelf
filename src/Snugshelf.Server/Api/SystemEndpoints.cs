using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Configuration;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Views.Catalogue;

namespace Snugshelf.Server.Api;

public static class SystemEndpoints
{
    public static RouteGroupBuilder MapSystemEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var system = api.MapGroup("/system").WithTags("System");
        system.MapGet("/info", GetInfo)
            .WithName("getSystemInfo")
            .WithSummary("Server version, minimum client version, license, source code link, whether first-time setup is open and the served view formats.")
            .AllowAnonymous();
        system.MapGet("/licenses", GetLicenses)
            .WithName("getThirdPartyLicenses")
            .WithSummary("Third-party notices and the bundled programs with their source versions (AGPL §13, GPL for jellyfin-ffmpeg).")
            .WithDescription("notices is null when the server was built without them (development build).")
            .AllowAnonymous();
        return api;
    }

    private static Ok<SystemInfoResponse> GetInfo(ISystemInfo info, SetupTokenStore setup, SnugshelfSettings settings, IViewFormats formats) =>
        TypedResults.Ok(info.Get() with { SetupRequired = setup.IsOpen, StallSeconds = settings.Playback.StallSeconds, ViewFormats = formats.Served });

    private static Ok<ThirdPartyLicensesResponse> GetLicenses(IThirdPartyLicenses licenses) => TypedResults.Ok(licenses.Get());
}
