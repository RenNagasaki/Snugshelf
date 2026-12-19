using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Data.Collections;

namespace Snugshelf.Metadata.Collections;

/// <summary>Registration of manual and smart collections (D155 (k), (s)) and the smart membership for deletion rules.</summary>
public static class CollectionServices
{
    public static IServiceCollection AddSnugshelfCollections(this IServiceCollection services)
    {
        services.AddSingleton<CollectionService>();
        services.AddSingleton<LibraryPeopleService>();
        services.AddSingleton<ISmartCollectionMembership, SmartCollectionMembership>();
        return services;
    }
}
