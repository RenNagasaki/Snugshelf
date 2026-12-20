using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Items;

namespace Snugshelf.Data.Notifications;

/// <summary>
/// What the list shows of one entry beyond its row: the main title and string details per kind, and the ready line in
/// the request language when the kind's source writes it itself (addon kinds); <c>null</c> = the host formats the line.
/// </summary>
public sealed record NotificationDetail(string? Title, IReadOnlyDictionary<string, string> Details, string? Text = null);

/// <summary>
/// Resolves the display of one notification kind at read time (D155: the row keeps ids only). Register one per kind
/// through DI. A row the source leaves out of its answer is dropped from the list (its target is gone); a kind without
/// a source is listed with the string values of its payload and no title.
/// </summary>
public interface INotificationDetailSource
{
    string Kind { get; }

    /// <summary>Only rows of <see cref="Kind"/>, already filtered by the viewer's visibility.</summary>
    Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<UserNotification> rows,
        CancellationToken cancellationToken);
}

/// <summary>
/// The display of kinds registered at run time (addon kinds, D168), asked by kind with the request language. Rows come
/// already filtered by the viewer's visibility; a row left out of the answer is dropped from the list like with
/// <see cref="INotificationDetailSource"/>.
/// </summary>
public interface INotificationKindDetails
{
    bool Handles(string kind);

    Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(string kind, ItemViewer viewer, string language, IReadOnlyList<UserNotification> rows,
        CancellationToken cancellationToken);
}

/// <summary>
/// The localized line of one entry (VIEWS.md 9.2 <c>labels.text</c>, the raw list's <c>text</c>): <paramref name="sourceText"/>
/// when the kind's source wrote one, else the host's text per kind.
/// </summary>
public interface INotificationLines
{
    string Line(string kind, string? title, IReadOnlyDictionary<string, string> details, string? sourceText, string language);
}

/// <summary>Payload keys of the kinds this module creates.</summary>
public static class NotificationPayloadKeys
{
    public const string RequestId = "requestId";
    public const string Is4K = "is4K";
    public const string TmdbId = "tmdbId";
    public const string Season = "season";
    public const string Episode = "episode";
    public const string AirDate = "airDate";
}

/// <summary>Detail keys the list answers with (strings; numbers in invariant form, dates as <c>yyyy-MM-dd</c>).</summary>
public static class NotificationDetailKeys
{
    public const string Quality = "quality";
    public const string ShowId = "showId";
    public const string Season = "season";
    public const string Episode = "episode";
    public const string EpisodeTitle = "episodeTitle";
    public const string AirDate = "airDate";
}

internal static class NotificationPayload
{
    public static JsonObject Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string? String(JsonObject payload, string key) =>
        payload[key] is JsonValue value ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        } : null;

    public static Guid? Guid(JsonObject payload, string key) =>
        String(payload, key) is { } text && System.Guid.TryParse(text, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>Every string, number or boolean of the payload (kinds without a source).</summary>
    public static IReadOnlyDictionary<string, string> Strings(JsonObject payload)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, _) in payload)
        {
            if (String(payload, key) is { } value)
                result[key] = value;
        }
        return result;
    }
}

/// <summary><c>request-available</c>: the title of the request, else of the target item; quality <c>4k</c> or <c>standard</c>.</summary>
public sealed class RequestAvailableDetails : INotificationDetailSource
{
    public string Kind => NotificationKinds.RequestAvailable;

    public async Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<UserNotification> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(rows);
        var payloads = rows.ToDictionary(r => r.Id, r => NotificationPayload.Parse(r.PayloadJson));
        var requestIds = payloads.Values.Select(p => NotificationPayload.Guid(p, NotificationPayloadKeys.RequestId)).OfType<Guid>().Distinct().ToList();
        var requests = await db.MediaRequests.AsNoTracking().Where(r => requestIds.Contains(r.Id)).Select(r => new { r.Id, r.Title })
            .ToDictionaryAsync(r => r.Id, r => r.Title, cancellationToken).ConfigureAwait(false);
        var itemIds = rows.Select(r => r.TargetItemId).OfType<Guid>().Distinct().ToList();
        var items = db.VisibleItemsFor(viewer);
        var itemTitles = await items.Where(i => itemIds.Contains(i.Id)).Select(i => new { i.Id, i.Title })
            .ToDictionaryAsync(i => i.Id, i => i.Title, cancellationToken).ConfigureAwait(false);

        var result = new Dictionary<Guid, NotificationDetail>();
        foreach (var row in rows)
        {
            var payload = payloads[row.Id];
            var title = NotificationPayload.Guid(payload, NotificationPayloadKeys.RequestId) is { } requestId && requests.TryGetValue(requestId, out var t) ? t
                : row.TargetItemId is { } itemId && itemTitles.TryGetValue(itemId, out var it) ? it
                : null;
            var is4K = NotificationPayload.String(payload, NotificationPayloadKeys.Is4K) == "true";
            result[row.Id] = new NotificationDetail(title, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [NotificationDetailKeys.Quality] = is4K ? "4k" : "standard",
            });
        }
        return result;
    }
}

/// <summary><c>episode-on-shelf</c>: the episode item is the target; title = show, details show id, season, episode, episode title.</summary>
public sealed class EpisodeOnShelfDetails : INotificationDetailSource
{
    public string Kind => NotificationKinds.EpisodeOnShelf;

    public async Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<UserNotification> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(rows);
        var episodeIds = rows.Select(r => r.TargetItemId).OfType<Guid>().Distinct().ToList();
        var items = db.VisibleItemsFor(viewer);
        var episodes = await items.Where(i => episodeIds.Contains(i.Id))
            .Select(i => new { i.Id, i.ParentId, i.Title, i.IndexNumber, i.ParentIndexNumber })
            .ToDictionaryAsync(i => i.Id, cancellationToken).ConfigureAwait(false);
        var seasonIds = episodes.Values.Select(e => e.ParentId).OfType<Guid>().Distinct().ToList();
        var seasons = await items.Where(i => seasonIds.Contains(i.Id)).Select(i => new { i.Id, i.ParentId, i.IndexNumber })
            .ToDictionaryAsync(i => i.Id, cancellationToken).ConfigureAwait(false);
        var showIds = seasons.Values.Select(s => s.ParentId).OfType<Guid>().Distinct().ToList();
        var shows = await items.Where(i => showIds.Contains(i.Id)).Select(i => new { i.Id, i.Title })
            .ToDictionaryAsync(i => i.Id, i => i.Title, cancellationToken).ConfigureAwait(false);

        var result = new Dictionary<Guid, NotificationDetail>();
        foreach (var row in rows)
        {
            if (row.TargetItemId is not { } episodeId || !episodes.TryGetValue(episodeId, out var episode))
                continue;
            var details = new Dictionary<string, string>(StringComparer.Ordinal) { [NotificationDetailKeys.EpisodeTitle] = episode.Title };
            string? title = null;
            int? seasonNumber = episode.ParentIndexNumber;
            if (episode.ParentId is { } seasonId && seasons.TryGetValue(seasonId, out var season))
            {
                seasonNumber ??= season.IndexNumber;
                if (season.ParentId is { } showId && shows.TryGetValue(showId, out var showTitle))
                {
                    title = showTitle;
                    details[NotificationDetailKeys.ShowId] = showId.ToString("D");
                }
            }
            if (seasonNumber is { } s)
                details[NotificationDetailKeys.Season] = s.ToString(CultureInfo.InvariantCulture);
            if (episode.IndexNumber is { } e)
                details[NotificationDetailKeys.Episode] = e.ToString(CultureInfo.InvariantCulture);
            result[row.Id] = new NotificationDetail(title, details);
        }
        return result;
    }
}

/// <summary>
/// <c>episode-aired</c>: title from the local show (target item), else from the user's wish of that TMDB id; details
/// season, episode, air date from the payload, show id when the target is a local show.
/// </summary>
public sealed class EpisodeAiredDetails : INotificationDetailSource
{
    public string Kind => NotificationKinds.EpisodeAired;

    public async Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<UserNotification> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(rows);
        var showIds = rows.Select(r => r.TargetItemId).OfType<Guid>().Distinct().ToList();
        var items = db.VisibleItemsFor(viewer);
        var shows = await items.Where(i => showIds.Contains(i.Id)).Select(i => new { i.Id, i.Title })
            .ToDictionaryAsync(i => i.Id, i => i.Title, cancellationToken).ConfigureAwait(false);
        var targetKeys = rows.Where(r => r.TargetItemId is null).Select(r => r.TargetCatalogueKey).OfType<string>().Distinct().ToList();
        var wishes = await db.WatchlistWishes.AsNoTracking()
            .Where(w => w.UserId == viewer.UserId && w.Kind == DiscoverKind.Show && targetKeys.Contains(w.CatalogueKey))
            .Select(w => new { w.CatalogueProvider, w.CatalogueKey, w.Title }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var wishTitles = wishes.GroupBy(w => CatalogueId.FromStored(w.CatalogueProvider, w.CatalogueKey)).ToDictionary(g => g.Key, g => g.First().Title);

        var result = new Dictionary<Guid, NotificationDetail>();
        foreach (var row in rows)
        {
            var payload = NotificationPayload.Parse(row.PayloadJson);
            var details = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (from, to) in new[]
                     {
                         (NotificationPayloadKeys.Season, NotificationDetailKeys.Season), (NotificationPayloadKeys.Episode, NotificationDetailKeys.Episode),
                         (NotificationPayloadKeys.AirDate, NotificationDetailKeys.AirDate),
                     })
            {
                if (NotificationPayload.String(payload, from) is { } value)
                    details[to] = value;
            }
            string? title = null;
            if (row.TargetItemId is { } showId && shows.TryGetValue(showId, out var showTitle))
            {
                title = showTitle;
                details[NotificationDetailKeys.ShowId] = showId.ToString("D");
            }
            else if (CatalogueId.FromStoredOrNull(row.TargetCatalogueProvider, row.TargetCatalogueKey) is { } target && wishTitles.TryGetValue(target, out var wishTitle))
            {
                title = wishTitle;
            }
            result[row.Id] = new NotificationDetail(title, details);
        }
        return result;
    }
}
