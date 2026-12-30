using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Nfo;

public sealed class NfoAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // The host adds a provider as transient unless it is registered already, and resolves it in a new scope per call.
        builder.Services.AddSingleton<NfoMetadataProvider>();
        builder.AddMetadataProvider<NfoMetadataProvider>(NfoMetadataProvider.ProviderId);
    }
}
