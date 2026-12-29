using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Data.Addons;
using Snugshelf.Data.YouTube;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Jobs;

namespace Snugshelf.Server.Addons.FirstPartyData;

/// <summary>
/// The data of the YouTube code built into earlier images, for the addon <c>snugshelf.youtube</c> in the layout of
/// <see cref="YouTubeStoreLayout"/>: account links with mutes and seen ids, the OAuth client, the notifications and their
/// switch under the new kind. Queued feed jobs end <c>Interrupted</c>. The old rows stay for a rollback of the image
/// (<see cref="YouTubeOldRows"/>), except the notifications, which are renamed. Logs counts only.
/// </summary>
public sealed partial class YouTubeDataCopy(
    AddonStoreService store,
    AddonSecretStore secrets,
    IDataProtectionProvider protection,
    TimeProvider time,
    ILogger<YouTubeDataCopy> logger) : IFirstPartyDataCopy
{
    public const string OldTokenPurpose = "youtube-account";

    public const string OldClientSecretPurpose = "youtube-oauth";

    public const string OldJobKind = "youtube-feeds";

    public const string NewNotificationKind = YouTubeStoreLayout.AddonId + ":video";

    public const string TokenUnreadable = "youtube.token_unreadable";

    private const int LinksPerBatch = 100;

    public string AddonId => YouTubeStoreLayout.AddonId;

    public int LayoutVersion => YouTubeStoreLayout.Version;

    private sealed class Counts
    {
        public int Links { get; set; }

        public int Unreadable { get; set; }

        public int Mutes { get; set; }

        public int Seen { get; set; }

        public int Dropped { get; set; }
    }

    public async Task CopyAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        var cipher = AddonSecrets.Cipher(protection, AddonId);
        await CopyClientAsync(db, cipher, cancellationToken).ConfigureAwait(false);
        var counts = new Counts();
        await CopyLinksAsync(db, cipher, now, counts, cancellationToken).ConfigureAwait(false);
        var notifications = await RenameNotificationsAsync(db, cancellationToken).ConfigureAwait(false);
        var switches = await CopySwitchesAsync(db, cancellationToken).ConfigureAwait(false);
        var jobs = await db.Jobs.Where(j => j.Kind == OldJobKind && j.State == JobState.Queued)
            .ExecuteUpdateAsync(u => u
                .SetProperty(j => j.State, JobState.Interrupted)
                .SetProperty(j => j.Error, JobErrors.Restarted)
                .SetProperty(j => j.FinishedAt, now), cancellationToken).ConfigureAwait(false);
        if (counts.Dropped > 0)
            LogDropped(logger, counts.Dropped);
        if (counts.Unreadable > 0)
            LogTokensUnreadable(logger, counts.Unreadable);
        LogCopied(logger, counts.Links, counts.Mutes, counts.Seen, notifications, switches, jobs);
    }

    private async Task CopyClientAsync(SnugshelfDbContext db, AddonSecretCipher cipher, CancellationToken cancellationToken)
    {
        var old = await db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId)
            .Select(s => new { s.YouTubeOAuthClientId, s.YouTubeOAuthClientSecretEncrypted }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (old?.YouTubeOAuthClientId is { } clientId)
        {
            await WriteAsync(db, AddonStoreScope.Global, YouTubeStoreLayout.OAuthClientKey, YouTubeStoreLayout.Serialize(new YouTubeStoredOAuthClient(clientId)),
                cancellationToken).ConfigureAwait(false);
        }
        if (old?.YouTubeOAuthClientSecretEncrypted is not { } encrypted)
            return;
        if (Decrypt(OldClientSecretPurpose, encrypted) is { } secret)
            await secrets.SetAsync(db, AddonId, YouTubeStoreLayout.OAuthClientSecret, secret, cipher, cancellationToken).ConfigureAwait(false);
        else
            LogClientSecretUnreadable(logger);
    }

    private async Task CopyLinksAsync(SnugshelfDbContext db, AddonSecretCipher cipher, DateTimeOffset now, Counts counts, CancellationToken cancellationToken)
    {
        var after = Guid.Empty;
        while (true)
        {
            var links = await db.YouTubeAccountLinks.AsNoTracking().Where(l => l.Id.CompareTo(after) > 0).OrderBy(l => l.Id).Take(LinksPerBatch)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (links.Count == 0)
                return;
            foreach (var link in links)
                await CopyLinkAsync(db, link, cipher, now, counts, cancellationToken).ConfigureAwait(false);
            after = links[^1].Id;
        }
    }

    private async Task CopyLinkAsync(SnugshelfDbContext db, YouTubeAccountLink link, AddonSecretCipher cipher, DateTimeOffset now, Counts counts,
        CancellationToken cancellationToken)
    {
        var user = AddonStoreScope.User(link.UserId);
        var token = Decrypt(OldTokenPurpose, link.RefreshTokenEncrypted);
        var stored = new YouTubeStoredLink(link.Id, link.GoogleChannelId, link.Title, link.TitleRefreshedAt, link.FeedBaselineAt, link.ClientIdAtLink, link.State,
            link.RelinkReason, link.LinkedAt, link.NeedsRelinkSince);
        if (token is null)
        {
            // An older needs-relink keeps its start, the 30 days of its mutes and title count from there.
            stored = stored with { State = YouTubeAccountLink.NeedsRelink, Reason = TokenUnreadable, NeedsRelinkSince = link.NeedsRelinkSince ?? now };
            counts.Unreadable++;
        }
        else
        {
            await secrets.SetForUserAsync(db, AddonId, link.UserId, YouTubeStoreLayout.RefreshTokenSecret, token, cipher, cancellationToken).ConfigureAwait(false);
        }
        await WriteAsync(db, user, YouTubeStoreLayout.LinkKey, YouTubeStoreLayout.Serialize(stored), cancellationToken).ConfigureAwait(false);
        counts.Links++;

        var mutes = await db.YouTubeChannelMutes.AsNoTracking().Where(m => m.UserId == link.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (mutes.Count > 0)
            counts.Mutes += await WriteMapAsync(db, user, YouTubeStoreLayout.MutesKey, YouTubeStoreLayout.Mutes(mutes), counts, cancellationToken).ConfigureAwait(false);

        var cutoff = now - YouTubeStoreLayout.SeenMaxAge;
        var seen = await db.YouTubeSeenVideos.AsNoTracking().Where(v => v.UserId == link.UserId && v.SeenAt >= cutoff).ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var part in seen.GroupBy(v => YouTubeStoreLayout.SeenKey(v.ChannelId), StringComparer.Ordinal))
            counts.Seen += await WriteMapAsync(db, user, part.Key, YouTubeStoreLayout.Seen(part), counts, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> WriteMapAsync(SnugshelfDbContext db, AddonStoreScope user, string key, YouTubeStoredMap map, Counts counts,
        CancellationToken cancellationToken)
    {
        await WriteAsync(db, user, key, map.Json, cancellationToken).ConfigureAwait(false);
        counts.Dropped += map.Dropped;
        return map.Kept;
    }

    private static async Task<int> RenameNotificationsAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        await db.UserNotifications.Where(o => o.Kind == YouTubeOldRows.OldNotificationKind
                && db.UserNotifications.Any(n => n.UserId == o.UserId && n.Kind == NewNotificationKind && n.DedupeKey == o.DedupeKey))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return await db.UserNotifications.Where(n => n.Kind == YouTubeOldRows.OldNotificationKind)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.Kind, NewNotificationKind), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> CopySwitchesAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var users = await db.Users.Where(u => u.NotificationPrefs != null && u.NotificationPrefs.Contains(YouTubeOldRows.OldNotificationKind))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var changed = 0;
        foreach (var user in users)
        {
            var off = NotificationPrefsJson.Stored(user.NotificationPrefs);
            if (!off.Contains(YouTubeOldRows.OldNotificationKind) || off.Contains(NewNotificationKind))
                continue;
            user.NotificationPrefs = NotificationPrefsJson.Serialize([.. off, NewNotificationKind]);
            changed++;
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return changed;
    }

    /// <summary>The addon's total limit does not apply: the copy must not fail on data the server already holds.</summary>
    private async Task WriteAsync(SnugshelfDbContext db, AddonStoreScope scope, string key, string json, CancellationToken cancellationToken)
    {
        var result = await store.SetAsync(db, AddonId, scope, key, json, null, long.MaxValue, cancellationToken).ConfigureAwait(false);
        if (result.Code is { } code)
            throw new InvalidOperationException($"The store row {key} could not be written: {code}.");
    }

    private string? Decrypt(string purpose, string encrypted)
    {
        try
        {
            return protection.CreateProtector(purpose).Unprotect(encrypted);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "YouTube data copied into the addon store: {Links} links, {Mutes} mutes, {Seen} seen videos; "
        + "{Notifications} notifications renamed, {Switches} switches added, {Jobs} queued jobs ended")]
    private static partial void LogCopied(ILogger logger, int links, int mutes, int seen, int notifications, int switches, int jobs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} YouTube links need a new consent, their token cannot be decrypted")]
    private static partial void LogTokensUnreadable(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored client secret of YouTube cannot be decrypted, the OAuth client counts as not configured")]
    private static partial void LogClientSecretUnreadable(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} of the oldest YouTube mutes and seen videos were left out, their store rows would be too large")]
    private static partial void LogDropped(ILogger logger, int count);
}
