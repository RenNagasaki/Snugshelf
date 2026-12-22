using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>A holding as the *arr code reads it: entry id, kind, TMDB and TVDB ids and quality profile as numbers.</summary>
internal sealed record ArrHolding(
    Guid Id, Guid InstanceId, int EntryId, DiscoverKind Kind, string? TmdbId, string? TvdbId, int QualityProfileId, List<int>? HeldSeasons,
    DateTimeOffset SyncedAt);

/// <summary>A holding with its catalogue id rows, ready to add.</summary>
internal sealed record ArrHoldingSeed(ExternalHolding Holding, List<ExternalHoldingCatalogueId> Ids)
{
    public void AddTo(SnugshelfDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.ExternalHoldings.Add(Holding);
        db.ExternalHoldingCatalogueIds.AddRange(Ids);
    }
}

/// <summary>
/// Rows of the neutral tables in the shape the *arr tests seed and read them (services, targets, holdings with their
/// catalogue ids, pending unmonitor actions, request entry keys).
/// </summary>
internal static class ArrRows
{
    public static ExternalService Service(ArrKind kind, string name, string baseUrl, DateTimeOffset createdAt, string secret = "x") => new()
    {
        AddonId = ArrAddon.AddonId, Kind = ArrKinds.ToKey(kind), Name = name, BaseUrl = baseUrl, SecretEncrypted = secret, CreatedAt = createdAt,
        Points = "request-backend,media-manager",
    };

    public static ExternalServiceTarget Target(
        Guid serviceId, ArrKind kind, string name, int qualityProfileId, string rootFolderPath, DateTimeOffset createdAt, bool is4K = false,
        bool isDefault = false) => new()
    {
        ServiceId = serviceId,
        ContentKind = ExternalContentKinds.ToKey(ArrKinds.ContentOf(kind)),
        Name = name,
        Quality = is4K ? ExternalQuality.Uhd : ExternalQuality.Standard,
        IsDefault = isDefault,
        Settings = new ArrTargetSettings { QualityProfileId = qualityProfileId, RootFolderPath = rootFolderPath }.Write(),
        CreatedAt = createdAt,
    };

    public static ExternalPendingAction Unmonitor(Guid serviceId, ArrUnmonitorKind kind, string payload = "{}") => new()
    {
        ServiceId = serviceId, ActionKind = ArrActionKinds.Of(kind), Payload = payload,
    };

    /// <summary>The holding and its catalogue id rows; <c>tvdb</c> only where given.</summary>
    public static ArrHoldingSeed Holding(
        Guid instanceId, int entryId, DiscoverKind kind, string? tmdbId, string? tvdbId, int qualityProfileId, List<int>? heldSeasons,
        DateTimeOffset syncedAt)
    {
        var holding = new ExternalHolding
        {
            ServiceId = instanceId,
            ExternalEntryKey = ArrKeys.Format(entryId),
            ContentKind = ExternalContentKinds.ToKey(kind.ToContentKind()),
            QualityKey = ArrKeys.Format(qualityProfileId),
            HeldSeasons = heldSeasons,
            SyncedAt = syncedAt,
        };
        List<ExternalHoldingCatalogueId> ids = [];
        if (tmdbId is not null)
            ids.Add(new ExternalHoldingCatalogueId { HoldingId = holding.Id, Provider = TransitionalCatalogue.TmdbProviderId, Key = tmdbId });
        if (tvdbId is not null)
            ids.Add(new ExternalHoldingCatalogueId { HoldingId = holding.Id, Provider = TransitionalCatalogue.TvdbProviderId, Key = tvdbId });
        return new ArrHoldingSeed(holding, ids);
    }

    public static async Task<List<ArrHolding>> HoldingsAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var holdings = await db.ExternalHoldings.AsNoTracking().ToListAsync(cancellationToken);
        var ids = (await db.ExternalHoldingCatalogueIds.AsNoTracking().ToListAsync(cancellationToken)).ToLookup(i => i.HoldingId);
        return
        [
            .. holdings.Select(h => new ArrHolding(
                h.Id, h.ServiceId, int.Parse(h.ExternalEntryKey, System.Globalization.CultureInfo.InvariantCulture),
                ExternalContentKinds.TryParse(h.ContentKind, out var content) ? content.ToDiscoverKind() : throw new InvalidOperationException(h.ContentKind),
                ids[h.Id].SingleOrDefault(i => i.Provider == TransitionalCatalogue.TmdbProviderId)?.Key,
                ids[h.Id].SingleOrDefault(i => i.Provider == TransitionalCatalogue.TvdbProviderId)?.Key,
                int.Parse(h.QualityKey, System.Globalization.CultureInfo.InvariantCulture), h.HeldSeasons, h.SyncedAt)),
        ];
    }

    /// <summary>The *arr entry id a sent request stores as its entry key.</summary>
    public static int? EntryOf(MediaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ArrKeys.TryParse(request.ExternalEntryKey, out var entry) ? entry : null;
    }

    public static string? EntryKey(int? entryId) => entryId is { } id ? ArrKeys.Format(id) : null;
}
