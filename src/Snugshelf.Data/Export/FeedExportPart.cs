using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Export;

/// <summary>
/// Data export <c>feeds</c> (D167 (8), work package addon import and feed sources, decision 15): <c>follows</c> (library id,
/// owning addon id, the source's external id and title, follow time) and <c>states</c> (watched state and position per
/// entry) of every source kind except <see cref="TransitionalFeeds.YouTubeSourceKind"/>, whose states the part
/// <c>youTube</c> keeps (D164). Rows of addons not loaded now are exported as stored.
/// </summary>
public sealed class FeedExportPart : IUserExportPart
{
    public string Key => "feeds";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var follows = await (from f in db.FeedFollows.AsNoTracking()
                             join s in db.FeedSources.AsNoTracking() on f.FeedSourceId equals s.Id
                             where f.UserId == userId
                             orderby f.CreatedAt, f.Id
                             select new { f.LibraryId, s.AddonId, s.ExternalId, s.Title, f.CreatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var states = await db.FeedEntryStates.AsNoTracking()
            .Where(s => s.UserId == userId && s.SourceKind != TransitionalFeeds.YouTubeSourceKind)
            .Select(s => new { s.SourceKind, s.ExternalId, s.WatchedAt, s.PositionSeconds, s.UpdatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["follows"] = new JsonArray([.. follows.Select(f => (JsonNode?)new JsonObject
            {
                ["libraryId"] = f.LibraryId,
                ["addonId"] = f.AddonId,
                ["externalId"] = f.ExternalId,
                ["title"] = f.Title,
                ["createdAt"] = ReviewExportPart.Time(f.CreatedAt),
            })]),
            // Sorted here: provider collations order text differently, the export must not.
            ["states"] = new JsonArray([.. states.OrderBy(s => s.SourceKind, StringComparer.Ordinal).ThenBy(s => s.ExternalId, StringComparer.Ordinal)
                .Select(s => (JsonNode?)new JsonObject
                {
                    ["sourceKind"] = s.SourceKind,
                    ["externalId"] = s.ExternalId,
                    ["watchedAt"] = ReviewExportPart.Time(s.WatchedAt),
                    ["positionSeconds"] = s.PositionSeconds,
                    ["updatedAt"] = ReviewExportPart.Time(s.UpdatedAt),
                })]),
        };
    }
}

public static class FeedExportServices
{
    /// <summary>The export part <c>feeds</c> (<see cref="FeedExportPart"/>).</summary>
    public static IServiceCollection AddSnugshelfFeedExport(this IServiceCollection services)
    {
        services.AddSingleton<IUserExportPart, FeedExportPart>();
        return services;
    }
}
