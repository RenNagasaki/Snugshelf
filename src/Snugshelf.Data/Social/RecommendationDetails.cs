using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Items;
using Snugshelf.Data.Notifications;

namespace Snugshelf.Data.Social;

/// <summary>Detail keys of <c>recommendation</c> entries in the notification list.</summary>
public static class RecommendationDetailKeys
{
    public const string RecommendationId = "recommendationId";
    public const string FromUserId = "fromUserId";
    public const string FromName = "fromName";
    public const string Note = "note";
}

/// <summary>
/// <c>recommendation</c> entries: title = the visible target item, else the title stored at sending; details sender id
/// and current name (the stored one when the sender is gone), the recommendation id and its note while it exists. Never
/// leaves a row out: a gone target item already hides the row through the list's visibility rule.
/// </summary>
public sealed class RecommendationDetails : INotificationDetailSource
{
    public string Kind => NotificationKinds.Recommendation;

    public async Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<UserNotification> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(rows);
        var payloads = rows.ToDictionary(r => r.Id, r => NotificationPayload.Parse(r.PayloadJson));
        var itemIds = rows.Select(r => r.TargetItemId).OfType<Guid>().Distinct().ToList();
        var titles = await db.VisibleItemsFor(viewer).Where(i => itemIds.Contains(i.Id)).Select(i => new { i.Id, i.Title })
            .ToDictionaryAsync(i => i.Id, i => i.Title, cancellationToken).ConfigureAwait(false);
        var recommendationIds = payloads.Values.Select(p => NotificationPayload.Guid(p, RecommendationPayloadKeys.RecommendationId)).OfType<Guid>().Distinct().ToList();
        var notes = await db.Recommendations.AsNoTracking().Where(r => recommendationIds.Contains(r.Id) && r.ToUserId == viewer.UserId)
            .Select(r => new { r.Id, r.Note }).ToDictionaryAsync(r => r.Id, r => r.Note, cancellationToken).ConfigureAwait(false);
        var senderIds = payloads.Values.Select(p => NotificationPayload.Guid(p, RecommendationPayloadKeys.FromUserId)).OfType<Guid>().Distinct().ToList();
        var senders = await db.Users.AsNoTracking().Where(u => senderIds.Contains(u.Id)).Select(u => new { u.Id, u.Name })
            .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken).ConfigureAwait(false);

        var result = new Dictionary<Guid, NotificationDetail>();
        foreach (var row in rows)
        {
            var payload = payloads[row.Id];
            var details = new Dictionary<string, string>(StringComparer.Ordinal);
            if (NotificationPayload.Guid(payload, RecommendationPayloadKeys.FromUserId) is { } fromId)
            {
                details[RecommendationDetailKeys.FromUserId] = fromId.ToString("D");
                var name = senders.TryGetValue(fromId, out var current) ? current : NotificationPayload.String(payload, RecommendationPayloadKeys.FromName);
                if (name is not null)
                    details[RecommendationDetailKeys.FromName] = name;
            }
            if (NotificationPayload.Guid(payload, RecommendationPayloadKeys.RecommendationId) is { } recommendationId)
            {
                details[RecommendationDetailKeys.RecommendationId] = recommendationId.ToString("D");
                if (notes.TryGetValue(recommendationId, out var note) && note is not null)
                    details[RecommendationDetailKeys.Note] = note;
            }
            var title = row.TargetItemId is { } itemId && titles.TryGetValue(itemId, out var itemTitle) ? itemTitle : NotificationPayload.String(payload, RecommendationPayloadKeys.Title);
            result[row.Id] = new NotificationDetail(title, details);
        }
        return result;
    }
}
