using Snugshelf.Core.Avatars;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Users;

namespace Snugshelf.Server.Avatars;

/// <summary>
/// Registration of the avatar folder (D155): store, avatar URLs, the own-avatar service, the file step of the user
/// deletion and the housekeeping step <c>avatars</c>.
/// </summary>
public static class AvatarServices
{
    public static IServiceCollection AddSnugshelfAvatars(this IServiceCollection services)
    {
        services.AddSingleton<AvatarStore>();
        services.AddSingleton<IAvatarStore>(sp => sp.GetRequiredService<AvatarStore>());
        services.AddSingleton<UserAvatarUrls>();
        services.AddSingleton<IUserAvatarUrls>(sp => sp.GetRequiredService<UserAvatarUrls>());
        services.AddSingleton<UserAvatarService>();
        services.AddSingleton<IUserDeletionStep, AvatarFileUserDeletionStep>();
        services.AddSingleton<IHousekeepingStep, AvatarOrphanStep>();
        return services;
    }
}
