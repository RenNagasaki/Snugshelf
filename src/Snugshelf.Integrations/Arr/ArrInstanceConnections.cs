using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Paths;
using Snugshelf.Data;

namespace Snugshelf.Integrations.Arr;

/// <summary>An instance with its decrypted connection (<c>null</c> when the API key cannot be decrypted) and path mappings.</summary>
public sealed record ArrInstanceConnection(ArrInstance Instance, ArrConnection? Connection, IReadOnlyList<PathMapping> Mappings);

/// <summary>Loads instances with their connections, without any library link (D145).</summary>
public sealed class ArrInstanceConnections(IDbContextFactory<SnugshelfDbContext> contexts, ArrSecrets secrets)
{
    /// <summary>Every instance of <paramref name="kind"/> (all when <c>null</c>), in instance-id order.</summary>
    public async Task<IReadOnlyList<ArrInstanceConnection>> LoadAsync(ArrKind? kind, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.ArrInstances.AsNoTracking();
        if (kind is { } k)
            query = query.Where(i => i.Kind == k);
        var instances = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. instances.OrderBy(i => i.Id).Select(Connect)];
    }

    public ArrInstanceConnection Connect(ArrInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var key = secrets.UnprotectApiKey(instance.ApiKeyEncrypted);
        var connection = key is null ? null : new ArrConnection(instance.Kind, BaseUri(instance.BaseUrl), key);
        return new ArrInstanceConnection(instance, connection, ArrInstanceService.ReadMappings(instance.PathMappings));
    }

    private static Uri BaseUri(string baseUrl) => new(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/", UriKind.Absolute);
}
