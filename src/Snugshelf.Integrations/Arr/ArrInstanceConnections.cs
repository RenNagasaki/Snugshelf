using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Paths;
using Snugshelf.Data;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// An instance with its *arr kind, its decrypted connection (<c>null</c> when the API key cannot be decrypted) and its
/// settings (path mappings, remove entry after delete).
/// </summary>
public sealed record ArrInstanceConnection(ExternalService Instance, ArrKind Kind, ArrConnection? Connection, ArrServiceSettings Settings)
{
    public IReadOnlyList<PathMapping> Mappings => Settings.PathMappings;
}

/// <summary>Loads instances with their connections, without any library link (D145).</summary>
public sealed class ArrInstanceConnections(IDbContextFactory<SnugshelfDbContext> contexts, ArrSecrets secrets)
{
    /// <summary>Every instance of <paramref name="kind"/> (all when <c>null</c>), in instance-id order.</summary>
    public async Task<IReadOnlyList<ArrInstanceConnection>> LoadAsync(ArrKind? kind, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = ArrServices.Of(db.ExternalServices.AsNoTracking());
        if (kind is { } k)
        {
            var key = ArrKinds.ToKey(k);
            query = query.Where(i => i.Kind == key);
        }
        var instances = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. instances.Where(i => ArrKinds.TryParse(i.Kind, out _)).OrderBy(i => i.Id).Select(Connect)];
    }

    public ArrInstanceConnection Connect(ExternalService instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var kind = ArrKinds.Parse(instance.Kind);
        var key = secrets.UnprotectApiKey(instance.SecretEncrypted);
        var connection = key is null ? null : new ArrConnection(kind, BaseUri(instance.BaseUrl), key);
        return new ArrInstanceConnection(instance, kind, connection, ArrServices.SettingsOf(instance));
    }

    private static Uri BaseUri(string baseUrl) => new(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/", UriKind.Absolute);
}

/// <summary>The *arr rows of the neutral service table.</summary>
public static class ArrServices
{
    public static IQueryable<ExternalService> Of(IQueryable<ExternalService> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.Where(s => s.AddonId == TransitionalArr.AddonId && (s.Kind == TransitionalArr.Sonarr || s.Kind == TransitionalArr.Radarr));
    }

    // Settings the *arr code did not write read as an instance without mappings that keeps its entries.
    public static ArrServiceSettings SettingsOf(ExternalService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return ArrServiceSettings.Parse(service.Settings) ?? new ArrServiceSettings();
    }
}
