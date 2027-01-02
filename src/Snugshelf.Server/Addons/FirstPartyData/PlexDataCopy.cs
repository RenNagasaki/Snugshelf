using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Data;
using Snugshelf.Data.Addons;

namespace Snugshelf.Server.Addons.FirstPartyData;

/// <summary>
/// The client identifier plex.tv knows this server by, from the column of earlier images into the store of the addon
/// <c>snugshelf.plex</c> as a JSON string. Without one nothing is written and the addon creates its own on first use. The
/// column stays for a rollback of the image.
/// </summary>
public sealed partial class PlexDataCopy(AddonStoreService store, ILogger<PlexDataCopy> logger) : IFirstPartyDataCopy
{
    /// <summary>The key the addon reads (its <c>PlexClientIdentity.StoreKey</c>).</summary>
    public const string ClientIdentifierKey = "client-identifier";

    public string AddonId => ReservedImportSources.PlexAddonId;

    public int LayoutVersion => 1;

    public async Task CopyAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var identifier = await db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId).Select(s => s.PlexClientIdentifier)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(identifier))
            return;
        var result = await store.SetAsync(db, AddonId, AddonStoreScope.Global, ClientIdentifierKey, JsonSerializer.Serialize(identifier), null, long.MaxValue,
            cancellationToken).ConfigureAwait(false);
        if (result.Code is { } code)
            throw new InvalidOperationException($"The store row {ClientIdentifierKey} could not be written: {code}.");
        LogCopied(logger);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The Plex client identifier was copied into the addon store")]
    private static partial void LogCopied(ILogger logger);
}
