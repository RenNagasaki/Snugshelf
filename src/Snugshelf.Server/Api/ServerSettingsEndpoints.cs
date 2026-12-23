using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Settings;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/server-settings</c> (D120, D125): Einstellungen des Servers, die der Admin zur Laufzeit ändert, nur Admins. Dazu
/// <c>GET /playback/presentation</c> für alle angemeldeten User (Hintergrund und Titelmusik der Detailseiten).
/// </summary>
public static class ServerSettingsEndpoints
{
    public static RouteGroupBuilder MapServerSettingsEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/server-settings").WithTags("Server settings").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        group.MapGet("", GetAsync)
            .WithName("getServerSettings")
            .WithSummary("Settings of the server that admins change at runtime.")
            .WithDescription("metadataLanguage: TMDB language for libraries without their own (Library.Settings.Language), default en-US. "
                + "backdropEnabled (default true) and themeMusicEnabled (default true) switch backdrops and theme music on detail pages, "
                + "ambientBackdropEnabled (default true) shows the backdrop of the home carousel behind the whole app, only effective with backdropEnabled, "
                + "themeVolume 0 to 100 (default 50), themeDownload (default false) downloads theme music for shows with a TVDB id "
                + "once (movies never download: they play a local theme.mp3, theme.m4a or theme.ogg in the movie folder or its collection folder, "
                + "not in a library root folder, picked up by the next scan), featuredLibraryIds limits the featured hub to these libraries (empty = all); it is the default set of both carousel modes, a user's own homeCarousel.libraryIds (D152) overrides it for that user. "
                + "liveTvCreators (admins, adminsAndAllowed; default admins) says who besides admins may create Live TV channels "
                + "(adminsAndAllowed: users with canCreateChannels), liveTvDefaultPlayback (clientStitching, liveHls; default clientStitching) "
                + "is the playback of channels with playback default. "
                + "trailerEmbedEnabled (default true) embeds YouTube trailers on Discover detail pages; while it is on, the "
                + "Content-Security-Policy of every response allows frame-src https://www.youtube-nocookie.com, off removes it. "
                + "adminContact (default null) is the contact line every signed-in user reads through getServerContact, e.g. a mail address or a note.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        group.MapPut("", ReplaceAsync)
            .WithName("replaceServerSettings")
            .WithSummary("Replace the server settings.")
            .WithDescription("400 request.invalid: metadataLanguage is not a tag like de or de-DE, themeVolume outside 0 to 100, "
                + "an unknown library in featuredLibraryIds, an unknown liveTvCreators or liveTvDefaultPlayback text, an adminContact over "
                + $"{Core.Entities.ServerSettings.MaxAdminContactLength} characters after trimming. Fields other than metadataLanguage may be left out and keep their value; "
                + "adminContact is trimmed and an empty text removes it. "
                + "A change does not refresh metadata, run a library refresh for that.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        api.MapGet("/playback/presentation", PresentationAsync)
            .WithTags("Playback")
            .WithName("getPresentationSettings")
            .WithSummary("Server settings for detail pages and the app-wide backdrop every signed-in user needs (D125, D151): backdropEnabled, themeMusicEnabled, themeVolume (0 to 100), trailerEmbedEnabled, ambientBackdropEnabled.")
            .WithDescription("The client plays theme music only if themeMusicEnabled is true and the own preference themeMusic (GET /users/me) is not false. "
                + "The client paints the app-wide backdrop only if backdropEnabled and ambientBackdropEnabled are true and the own preference ambientBackdrop (GET /users/me) is not false. "
                + "trailerEmbedEnabled false: the client links trailers to YouTube instead of embedding them (the CSP blocks the frame).")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return api;
    }

    private static async Task<Ok<PresentationSettings>> PresentationAsync(ServerSettingsService settings, CancellationToken cancellationToken) =>
        TypedResults.Ok(await settings.PresentationAsync(cancellationToken));

    private static async Task<Ok<ServerSettingsView>> GetAsync(ServerSettingsService settings, CancellationToken cancellationToken) =>
        TypedResults.Ok(await settings.GetAsync(cancellationToken));

    private static async Task<Results<Ok<ServerSettingsView>, ProblemHttpResult>> ReplaceAsync(ServerSettingsUpdate request,
        ServerSettingsService settings, CancellationToken cancellationToken)
    {
        var (view, error) = await settings.ReplaceAsync(request, cancellationToken);
        return view is not null
            ? TypedResults.Ok(view)
            : ApiProblem.Create(StatusCodes.Status400BadRequest, error!.Code, error.Message, text: error.Text!);
    }
}
