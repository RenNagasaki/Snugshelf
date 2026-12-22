using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Data.Notifications;

namespace Snugshelf.Integrations.Feeds.Fetch;

/// <summary>
/// <c>feed-entry</c> in the notification box (decision 8 of plan <c>m8-ext-import-feeds</c>): title = entry title, details
/// <see cref="EntryId"/>, <see cref="SourceTitle"/> and, when the entry has one, <see cref="ThumbUrl"/>. A row whose entry is
/// gone or unavailable is left out (hidden).
/// </summary>
public sealed class FeedEntryDetails : INotificationDetailSource
{
    public const string EntryId = "entryId";
    public const string SourceTitle = "sourceTitle";
    public const string ThumbUrl = "thumbUrl";

    public string Kind => NotificationKinds.FeedEntry;

    public async Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<UserNotification> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rows);
        var payloads = rows.Select(r => (r.Id, Entry: Payload(r.PayloadJson))).Where(p => p.Entry is not null).ToList();
        var ids = payloads.Select(p => p.Entry!.Value).Distinct().ToList();
        Dictionary<Guid, EntryRow> entries = ids.Count == 0
            ? []
            : await db.FeedEntries.AsNoTracking().Where(e => ids.Contains(e.Id) && e.UnavailableAt == null)
                .Join(db.FeedSources, e => e.FeedSourceId, s => s.Id, (e, s) => new EntryRow(e.Id, e.Title, e.ThumbnailUrl, s.Title))
                .ToDictionaryAsync(e => e.Id, cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<Guid, NotificationDetail>();
        foreach (var (rowId, entryId) in payloads)
        {
            if (!entries.TryGetValue(entryId!.Value, out var entry))
                continue;
            var details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [EntryId] = entry.Id.ToString("D"),
                [SourceTitle] = entry.Source,
            };
            if (entry.ThumbnailUrl is not null)
                details[ThumbUrl] = entry.ThumbnailUrl;
            result[rowId] = new NotificationDetail(entry.Title, details);
        }
        return result;
    }

    private sealed record EntryRow(Guid Id, string Title, string? ThumbnailUrl, string Source);

    private static Guid? Payload(string payload)
    {
        try
        {
            return JsonNode.Parse(payload)?[FeedFetchJob.PayloadEntryId] is JsonValue value && value.TryGetValue<string>(out var text)
                && Guid.TryParseExact(text, "D", out var id) ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
