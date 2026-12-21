namespace Snugshelf.Core.Metadata.Providers;

/// <summary>
/// Which metadata and catalogue providers count at one moment (D169 (5)): a provider counts while its addon is
/// available and it reports itself active. Take one per request or refreshed item and pass it on, so every decision of
/// that call sees the same providers.
/// </summary>
public sealed class ProviderSnapshot(IReadOnlySet<string> activeMetadata, IReadOnlySet<string> activeCatalogue)
{
    public static ProviderSnapshot None { get; } = new(new HashSet<string>(), new HashSet<string>());

    public bool IsMetadataActive(string providerId) => activeMetadata.Contains(providerId);

    public bool IsCatalogueActive(string providerId) => activeCatalogue.Contains(providerId);

    /// <summary>The active metadata provider ids (unordered; order comes from the registry).</summary>
    public IReadOnlySet<string> ActiveMetadata => activeMetadata;

    public IReadOnlySet<string> ActiveCatalogue => activeCatalogue;
}

/// <summary>Takes a <see cref="ProviderSnapshot"/> (the host: addon availability plus each provider's own <c>IsActive</c>).</summary>
public interface IProviderSnapshots
{
    Task<ProviderSnapshot> TakeAsync(CancellationToken cancellationToken);
}
