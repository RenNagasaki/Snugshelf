using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>
/// No retry of a failed first-party version (work package scope item 7): the <c>addon.update_failed</c> message of a
/// discarded <c>snugshelf.*</c> pending version ends with <c>content digest &lt;hex&gt;</c>, and while such a notice is
/// unacknowledged the bundled package of that digest is held back: the start step does not commit it again, the
/// installed version may load in its place and its successful load keeps the notice.
/// </summary>
public static class FirstPartyUpdateFailures
{
    private const string DigestLabel = " content digest ";

    /// <summary>The <c>addon.update_failed</c> message of a discarded first-party version, ending with its digest.</summary>
    public static string Message(string text, string digest)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(digest);
        var suffix = ";" + DigestLabel + digest;
        var room = AddonNoticeText.MaxLength - suffix.Length;
        return (text.Length <= room ? text : text[..room]) + suffix;
    }

    /// <summary>Whether <paramref name="message"/> names exactly <paramref name="digest"/>.</summary>
    public static bool Names(string message, string digest)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(digest);
        return digest.Length > 0 && message.EndsWith(DigestLabel + digest, StringComparison.Ordinal);
    }

    /// <summary>Whether an unacknowledged <c>addon.update_failed</c> notice of <paramref name="addonId"/> names <paramref name="digest"/>.</summary>
    public static async Task<bool> HoldsBackAsync(SnugshelfDbContext db, string addonId, string digest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var messages = await db.AdminNotices.AsNoTracking()
            .Where(n => n.Code == AddonErrors.UpdateFailed && n.Scope == addonId && n.AcknowledgedAt == null)
            .Select(n => n.Message)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return messages.Any(m => Names(m, digest));
    }
}
