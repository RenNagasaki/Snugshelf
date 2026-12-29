using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// One page of links in user id order; a <c>Link</c> is <c>null</c> when its row cannot be read, <see cref="NextAfterUserId"/>
/// is <c>null</c> on the last page.
/// </summary>
internal sealed record YouTubeLinkPage(IReadOnlyList<(Guid UserId, YouTubeLink? Link)> Links, Guid? NextAfterUserId);

/// <summary>
/// The <c>link</c> rows. Only the OAuth callback creates one; every change here names the link it is meant for and is refused
/// once that link is replaced, gone or in another state. Methods without a bound store open their own transaction.
/// </summary>
internal sealed class YouTubeLinkStore(IAddonStore store, IAddonTransactions transactions, TimeProvider time)
{
    public Task<YouTubeLink?> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        YouTubeRows.ReadAsync<YouTubeLink>(store, AddonStoreTarget.User(userId), YouTubeStoreKeys.Link, cancellationToken);

    public async Task<YouTubeLinkPage> ListAsync(Guid? afterUserId, CancellationToken cancellationToken)
    {
        var page = await store.ListUsersAsync(YouTubeStoreKeys.Link, afterUserId, IAddonStore.MaxPageSize, cancellationToken).ConfigureAwait(false);
        return new YouTubeLinkPage([.. page.Entries.Select(e => (e.Target.UserId!.Value, YouTubeRows.TryParse<YouTubeLink>(e)))], page.NextAfterUserId);
    }

    /// <summary>Stores the own channel read from YouTube (<c>null</c> for an account without one) while the link is active.</summary>
    public Task<YouTubeWrite> RefreshTitleAsync(Guid userId, Guid linkId, YouTubeOwnChannel? own, CancellationToken cancellationToken)
    {
        var now = YouTubeRows.Now(time);
        return ChangeAsync(userId, link => link.Id == linkId && link.IsActive,
            link => link with { ChannelId = own?.ChannelId, Title = own?.Title, TitleRefreshedAt = now }, cancellationToken);
    }

    /// <summary>
    /// Active to <c>needs-relink</c>; a link that already is keeps its first reason and time. Feeds and library use
    /// <see cref="YouTubeAccountService.MarkNeedsRelinkAsync"/>, which also drops the access token.
    /// </summary>
    public Task<YouTubeWrite> MarkNeedsRelinkAsync(Guid userId, Guid linkId, string reason, CancellationToken cancellationToken)
    {
        var now = YouTubeRows.Now(time);
        return ChangeAsync(userId, link => link.Id == linkId && link.IsActive, link => Broken(link, reason, now), cancellationToken);
    }

    /// <summary>Marks the user's active link unless it was made with <paramref name="clientId"/>, the OAuth client now stored.</summary>
    public Task<YouTubeWrite> MarkOtherClientAsync(Guid userId, string? clientId, CancellationToken cancellationToken)
    {
        var now = YouTubeRows.Now(time);
        return ChangeAsync(userId, link => link.IsActive && link.ClientIdAtLink != clientId, link => Broken(link, ClientReason(clientId), now), cancellationToken);
    }

    /// <summary>Clears channel id and title of a link in <c>needs-relink</c> on a store bound to the caller's transaction (retention).</summary>
    public Task<YouTubeWrite> ForgetChannelAsync(IAddonStore bound, Guid userId, Guid linkId, CancellationToken cancellationToken) =>
        ChangeAsync(bound, userId, link => link.Id == linkId && link.State == YouTubeLink.NeedsRelink, link => link with { ChannelId = null, Title = null },
            cancellationToken);

    /// <summary>
    /// Writes the unchanged link, so its row stays locked until the transaction of <paramref name="bound"/> ends: after a read
    /// alone an unlink could commit before the write the read was meant to guard.
    /// </summary>
    public Task<YouTubeWrite> HoldAsync(IAddonStore bound, Guid userId, Guid linkId, CancellationToken cancellationToken) =>
        YouTubeRows.ChangeExactAsync<YouTubeLink>(store, bound, AddonStoreTarget.User(userId), YouTubeStoreKeys.Link,
            link => link?.Id == linkId ? YouTubeChange<YouTubeLink>.Write(link) : YouTubeChange<YouTubeLink>.Refuse, cancellationToken);

    /// <summary>Why a link cannot be used with the stored client: another one, or none (<paramref name="clientId"/> <c>null</c>).</summary>
    public static string ClientReason(string? clientId) => clientId is null ? YouTubeErrors.OAuthNotConfigured : YouTubeErrors.ClientChanged;

    private static YouTubeLink Broken(YouTubeLink link, string reason, DateTimeOffset now) =>
        link with { State = YouTubeLink.NeedsRelink, Reason = reason, NeedsRelinkSince = now };

    private async Task<YouTubeWrite> ChangeAsync(Guid userId, Func<YouTubeLink, bool> isExpected, Func<YouTubeLink, YouTubeLink> change,
        CancellationToken cancellationToken)
    {
        var outcome = YouTubeWrite.Busy;
        await transactions.RunAsync(async (transaction, stop) =>
        {
            outcome = await ChangeAsync(transaction.Store, userId, isExpected, change, stop).ConfigureAwait(false);
            return outcome == YouTubeWrite.Done;
        }, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    private Task<YouTubeWrite> ChangeAsync(IAddonStore bound, Guid userId, Func<YouTubeLink, bool> isExpected, Func<YouTubeLink, YouTubeLink> change,
        CancellationToken cancellationToken) =>
        YouTubeRows.ChangeExactAsync<YouTubeLink>(store, bound, AddonStoreTarget.User(userId), YouTubeStoreKeys.Link, link =>
        {
            if (link is null || !isExpected(link))
                return YouTubeChange<YouTubeLink>.Refuse;
            var changed = change(link);
            return changed == link ? YouTubeChange<YouTubeLink>.Keep : YouTubeChange<YouTubeLink>.Write(changed);
        }, cancellationToken);
}
