namespace Snugshelf.Addons.Abstractions.Providers;

/// <summary>
/// The images of a metadata or catalogue provider (contract 1.4.0), reached by key (<see cref="ProviderRules.ImageKeyPattern"/>)
/// through the host's signed route <c>GET /api/v1/images/provider/&lt;providerId&gt;/&lt;key&gt;</c>. The host serves only
/// JPEG, PNG and WebP bytes of at most 10 MiB and asks with the time limit of a request call (5 s); clients never reach the
/// provider's own servers.
/// </summary>
public interface IProviderImages
{
    /// <summary>The size names the provider serves (<see cref="ProviderRules.NamePattern"/>, at least one); the first is the default.</summary>
    IReadOnlyList<string> Sizes { get; }

    /// <summary>The size of person photos, one of <see cref="Sizes"/>; <c>null</c> (default) = the first (contract 1.9.0). Read once at load.</summary>
    string? PhotoSize => null;

    /// <summary>The bytes of the image <paramref name="key"/> in <paramref name="size"/> (one of <see cref="Sizes"/>); <c>null</c> for an unknown key.</summary>
    Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken);
}

/// <summary>
/// A provider is temporarily unreachable (contract 1.4.0). The host keeps the provider's stored ids and values for the
/// item (refresh), answers 503 <c>metadata.provider_unavailable</c> on request paths and 502 on image routes; unlike any
/// other exception it raises no <c>addon.handler_failed</c> notice. The host's time limit does raise it, so a provider
/// ends its own slow calls shortly before the limit with this exception.
/// </summary>
public sealed class ProviderUnavailableException : Exception
{
    public ProviderUnavailableException()
    {
    }

    public ProviderUnavailableException(string message)
        : base(message)
    {
    }

    public ProviderUnavailableException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
