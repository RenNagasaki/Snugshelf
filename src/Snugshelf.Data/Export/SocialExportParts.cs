using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;

namespace Snugshelf.Data.Export;

// Data export parts of D155 (D101, scope Full): own rows only, item ids and catalogue ids instead of titles (D96).

/// <summary>Data export <c>reviews</c>: the user's reviews with item id, text and times.</summary>
public sealed class ReviewExportPart : IUserExportPart
{
    public string Key => "reviews";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.ItemReviews.AsNoTracking().Where(r => r.UserId == userId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Select(r => new { r.ItemId, r.Text, r.CreatedAt, r.UpdatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. rows.Select(r => (JsonNode?)new JsonObject
        {
            ["itemId"] = r.ItemId,
            ["text"] = r.Text,
            ["createdAt"] = Time(r.CreatedAt),
            ["updatedAt"] = Time(r.UpdatedAt),
        })]);
    }

    internal static string Time(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    internal static string? Time(DateTimeOffset? value) => value?.ToString("O", CultureInfo.InvariantCulture);

    internal static string Kind(DiscoverKind kind) => kind == DiscoverKind.Movie ? "movie" : "show";
}

/// <summary>Data export <c>recommendations</c>: sent and received, the other user only as id.</summary>
public sealed class RecommendationExportPart : IUserExportPart
{
    public string Key => "recommendations";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.Recommendations.AsNoTracking().Where(r => r.FromUserId == userId || r.ToUserId == userId)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. rows.Select(r => (JsonNode?)new JsonObject
        {
            ["direction"] = r.FromUserId == userId ? "sent" : "received",
            ["otherUserId"] = r.FromUserId == userId ? r.ToUserId : r.FromUserId,
            ["kind"] = ReviewExportPart.Kind(r.Kind),
            ["catalogueId"] = CatalogueId.FromStored(r.CatalogueProvider, r.CatalogueKey).ToString(),
            ["note"] = r.Note,
            ["createdAt"] = ReviewExportPart.Time(r.CreatedAt),
            ["dismissedAt"] = ReviewExportPart.Time(r.DismissedAt),
        })]);
    }
}

/// <summary>Data export <c>blocks</c>: the users this user blocked, the other user only as id, like <c>recommendations</c>.</summary>
public sealed class UserBlockExportPart : IUserExportPart
{
    public string Key => "blocks";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.UserBlocks.AsNoTracking().Where(b => b.BlockerUserId == userId).OrderBy(b => b.CreatedAt).ThenBy(b => b.Id)
            .Select(b => new { b.BlockedUserId, b.CreatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new JsonArray([.. rows.Select(r => (JsonNode?)new JsonObject
        {
            ["otherUserId"] = r.BlockedUserId,
            ["createdAt"] = ReviewExportPart.Time(r.CreatedAt),
        })]);
    }
}

/// <summary>
/// Data export <c>notifications</c>: the switches and every entry that is not a tombstone, kinds as stored (also those of an
/// addon not registered now, D168 (9)).
/// </summary>
public sealed class NotificationExportPart : IUserExportPart
{
    public string Key => "notifications";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var prefs = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.NotificationPrefs)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.UserNotifications.AsNoTracking().Where(n => n.UserId == userId && n.DeletedAt == null)
            .OrderBy(n => n.CreatedAt).ThenBy(n => n.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["off"] = new JsonArray([.. NotificationPrefsJson.Off(prefs).Order(StringComparer.Ordinal).Select(k => (JsonNode?)k)]),
            ["entries"] = new JsonArray([.. rows.Select(n => (JsonNode?)new JsonObject
            {
                ["kind"] = n.Kind,
                ["targetItemId"] = n.TargetItemId,
                ["targetKind"] = n.TargetKind is { } kind ? ReviewExportPart.Kind(kind) : null,
                ["targetCatalogueId"] = CatalogueId.FromStoredOrNull(n.TargetCatalogueProvider, n.TargetCatalogueKey)?.ToString(),
                ["payload"] = JsonNode.Parse(n.PayloadJson),
                ["createdAt"] = ReviewExportPart.Time(n.CreatedAt),
                ["readAt"] = ReviewExportPart.Time(n.ReadAt),
            })]),
        };
    }
}

/// <summary>Data export <c>collections</c>: the user's personal collections with their manual members or saved filter.</summary>
public sealed class CollectionExportPart : IUserExportPart
{
    public string Key => "collections";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var collections = await db.Collections.AsNoTracking().Where(c => c.OwnerUserId == userId && c.Kind != CollectionKind.Provider)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = collections.Select(c => c.Id).ToList();
        var members = (await db.ItemCollections.AsNoTracking().Where(m => ids.Contains(m.CollectionId))
            .Select(m => new { m.CollectionId, m.ItemId, m.Position }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(m => m.CollectionId);
        return new JsonArray([.. collections.Select(c => (JsonNode?)new JsonObject
        {
            ["name"] = c.Name,
            ["kind"] = c.Kind == CollectionKind.Smart ? "smart" : "manual",
            ["libraryId"] = c.LibraryId,
            ["filter"] = c.FilterJson is null ? null : JsonNode.Parse(c.FilterJson),
            ["createdAt"] = ReviewExportPart.Time(c.CreatedAt),
            ["itemIds"] = new JsonArray([.. members[c.Id].OrderBy(m => m.Position).ThenBy(m => m.ItemId).Select(m => (JsonNode?)m.ItemId)]),
        })]);
    }
}

/// <summary>
/// Data export <c>youTube</c> (D164): <c>link</c> (state, reason, own channel id and title, link time; never the token;
/// <c>null</c> without a link), <c>mutes</c> (channels whose bell is off) and <c>states</c> (watched state and position per
/// video). Seen video ids are deduplication data of the notifications and stay out.
/// </summary>
public sealed class YouTubeExportPart : IUserExportPart
{
    public string Key => "youTube";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var link = await db.YouTubeAccountLinks.AsNoTracking().Where(l => l.UserId == userId)
            .Select(l => new { l.State, l.RelinkReason, l.GoogleChannelId, l.Title, l.LinkedAt, l.NeedsRelinkSince })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var mutes = await db.YouTubeChannelMutes.AsNoTracking().Where(m => m.UserId == userId).OrderBy(m => m.ChannelId)
            .Select(m => new { m.ChannelId, m.CreatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var states = await db.FeedEntryStates.AsNoTracking()
            .Where(s => s.UserId == userId && s.SourceKind == TransitionalFeeds.YouTubeSourceKind).OrderBy(s => s.ExternalId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["link"] = link is null ? null : new JsonObject
            {
                ["state"] = link.State,
                ["reason"] = link.RelinkReason,
                ["channelId"] = link.GoogleChannelId,
                ["title"] = link.Title,
                ["linkedAt"] = ReviewExportPart.Time(link.LinkedAt),
                ["needsRelinkSince"] = ReviewExportPart.Time(link.NeedsRelinkSince),
            },
            ["mutes"] = new JsonArray([.. mutes.Select(m => (JsonNode?)new JsonObject
            {
                ["channelId"] = m.ChannelId,
                ["createdAt"] = ReviewExportPart.Time(m.CreatedAt),
            })]),
            ["states"] = new JsonArray([.. states.Select(s => (JsonNode?)new JsonObject
            {
                ["videoId"] = s.ExternalId,
                ["watchedAt"] = ReviewExportPart.Time(s.WatchedAt),
                ["positionSeconds"] = s.PositionSeconds,
                ["updatedAt"] = ReviewExportPart.Time(s.UpdatedAt),
            })]),
        };
    }
}

/// <summary>Data export <c>avatar</c>: whether the user has an avatar and its file name (the file itself is not part of the export).</summary>
public sealed class AvatarExportPart : IUserExportPart
{
    public string Key => "avatar";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var file = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.AvatarFile)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["file"] = file };
    }
}
