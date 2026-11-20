using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Metadata;

/// <summary>
/// DI des Moduls <c>Metadata</c> (M1 Welle 1, Plan <c>metadata</c>): Provider, Bilder-Cache, Job-Handler
/// <c>metadata-refresh</c>, Abonnent von <c>ItemsScanned</c>. Der Host ruft das schon auf.
/// </summary>
public static class MetadataModule
{
    public static IServiceCollection AddSnugshelfMetadata(this IServiceCollection services) => services;
}
