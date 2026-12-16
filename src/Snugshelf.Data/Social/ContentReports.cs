using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;

namespace Snugshelf.Data.Social;

/// <summary>
/// The admin notice of a report (VIEWS.md 8.2): one per reported entry (code <c>content.reported</c>, scope
/// <c>review:&lt;id&gt;</c> or <c>recommendation:&lt;id&gt;</c>), a repeated report counts it up. The message names the
/// reporter and the author with name and id and carries the content cut to <see cref="MaxContentLength"/> characters; it
/// stays when the entry is deleted later.
/// </summary>
internal static class ContentReports
{
    public const int MaxContentLength = 500;

    public static async Task RaiseAsync(IAdminNotices notices, SnugshelfDbContext db, string scope, string entry, Guid reporterId, Guid authorId, string? content,
        CancellationToken cancellationToken)
    {
        var ids = new[] { reporterId, authorId };
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.Name })
            .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken).ConfigureAwait(false);
        var text = string.IsNullOrEmpty(content) ? "(no text)" : content.Length > MaxContentLength ? content[..MaxContentLength] : content;
        var message = $"{Name(names, reporterId)} ({reporterId:D}) reported {entry} by {Name(names, authorId)} ({authorId:D}): {text}";
        await notices.RaiseAsync(AdminNoticeSeverity.Warning, SocialErrors.ContentReported, scope, message, cancellationToken).ConfigureAwait(false);
    }

    private static string Name(Dictionary<Guid, string> names, Guid id) => names.GetValueOrDefault(id) ?? "?";
}
