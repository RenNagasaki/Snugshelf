namespace Snugshelf.Server.Views.Catalogue;

public enum ClientCatalogueStatus
{
    /// <summary>The request carries no <c>Snugshelf-Catalogue</c> header.</summary>
    None,

    /// <summary>The header names no registered catalogue (malformed, never registered, removed or not restored).</summary>
    Unknown,

    Known,
}

/// <summary>The catalogue of the current request. <see cref="Catalogue"/> is set only when <see cref="Status"/> is Known.</summary>
public sealed record ClientCatalogueState(ClientCatalogueStatus Status, string? Hash, ClientCatalogueDocument? Catalogue)
{
    public static readonly ClientCatalogueState None = new(ClientCatalogueStatus.None, null, null);
}

/// <summary>
/// The <c>Snugshelf-Catalogue</c> header of the current request, resolved once per request (scoped). Only view
/// endpoints and enriched raw operations ask; every other operation ignores the header.
/// </summary>
public interface IClientCatalogueContext
{
    ValueTask<ClientCatalogueState> GetAsync(CancellationToken cancellationToken);
}

public sealed class ClientCatalogueContext(IHttpContextAccessor accessor, ClientCatalogueStore store) : IClientCatalogueContext
{
    public const string HeaderName = "Snugshelf-Catalogue";

    private ClientCatalogueState? _state;

    public async ValueTask<ClientCatalogueState> GetAsync(CancellationToken cancellationToken)
    {
        if (_state is { } resolved)
            return resolved;
        _state = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        return _state;
    }

    private async Task<ClientCatalogueState> ResolveAsync(CancellationToken cancellationToken)
    {
        var values = accessor.HttpContext?.Request.Headers[HeaderName] ?? default;
        if (values.Count == 0)
            return ClientCatalogueState.None;
        var hash = values.Count == 1 ? values[0]?.Trim() : null;
        if (!ClientCatalogueNormalizer.IsHash(hash))
            return new ClientCatalogueState(ClientCatalogueStatus.Unknown, hash, null);
        var catalogue = await store.FindAsync(hash!, cancellationToken).ConfigureAwait(false);
        return catalogue is null
            ? new ClientCatalogueState(ClientCatalogueStatus.Unknown, hash, null)
            : new ClientCatalogueState(ClientCatalogueStatus.Known, hash, catalogue);
    }
}
