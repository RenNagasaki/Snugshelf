using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// The caller's link as <c>getYouTubeAccount</c> shows it: <see cref="LinkAvailable"/> = an OAuth client is stored;
/// <see cref="State"/> <c>none</c>, <c>active</c> or <c>needs-relink</c> with its <see cref="Reason"/>; the own channel title.
/// </summary>
internal sealed record YouTubeAccountView(bool LinkAvailable, string State, string? Reason, string? ChannelTitle, DateTimeOffset? LinkedAt);

/// <summary><c>startYouTubeAccountLink</c>: the Google consent URL the client opens.</summary>
internal sealed record YouTubeLinkStart(string Url);

/// <summary>
/// The YouTube account link per user (D164 (2)): consent with <c>access_type=offline</c>, <c>prompt=consent</c>, PKCE and
/// a server-side <c>state</c> (memory, <see cref="Lifetime"/>, one per user); the refresh token as a user secret, access tokens
/// only in <see cref="YouTubeTokenCache"/>. Link, relink and unlink hold <see cref="YouTubeAccountLock"/>, else
/// <see cref="YouTubeErrors.Busy"/>, and write their audit entry in the same transaction. A refresh answered with
/// <c>invalid_grant</c>, <c>invalid_client</c> or <c>unauthorized_client</c>, an unreadable or missing token, a missing or
/// another OAuth client mark the link <c>needs-relink</c> with its reason; network failures keep it active.
/// </summary>
internal sealed partial class YouTubeAccountService(
    YouTubeLinkStore links,
    IAddonStore store,
    IAddonSecrets secrets,
    IAddonTransactions transactions,
    YouTubeApi api,
    YouTubeSettingsService settings,
    YouTubeTokenCache tokens,
    YouTubeAccountLock accountLock,
    YouTubeFeedStart feeds,
    TimeProvider time,
    ILogger<YouTubeAccountService> logger)
{
    public const string StateNone = "none";

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private const int MaxAccessAttempts = 3;

    private readonly ConcurrentDictionary<string, PendingState> _states = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<Guid, Lazy<Task<YouTubeResult<YouTubeAccess>>>> _refreshes = new();

    private sealed record PendingState(Guid UserId, string RedirectUri, string Verifier, DateTimeOffset ExpiresAt);

    /// <summary>Raised after a commit that linked, relinked or unlinked a user's account or deleted the user; live caches drop the user's entries.</summary>
    public event Action<Guid>? LinkChanged;

    public async Task<YouTubeAccountView> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        var link = await links.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        return link is null
            ? new YouTubeAccountView(credentials.OAuthConfigured, StateNone, null, null, null)
            : new YouTubeAccountView(credentials.OAuthConfigured, link.State, link.Reason, link.Title, link.LinkedAt);
    }

    /// <summary>The Google consent URL; 409 <c>youtube.oauth_not_configured</c> without client id and secret.</summary>
    public async Task<YouTubeResult<YouTubeLinkStart>> StartAsync(Guid userId, string redirectUri, CancellationToken cancellationToken)
    {
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        if (!credentials.OAuthConfigured)
            return YouTubeResult<YouTubeLinkStart>.Fail(409, YouTubeErrors.OAuthNotConfigured);
        var now = time.GetUtcNow();
        RemoveStates(pending => pending.UserId == userId || pending.ExpiresAt <= now);
        var state = Random();
        var verifier = Random();
        _states[state] = new PendingState(userId, redirectUri, verifier, now + Lifetime);
        var query = string.Join('&', new (string Name, string Value)[]
        {
            ("client_id", credentials.ClientId!),
            ("redirect_uri", redirectUri),
            ("response_type", "code"),
            ("scope", YouTubeApi.ReadOnlyScope),
            ("state", state),
            ("code_challenge", Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))),
            ("code_challenge_method", "S256"),
            ("access_type", "offline"),
            ("prompt", "consent"),
            ("include_granted_scopes", "false"),
        }.Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value)}"));
        return YouTubeResult<YouTubeLinkStart>.Ok(new YouTubeLinkStart($"{YouTubeApi.AuthorizeUrl}?{query}"));
    }

    /// <summary>
    /// The anonymous callback: takes the state once, exchanges the code and stores the link (a relink replaces the token,
    /// clears <c>needs-relink</c> and keeps the link date). Returns the error code for the account page, <c>null</c> = linked.
    /// </summary>
    public async Task<string?> CallbackAsync(string? state, string? code, string? error, CancellationToken cancellationToken)
    {
        var received = time.GetUtcNow();
        RemoveStates(p => p.ExpiresAt <= received);
        if (string.IsNullOrEmpty(state) || !_states.TryRemove(state, out var pending))
            return YouTubeErrors.OAuthStateInvalid;
        var userId = pending.UserId;
        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
            return YouTubeErrors.OAuthDenied;
        var stamp = tokens.Stamp;
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        if (!credentials.OAuthConfigured)
            return YouTubeErrors.OAuthNotConfigured;
        var answer = await api.ExchangeCodeAsync(code, credentials.ClientId!, credentials.ClientSecret!, pending.RedirectUri, pending.Verifier, cancellationToken)
            .ConfigureAwait(false);
        if (answer.Tokens is not { RefreshToken: { } refresh } granted)
            return YouTubeErrors.OAuthFailed;
        var own = await api.OwnChannelAsync(granted.AccessToken, cancellationToken).ConfigureAwait(false);

        await using var held = await accountLock.AcquireAsync(userId, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return YouTubeErrors.Busy;
        var (failure, link) = await StoreLinkAsync(userId, credentials.ClientId!, refresh, own, cancellationToken).ConfigureAwait(false);
        if (link is null)
            return failure;
        _refreshes.TryRemove(userId, out _);
        tokens.Replace(userId, link.IsActive ? new YouTubeAccess(userId, link.Id, granted.AccessToken) : null, granted.ExpiresInSeconds, stamp);
        LinkChanged?.Invoke(userId);
        if (link.IsActive)
            await feeds.StartForAsync(userId, CancellationToken.None).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Deletes the link with the user's token, mutes, seen video ids, watched states and YouTube notifications, then revokes the
    /// token at Google (best effort: a failed revoke still deletes). 404 <c>youtube.not_linked</c>, 409 <c>youtube.busy</c>.
    /// </summary>
    public async Task<YouTubeResult<bool>> UnlinkAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var held = await accountLock.AcquireAsync(userId, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return YouTubeResult<bool>.Fail(409, YouTubeErrors.Busy);
        string? refresh = null;
        var deleted = await transactions.RunAsync(async (transaction, stop) =>
        {
            var target = AddonStoreTarget.User(userId);
            // First, so every write that holds the link has committed and is deleted below, or finds no link.
            if (await transaction.Store.DeleteAsync(target, YouTubeStoreKeys.Link, null, stop).ConfigureAwait(false) != AddonStoreStatus.Ok)
                return false;
            refresh = await ReadTokenAsync(transaction.Secrets, userId, stop).ConfigureAwait(false);
            await transaction.Secrets.DeleteForUserAsync(userId, YouTubeStoreKeys.RefreshToken, stop).ConfigureAwait(false);
            foreach (var row in YouTubeStoreKeys.AllSeen.Prepend(YouTubeStoreKeys.Mutes))
                await transaction.Store.DeleteAsync(target, row, null, stop).ConfigureAwait(false);
            await transaction.FeedStates.DeleteForUserAsync(userId, stop).ConfigureAwait(false);
            await transaction.Notifications.DeleteForUserAsync(userId, YouTubeNames.VideoNotification, stop).ConfigureAwait(false);
            await transaction.Audit.WriteAsync(YouTubeNames.AccountUnlinkedAudit, null, userId, userId, stop).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (!deleted)
            return YouTubeResult<bool>.Fail(404, YouTubeErrors.NotLinked);
        Forget(userId);
        // Nobody else can revoke the token any more, so a caller that is gone does not stop it.
        if (refresh is not null && !await api.RevokeAsync(refresh, CancellationToken.None).ConfigureAwait(false))
            LogRevokeFailed(logger);
        return YouTubeResult<bool>.Ok(true);
    }

    /// <summary>
    /// An access token of the user's active link: from memory, else refreshed once for all callers that wait, whose own
    /// cancellation ends only their wait. 409 <c>youtube.not_linked</c> or <c>youtube.needs_relink</c>, 502
    /// <c>youtube.unreachable</c> when Google cannot be asked. Never call it inside a transaction.
    /// </summary>
    public async Task<YouTubeResult<YouTubeAccess>> AccessAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (tokens.Find(userId) is { } cached)
            return YouTubeResult<YouTubeAccess>.Ok(cached);
        cancellationToken.ThrowIfCancellationRequested();
        Lazy<Task<YouTubeResult<YouTubeAccess>>>? own = null;
        own = new Lazy<Task<YouTubeResult<YouTubeAccess>>>(() => RefreshSharedAsync(userId, own!));
        return await _refreshes.GetOrAdd(userId, own).Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The Data API answered 401 for this token: drop it so the next call refreshes.</summary>
    public void Reject(YouTubeAccess access) => tokens.Reject(access);

    /// <summary>
    /// Marks the active link <paramref name="linkId"/> <c>needs-relink</c> and drops the user's access token;
    /// <see cref="YouTubeWrite.Refused"/> when the link was replaced, is gone or already marked.
    /// </summary>
    public async Task<YouTubeWrite> MarkNeedsRelinkAsync(Guid userId, Guid linkId, string reason, CancellationToken cancellationToken)
    {
        var outcome = await links.MarkNeedsRelinkAsync(userId, linkId, reason, cancellationToken).ConfigureAwait(false);
        if (outcome != YouTubeWrite.Refused)
            tokens.Forget(userId);
        return outcome;
    }

    /// <summary>Waits at most <see cref="YouTubeAccountLock.Wait"/> for the user's link lock; <c>null</c> = still taken.</summary>
    public Task<IAsyncDisposable?> LockAsync(Guid userId, CancellationToken cancellationToken) => accountLock.AcquireAsync(userId, cancellationToken);

    /// <summary>Runs before the user's rows go: reads the token and leaves its revoke and the end of the caches for after the commit.</summary>
    public static async Task<AddonAfterCommitAction?> OnUserDeletingAsync(AddonUserDeleting deletion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deletion);
        var userId = deletion.UserId;
        var refresh = await ReadTokenAsync(deletion.Secrets, userId, cancellationToken).ConfigureAwait(false);
        // The host deletes the user's rows in any order; the link goes first as in an unlink, else a write that holds it could deadlock.
        var hadLink = await deletion.Store.DeleteAsync(AddonStoreTarget.User(userId), YouTubeStoreKeys.Link, null, cancellationToken).ConfigureAwait(false)
            == AddonStoreStatus.Ok;
        if (refresh is null && !hadLink)
            return null;
        return async (services, stop) =>
        {
            var account = (YouTubeAccountService)services.GetService(typeof(YouTubeAccountService))!;
            await account.AfterDeletionAsync(userId, refresh, stop).ConfigureAwait(false);
        };
    }

    private async Task AfterDeletionAsync(Guid userId, string? refresh, CancellationToken cancellationToken)
    {
        RemoveStates(pending => pending.UserId == userId);
        Forget(userId);
        if (refresh is not null && !await api.RevokeAsync(refresh, cancellationToken).ConfigureAwait(false))
            LogRevokeFailed(logger);
    }

    private void Forget(Guid userId)
    {
        _refreshes.TryRemove(userId, out _);
        tokens.Forget(userId);
        LinkChanged?.Invoke(userId);
    }

    private async Task<(string? Failure, YouTubeLink? Link)> StoreLinkAsync(Guid userId, string clientId, string refresh, YouTubeCall<YouTubeOwnChannel?> own,
        CancellationToken cancellationToken)
    {
        var now = YouTubeRows.Now(time);
        string? failure = null;
        YouTubeLink? link = null;
        var stored = await transactions.RunAsync(async (transaction, stop) =>
        {
            // Writes the client unchanged: a change of it waits for this link and marks it, or is already visible here.
            string? current = null;
            var client = await YouTubeRows.ChangeExactAsync<YouTubeOAuthClient>(store, transaction.Store, AddonStoreTarget.Global(), YouTubeStoreKeys.OAuthClient,
                row =>
                {
                    current = row?.ClientId;
                    return row is null ? YouTubeChange<YouTubeOAuthClient>.Keep : YouTubeChange<YouTubeOAuthClient>.Write(row);
                }, stop).ConfigureAwait(false);
            if (client != YouTubeWrite.Done)
                return Fail(client);
            // An existing link before its token, as in an unlink and a user deletion, else both could deadlock.
            var held = await YouTubeRows.ChangeExactAsync<YouTubeLink>(store, transaction.Store, AddonStoreTarget.User(userId), YouTubeStoreKeys.Link,
                before => before is null ? YouTubeChange<YouTubeLink>.Keep : YouTubeChange<YouTubeLink>.Write(before), stop).ConfigureAwait(false);
            if (held != YouTubeWrite.Done)
                return Fail(held);
            if (!await transaction.Secrets.SetForUserAsync(userId, YouTubeStoreKeys.RefreshToken, refresh, stop).ConfigureAwait(false))
            {
                failure = YouTubeErrors.OAuthFailed;
                return false;
            }
            string? previousState = null;
            var written = await YouTubeRows.ChangeAsync<YouTubeLink>(transaction.Store, AddonStoreTarget.User(userId), YouTubeStoreKeys.Link, before =>
            {
                previousState = before?.State;
                link = Linked(before, clientId, current, own, now);
                return YouTubeChange<YouTubeLink>.Write(link);
            }, stop).ConfigureAwait(false);
            if (written != YouTubeWrite.Done)
                return Fail(written);
            await transaction.Audit.WriteAsync(previousState is null ? YouTubeNames.AccountLinkedAudit : YouTubeNames.AccountRelinkedAudit,
                previousState is null ? null : new JsonObject { ["previousState"] = previousState }, userId, userId, stop).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return stored ? (null, link) : (failure, null);

        bool Fail(YouTubeWrite outcome)
        {
            failure = outcome == YouTubeWrite.Busy ? YouTubeErrors.Busy : YouTubeErrors.OAuthFailed;
            if (outcome == YouTubeWrite.Full)
                LogStoreFull(logger);
            return false;
        }
    }

    private static YouTubeLink Linked(YouTubeLink? before, string clientId, string? storedClientId, YouTubeCall<YouTubeOwnChannel?> own, DateTimeOffset now)
    {
        var usable = clientId == storedClientId;
        var link = new YouTubeLink(Guid.CreateVersion7(now), before?.ChannelId, before?.Title, before?.TitleRefreshedAt, now, clientId,
            usable ? YouTubeLink.Active : YouTubeLink.NeedsRelink, usable ? null : YouTubeLinkStore.ClientReason(storedClientId), before?.LinkedAt ?? now,
            usable ? null : now);
        return own.IsOk ? link with { ChannelId = own.Value?.ChannelId, Title = own.Value?.Title, TitleRefreshedAt = now } : link;
    }

    private async Task<YouTubeResult<YouTubeAccess>> RefreshSharedAsync(Guid userId, Lazy<Task<YouTubeResult<YouTubeAccess>>> own)
    {
        try
        {
            // Ends by itself: every request to Google has a timeout.
            return await RefreshAsync(userId, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _refreshes.TryRemove(KeyValuePair.Create(userId, own));
        }
    }

    private async Task<YouTubeResult<YouTubeAccess>> RefreshAsync(Guid userId, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxAccessAttempts; attempt++)
        {
            if (tokens.Find(userId) is { } cached)
                return YouTubeResult<YouTubeAccess>.Ok(cached);
            var stamp = tokens.Stamp;
            var link = await links.GetAsync(userId, cancellationToken).ConfigureAwait(false);
            if (link is null)
                return YouTubeResult<YouTubeAccess>.Fail(409, YouTubeErrors.NotLinked);
            if (!link.IsActive)
                break;
            var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
            var refresh = await ReadTokenAsync(secrets, userId, cancellationToken).ConfigureAwait(false);
            string reason;
            if (credentials.ClientId != link.ClientIdAtLink)
            {
                reason = YouTubeLinkStore.ClientReason(credentials.ClientId);
            }
            else if (refresh is null)
            {
                reason = YouTubeErrors.TokenUnreadable;
            }
            else if (credentials.ClientSecret is null)
            {
                reason = YouTubeErrors.OAuthNotConfigured;
            }
            else
            {
                var answer = await api.RefreshAsync(refresh, credentials.ClientId!, credentials.ClientSecret, cancellationToken).ConfigureAwait(false);
                switch (answer.Status)
                {
                    case YouTubeTokenStatus.Ok:
                        var access = new YouTubeAccess(userId, link.Id, answer.Tokens!.AccessToken);
                        tokens.Keep(access, answer.Tokens.ExpiresInSeconds, stamp);
                        return YouTubeResult<YouTubeAccess>.Ok(access);
                    case YouTubeTokenStatus.InvalidGrant:
                        reason = YouTubeErrors.GrantRevoked;
                        break;
                    case YouTubeTokenStatus.InvalidClient:
                        reason = YouTubeErrors.ClientInvalid;
                        break;
                    case YouTubeTokenStatus.UnauthorizedClient:
                        reason = YouTubeErrors.ClientUnauthorized;
                        break;
                    default:
                        return YouTubeResult<YouTubeAccess>.Fail(502, YouTubeErrors.Unreachable, "google");
                }
            }
            // Refused: the link changed while it was looked at, so the answer has to come from the new one.
            if (await MarkNeedsRelinkAsync(userId, link.Id, reason, cancellationToken).ConfigureAwait(false) != YouTubeWrite.Refused)
                break;
        }
        return YouTubeResult<YouTubeAccess>.Fail(409, YouTubeErrors.NeedsRelink);
    }

    private static async Task<string?> ReadTokenAsync(IAddonSecrets source, Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            return await source.GetForUserAsync(userId, YouTubeStoreKeys.RefreshToken, cancellationToken).ConfigureAwait(false);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private void RemoveStates(Func<PendingState, bool> match)
    {
        foreach (var (state, _) in _states.Where(s => match(s.Value)))
            _states.TryRemove(state, out _);
    }

    private static string Random() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revoking a YouTube token at Google failed; the account is unlinked here")]
    private static partial void LogRevokeFailed(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A YouTube account could not be linked, the store of the addon is full")]
    private static partial void LogStoreFull(ILogger logger);
}
