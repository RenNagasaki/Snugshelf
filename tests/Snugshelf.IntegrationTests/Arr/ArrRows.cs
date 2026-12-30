using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>A stored *arr holding: entry id, kind, TMDB and TVDB ids and quality profile as numbers.</summary>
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
/// catalogue ids, pending unmonitor actions, request entry keys). The stored values are literals, so a changed format shows.
/// </summary>
internal static partial class ArrRows
{
    public const string Points = "request-backend,media-manager";

    public const string UnmonitorMovie = "unmonitor-movie";

    public const string UnmonitorEpisode = "unmonitor-episode";

    public const string UnmonitorSeason = "unmonitor-season";

    public const string UnmonitorSeries = "unmonitor-series";

    private const string Tmdb = "tmdb";

    private const string Tvdb = "tvdb";

    public static ExternalService Service(ArrApp app, string name, string baseUrl, DateTimeOffset createdAt, string secret = "x") => new()
    {
        AddonId = ArrSeam.AddonId, Kind = app.KindKey(), Name = name, BaseUrl = baseUrl, SecretEncrypted = secret, CreatedAt = createdAt,
        Points = Points,
    };

    public static ExternalServiceTarget Target(
        Guid serviceId, ArrApp app, string name, int qualityProfileId, string rootFolderPath, DateTimeOffset createdAt, bool is4K = false,
        bool isDefault = false) => new()
    {
        ServiceId = serviceId,
        ContentKind = app.ContentKind(),
        Name = name,
        Quality = is4K ? "uhd" : "standard",
        IsDefault = isDefault,
        Settings = TargetSettings(qualityProfileId, rootFolderPath),
        CreatedAt = createdAt,
    };

    /// <summary>The stored <c>ExternalServiceTarget.Settings</c> with every optional value at its default.</summary>
    public static string TargetSettings(int qualityProfileId, string rootFolderPath) =>
        $$"""{"qualityProfileId":{{qualityProfileId}},"rootFolderPath":{{JsonSerializer.Serialize(rootFolderPath)}},"tags":[],"animeTags":[],"searchOnAdd":true,"tagRequestsWithUser":false}""";

    /// <summary>The stored <c>ExternalService.Settings</c> of an instance.</summary>
    public static string ServiceSettings(bool removeEntryAfterDelete, params ArrMapping[] mappings) => new JsonObject
    {
        ["pathMappings"] = new JsonArray([.. mappings.Select(m => (JsonNode)new JsonObject { ["from"] = m.From, ["to"] = m.To })]),
        ["removeEntryAfterDelete"] = removeEntryAfterDelete,
    }.ToJsonString();

    /// <summary><paramref name="settings"/> of a stored service with <c>removeEntryAfterDelete</c> on.</summary>
    public static string WithRemoveEntry(string settings)
    {
        var json = JsonNode.Parse(settings)!.AsObject();
        json["removeEntryAfterDelete"] = true;
        return json.ToJsonString();
    }

    /// <summary>An API key as the host stores it in <c>ExternalService.SecretEncrypted</c>.</summary>
    public static string ProtectApiKey(IServiceProvider services, string apiKey) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector(ServiceSecretProtection.Purpose).Protect(apiKey);

    public static ExternalPendingAction Unmonitor(Guid serviceId, string actionKind, string payload = "{}") => new()
    {
        ServiceId = serviceId, ActionKind = actionKind, Payload = payload,
    };

    /// <summary>The holding and its catalogue id rows; <c>tvdb</c> only where given.</summary>
    public static ArrHoldingSeed Holding(
        Guid instanceId, int entryId, DiscoverKind kind, string? tmdbId, string? tvdbId, int qualityProfileId, List<int>? heldSeasons,
        DateTimeOffset syncedAt)
    {
        var holding = new ExternalHolding
        {
            ServiceId = instanceId,
            ExternalEntryKey = Number(entryId),
            ContentKind = kind == DiscoverKind.Movie ? "movie" : "series",
            QualityKey = Number(qualityProfileId),
            HeldSeasons = heldSeasons,
            SyncedAt = syncedAt,
        };
        List<ExternalHoldingCatalogueId> ids = [];
        if (tmdbId is not null)
            ids.Add(new ExternalHoldingCatalogueId { HoldingId = holding.Id, Provider = Tmdb, Key = tmdbId });
        if (tvdbId is not null)
            ids.Add(new ExternalHoldingCatalogueId { HoldingId = holding.Id, Provider = Tvdb, Key = tvdbId });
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
                h.Id, h.ServiceId, int.Parse(h.ExternalEntryKey, CultureInfo.InvariantCulture),
                h.ContentKind switch { "movie" => DiscoverKind.Movie, "series" => DiscoverKind.Show, _ => throw new InvalidOperationException(h.ContentKind) },
                ids[h.Id].SingleOrDefault(i => i.Provider == Tmdb)?.Key,
                ids[h.Id].SingleOrDefault(i => i.Provider == Tvdb)?.Key,
                int.Parse(h.QualityKey, CultureInfo.InvariantCulture), h.HeldSeasons, h.SyncedAt)),
        ];
    }

    /// <summary>The *arr entry id a sent request stores as its entry key.</summary>
    public static int? EntryOf(MediaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return int.TryParse(request.ExternalEntryKey, NumberStyles.None, CultureInfo.InvariantCulture, out var entry) ? entry : null;
    }

    public static string? EntryKey(int? entryId) => entryId is { } id ? Number(id) : null;

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
