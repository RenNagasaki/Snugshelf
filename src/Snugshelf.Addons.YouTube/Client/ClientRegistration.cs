using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.YouTube;

internal static class ClientRegistration
{
    public static void Register(IFirstPartyBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton<YouTubeQuota>();
        builder.Services.AddSingleton<YouTubeApi>();
    }
}
