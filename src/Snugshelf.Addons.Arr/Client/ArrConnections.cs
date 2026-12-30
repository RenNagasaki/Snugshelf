using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>Target of a call: the base URL with a trailing <c>/</c> (a URL prefix stays) and the API key in plain text.</summary>
internal sealed record ArrConnection(ArrKind Kind, Uri BaseUri, string ApiKey)
{
    public override string ToString() => $"{Kind} {BaseUri}";
}

/// <summary>
/// A service with its *arr kind, its connection (<c>null</c> when the API key cannot be read) and its settings; settings the
/// *arr code did not write read as an instance without mappings that keeps its entries.
/// </summary>
internal sealed record ArrInstanceConnection(ServiceRecord Service, ArrKind Kind, ArrConnection? Connection, ArrServiceSettings Settings)
{
    public Guid Id => Service.Id;

    public IReadOnlyList<PathMapping> Mappings => Settings.PathMappings;
}

/// <summary>The one way from a service record to a connection.</summary>
internal static class ArrConnections
{
    /// <summary>
    /// <paramref name="readKey"/> is <see cref="IAddonServices.ReadSecretAsync"/>. Its <see cref="AddonServiceException"/> of a
    /// service deleted meanwhile passes through; each caller decides what that means.
    /// </summary>
    public static async Task<ArrInstanceConnection> ConnectAsync(ServiceRecord service, Func<Guid, CancellationToken, Task<string?>> readKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(readKey);
        return Connect(service, await readKey(service.Id, cancellationToken).ConfigureAwait(false));
    }

    public static ArrInstanceConnection Connect(ServiceRecord service, string? apiKey)
    {
        ArgumentNullException.ThrowIfNull(service);
        var kind = ArrKinds.Parse(service.Kind);
        var connection = string.IsNullOrEmpty(apiKey) ? null : new ArrConnection(kind, BaseUri(service.BaseUrl), apiKey);
        return new ArrInstanceConnection(service, kind, connection, SettingsOf(service));
    }

    public static ArrServiceSettings SettingsOf(ServiceRecord service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return ArrServiceSettings.Parse(service.SettingsJson) ?? new ArrServiceSettings();
    }

    private static Uri BaseUri(string baseUrl) => new(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/", UriKind.Absolute);
}
