using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.YouTube;

/// <summary>Account link, OAuth client, store rows and user deletion.</summary>
internal static class AccountRegistration
{
    public static void Register(IFirstPartyBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        services.AddSingleton<YouTubeLinkStore>();
        services.AddSingleton<YouTubeLinkedWrites>();
        services.AddSingleton<YouTubeMuteStore>();
        services.AddSingleton<YouTubeSeenStore>();
        services.AddSingleton(builder.AddLock(YouTubeNames.AccountLock, YouTubeAccountLock.Rank));
        services.AddSingleton<YouTubeAccountLock>();
        services.AddSingleton<YouTubeTokenCache>();
        services.AddSingleton<YouTubeFeedStart>();
        services.AddSingleton<YouTubeSettingsService>();
        services.AddSingleton<YouTubeAccountService>();

        builder.AddAuditKind(YouTubeNames.AccountLinkedAudit);
        builder.AddAuditKind(YouTubeNames.AccountRelinkedAudit);
        builder.AddAuditKind(YouTubeNames.AccountUnlinkedAudit);

        builder.HandleLegacy(YouTubeOperations.GetYouTubeSettings, AccountHandlers.GetSettingsAsync);
        builder.HandleLegacy(YouTubeOperations.SetYouTubeSettings, AccountHandlers.SetSettingsAsync);
        builder.HandleLegacy(YouTubeOperations.GetYouTubeAccount, AccountHandlers.GetAccountAsync);
        builder.HandleLegacy(YouTubeOperations.StartYouTubeAccountLink, AccountHandlers.StartLinkAsync);
        builder.HandleLegacy(YouTubeOperations.UnlinkYouTubeAccount, AccountHandlers.UnlinkAsync);
        builder.HandleLegacy(YouTubeOperations.YouTubeOAuthCallback, AccountHandlers.CallbackAsync);

        builder.OnUserDeleting(YouTubeAccountService.OnUserDeletingAsync);
    }
}
