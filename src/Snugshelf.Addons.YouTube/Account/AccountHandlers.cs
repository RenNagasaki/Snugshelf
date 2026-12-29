using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Http;

namespace Snugshelf.Addons.YouTube;

/// <summary>Answer of the settings operations: the stored client plus the redirect URI to register at Google.</summary>
internal sealed record YouTubeSettingsResponse(string? ClientId, bool HasSecret, string RedirectUri);

/// <summary>The operations of settings and account.</summary>
internal static class AccountHandlers
{
    public const string CallbackPath = "/api/v1/youtube/oauth/callback";

    public const string AccountPage = "/account/youtube";

    public static async Task<AddonResult> GetSettingsAsync(AddonLegacyRequest request)
    {
        var view = await request.Services.GetRequiredService<YouTubeSettingsService>().GetAsync(request.RequestAborted).ConfigureAwait(false);
        return Settings(request, view);
    }

    public static async Task<AddonResult> SetSettingsAsync(AddonLegacyRequest request)
    {
        var input = await request.ReadJsonAsync<YouTubeSettingsInput>().ConfigureAwait(false) ?? new YouTubeSettingsInput();
        var result = await request.Services.GetRequiredService<YouTubeSettingsService>().SetAsync(input, request.RequestAborted).ConfigureAwait(false);
        return result.IsOk ? Settings(request, result.Value!) : YouTubeLinkedWrites.Answer(result);
    }

    public static async Task<AddonResult> GetAccountAsync(AddonLegacyRequest request) =>
        AddonResult.Json(await Account(request).GetAsync(request.UserId, request.RequestAborted).ConfigureAwait(false));

    public static async Task<AddonResult> StartLinkAsync(AddonLegacyRequest request) =>
        (await Account(request).StartAsync(request.UserId, request.GetAbsoluteUrl(CallbackPath), request.RequestAborted).ConfigureAwait(false)).ToAddonResult();

    public static async Task<AddonResult> UnlinkAsync(AddonLegacyRequest request)
    {
        var result = await Account(request).UnlinkAsync(request.UserId, request.RequestAborted).ConfigureAwait(false);
        return result.IsOk ? AddonResult.NoContent() : result.ToAddonResult();
    }

    public static async Task<AddonResult> CallbackAsync(AddonLegacyRequest request)
    {
        var failure = await Account(request).CallbackAsync(request.GetQuery("state"), request.GetQuery("code"), request.GetQuery("error"), request.RequestAborted)
            .ConfigureAwait(false);
        return AddonResult.Redirect(failure is null ? AccountPage : $"{AccountPage}?linkError={Uri.EscapeDataString(failure)}");
    }

    private static YouTubeAccountService Account(AddonLegacyRequest request) => request.Services.GetRequiredService<YouTubeAccountService>();

    private static AddonResult Settings(AddonLegacyRequest request, YouTubeSettingsView view) =>
        AddonResult.Json(new YouTubeSettingsResponse(view.ClientId, view.HasSecret, request.GetAbsoluteUrl(CallbackPath)));
}
