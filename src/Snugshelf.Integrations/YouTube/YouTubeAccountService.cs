using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// The caller's link as <c>getYouTubeAccount</c> shows it: <see cref="LinkAvailable"/> = an OAuth client is stored;
/// <see cref="State"/> <c>none</c>, <c>active</c> or <c>needs-relink</c> with its <see cref="Reason"/>; the own channel title.
/// </summary>
public sealed record YouTubeAccountView(bool LinkAvailable, string State, string? Reason, string? ChannelTitle, DateTimeOffset? LinkedAt);

/// <summary><c>startYouTubeAccountLink</c>: the Google consent URL the client opens.</summary>
public sealed record YouTubeLinkStart(string Url);

/// <summary>Where the callback sends the browser: <c>null</c> code = linked.</summary>
public sealed record YouTubeCallbackOutcome(Guid UserId, string? ErrorCode);

/// <summary>A usable access token of an active link.</summary>
public sealed record YouTubeAccess(Guid UserId, Guid LinkId, string Token);

/// <summary>
/// The YouTube account link per user (D164 (2)): consent with <c>access_type=offline</c>, <c>prompt=consent</c>, PKCE and
/// a server-side <c>state</c> (memory, 10 minutes, one per user); the refresh token stored encrypted (purpose
/// <see cref="TokenPurpose"/>), access tokens only in memory until 60 s before they expire. Link, relink and unlink hold
/// <see cref="JobLockKeys.YouTubeAccount"/> (wait at most <see cref="LockWait"/>, else <see cref="YouTubeErrors.Busy"/>)
/// and write their SecurityAudit kind in the same transaction. A refresh answered with <c>invalid_grant</c>,
/// <c>invalid_client</c> or <c>unauthorized_client</c>, an unreadable token, a missing or another OAuth client mark the
/// link <c>needs-relink</c> with its reason; network failures keep it active.
/// </summary>
public sealed class YouTubeAccountService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    YouTubeApi api,
    YouTubeSettingsService settings,
    IDataProtectionProvider dataProtection,
    IJobLock locks,
    YouTubeFeedScheduler scheduler,
    TimeProvider time)
{
    public const string TokenPurpose = "youtube-account";

    public const string StateNone = "none";

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan LockWait = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan TokenMargin = TimeSpan.FromSeconds(60);

    private const int MaxCachedTokens = 5000;

    private readonly IDataProtector _protector = dataProtection.CreateProtector(TokenPurpose);

    private readonly ConcurrentDictionary<string, PendingState> _states = new(StringComparer.Ordinal);

    private readonly YouTubeCache<Guid, CachedToken> _tokens = Subscribe(new YouTubeCache<Guid, CachedToken>(MaxCachedTokens, time), settings);

    private sealed record PendingState(Guid UserId, string RedirectUri, string Verifier, DateTimeOffset ExpiresAt);

    private sealed record CachedToken(Guid LinkId, string Token, DateTimeOffset ValidUntil);

    /// <summary>Raised after a commit that linked, relinked or unlinked a user's account; the live caches drop the user's entries.</summary>
    public event Action<Guid>? LinkChanged;

    public async Task<YouTubeAccountView> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var link = await db.YouTubeAccountLinks.AsNoTracking().SingleOrDefaultAsync(l => l.UserId == userId, cancellationToken).ConfigureAwait(false);
        return link is null
            ? new YouTubeAccountView(credentials.OAuthConfigured, StateNone, null, null, null)
            : new YouTubeAccountView(credentials.OAuthConfigured, link.State, link.RelinkReason, link.Title, link.LinkedAt);
    }

    /// <summary>The Google consent URL; 409 <c>youtube.oauth_not_configured</c> without client id and secret.</summary>
    public async Task<YouTubeResult<YouTubeLinkStart>> StartAsync(Guid userId, string redirectUri, CancellationToken cancellationToken)
    {
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        if (!credentials.OAuthConfigured)
            return YouTubeResult<YouTubeLinkStart>.Fail(StatusCodes.Status409Conflict, YouTubeErrors.OAuthNotConfigured, "No Google OAuth client is stored.");
        Sweep();
        foreach (var (key, pending) in _states)
        {
            if (pending.UserId == userId)
                _states.TryRemove(key, out _);
        }
        var state = Random();
        var verifier = Random();
        _states[state] = new PendingState(userId, redirectUri, verifier, time.GetUtcNow() + Lifetime);
        var query = string.Join('&', new Dictionary<string, string>
        {
            ["client_id"] = credentials.ClientId!,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = YouTubeApi.ReadOnlyScope,
            ["state"] = state,
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["include_granted_scopes"] = "false",
        }.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        return YouTubeResult<YouTubeLinkStart>.Ok(new YouTubeLinkStart($"{YouTubeApi.AuthorizeUrl}?{query}"));
    }

    /// <summary>
    /// The anonymous callback: takes the state once, exchanges the code and stores the link (a relink replaces the token
    /// and clears <c>needs-relink</c>). <c>null</c> = unknown or expired state.
    /// </summary>
    public async Task<YouTubeCallbackOutcome?> CallbackAsync(string? state, string? code, string? error, string? ip, CancellationToken cancellationToken)
    {
        Sweep();
        if (string.IsNullOrEmpty(state) || !_states.TryRemove(state, out var pending) || pending.ExpiresAt <= time.GetUtcNow())
            return null;
        var userId = pending.UserId;
        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
            return new YouTubeCallbackOutcome(userId, YouTubeErrors.OAuthDenied);
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        if (!credentials.OAuthConfigured)
            return new YouTubeCallbackOutcome(userId, YouTubeErrors.OAuthNotConfigured);
        var answer = await api.ExchangeCodeAsync(code, credentials.ClientId!, credentials.ClientSecret!, pending.RedirectUri, pending.Verifier, cancellationToken)
            .ConfigureAwait(false);
        if (answer.Tokens is not { RefreshToken: { } refresh } tokens)
            return new YouTubeCallbackOutcome(userId, YouTubeErrors.OAuthFailed);
        var own = await api.OwnChannelAsync(tokens.AccessToken, cancellationToken).ConfigureAwait(false);
        var encrypted = _protector.Protect(refresh);

        await using var held = await LockAsync(userId, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return new YouTubeCallbackOutcome(userId, YouTubeErrors.Busy);
        var now = time.GetUtcNow();
        Guid linkId;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await db.Users.AnyAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false))
                return new YouTubeCallbackOutcome(userId, YouTubeErrors.OAuthFailed);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var link = await db.YouTubeAccountLinks.SingleOrDefaultAsync(l => l.UserId == userId, cancellationToken).ConfigureAwait(false);
            var previous = link?.State;
            if (link is null)
            {
                link = new YouTubeAccountLink
                {
                    UserId = userId, RefreshTokenEncrypted = encrypted, ClientIdAtLink = credentials.ClientId!, State = YouTubeAccountLink.Active,
                    LinkedAt = now, FeedBaselineAt = now,
                };
                db.YouTubeAccountLinks.Add(link);
            }
            link.RefreshTokenEncrypted = encrypted;
            link.ClientIdAtLink = credentials.ClientId!;
            link.State = YouTubeAccountLink.Active;
            link.RelinkReason = null;
            link.NeedsRelinkSince = null;
            link.FeedBaselineAt = now;
            if (own.IsOk)
            {
                link.GoogleChannelId = own.Value?.ChannelId;
                link.Title = own.Value?.Title;
                link.TitleRefreshedAt = now;
            }
            SecurityAuditService.Add(db, new SecurityAuditEntry(
                previous is null ? SecurityAuditKind.YouTubeAccountLinked : SecurityAuditKind.YouTubeAccountRelinked,
                previous is null ? [] : new JsonObject { ["previousState"] = previous }, UserId: userId, ActorId: userId, Ip: ip), now);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            linkId = link.Id;
        }
        LinkChanged?.Invoke(userId);
        _tokens.Set(userId, new CachedToken(linkId, tokens.AccessToken, now + TimeSpan.FromSeconds(tokens.ExpiresInSeconds) - TokenMargin));
        await scheduler.EnqueueIfDueAsync(cancellationToken).ConfigureAwait(false);
        return new YouTubeCallbackOutcome(userId, null);
    }

    /// <summary>
    /// Deletes the link with the user's mutes, seen video ids, watched states and YouTube notifications, then revokes the
    /// token at Google (best effort: a failed revoke still deletes). 404 <c>youtube.not_linked</c>, 409 <c>youtube.busy</c>.
    /// </summary>
    public async Task<YouTubeResult<bool>> UnlinkAsync(Guid userId, string? ip, CancellationToken cancellationToken)
    {
        await using var held = await LockAsync(userId, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return Busy<bool>();
        string encrypted;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var link = await db.YouTubeAccountLinks.SingleOrDefaultAsync(l => l.UserId == userId, cancellationToken).ConfigureAwait(false);
            if (link is null)
                return YouTubeResult<bool>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.NotLinked, "No YouTube account is linked.");
            encrypted = link.RefreshTokenEncrypted;
            await DeleteRowsAsync(db, userId, cancellationToken).ConfigureAwait(false);
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.YouTubeAccountUnlinked, [], UserId: userId, ActorId: userId, Ip: ip),
                time.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        Forget(userId);
        if (Decrypt(encrypted) is { } refresh)
            await api.RevokeAsync(refresh, cancellationToken).ConfigureAwait(false);
        return YouTubeResult<bool>.Ok(true);
    }

    /// <summary>Every row stored for a link of the user (D164 (2)); the caller saves.</summary>
    internal static async Task DeleteRowsAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        await db.YouTubeAccountLinks.Where(l => l.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.YouTubeChannelMutes.Where(m => m.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.YouTubeSeenVideos.Where(v => v.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.FeedEntryStates.Where(s => s.UserId == userId && s.SourceKind == TransitionalFeeds.YouTubeSourceKind)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.UserNotifications.Where(n => n.UserId == userId && n.Kind == NotificationKinds.YouTubeVideo).ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// An access token of the user's active link: from memory, else refreshed. 409 <c>youtube.not_linked</c> or
    /// <c>youtube.needs_relink</c>, 502 <c>youtube.unreachable</c> when Google cannot be asked.
    /// </summary>
    public async Task<YouTubeResult<YouTubeAccess>> AccessAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (_tokens.TryGet(userId, TimeSpan.MaxValue, out var cached) && cached.ValidUntil > time.GetUtcNow())
            return YouTubeResult<YouTubeAccess>.Ok(new YouTubeAccess(userId, cached.LinkId, cached.Token));
        YouTubeAccountLink? link;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            link = await db.YouTubeAccountLinks.AsNoTracking().SingleOrDefaultAsync(l => l.UserId == userId, cancellationToken).ConfigureAwait(false);
        if (link is null)
            return YouTubeResult<YouTubeAccess>.Fail(StatusCodes.Status409Conflict, YouTubeErrors.NotLinked, "No YouTube account is linked.");
        if (link.State != YouTubeAccountLink.Active)
            return NeedsRelink<YouTubeAccess>();
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        string? reason = null;
        var refresh = Decrypt(link.RefreshTokenEncrypted);
        if (credentials.ClientId is null)
            reason = YouTubeErrors.OAuthNotConfigured;
        else if (!string.Equals(credentials.ClientId, link.ClientIdAtLink, StringComparison.Ordinal))
            reason = YouTubeErrors.ClientChanged;
        else if (refresh is null)
            reason = YouTubeErrors.TokenUnreadable;
        else if (credentials.ClientSecret is null)
            reason = YouTubeErrors.OAuthNotConfigured;
        if (reason is null)
        {
            var answer = await api.RefreshAsync(refresh!, credentials.ClientId!, credentials.ClientSecret!, cancellationToken).ConfigureAwait(false);
            switch (answer.Status)
            {
                case YouTubeTokenStatus.Ok:
                    var now = time.GetUtcNow();
                    var token = new CachedToken(link.Id, answer.Tokens!.AccessToken, now + TimeSpan.FromSeconds(answer.Tokens.ExpiresInSeconds) - TokenMargin);
                    _tokens.Set(userId, token);
                    return YouTubeResult<YouTubeAccess>.Ok(new YouTubeAccess(userId, link.Id, token.Token));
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
                    return YouTubeResult<YouTubeAccess>.Fail(StatusCodes.Status502BadGateway, YouTubeErrors.Unreachable, "Google did not answer.",
                        ProblemText.Of("problems.youtube.unreachable.google"));
            }
        }
        await MarkNeedsRelinkAsync(link.Id, userId, reason, cancellationToken).ConfigureAwait(false);
        return NeedsRelink<YouTubeAccess>();
    }

    /// <summary>The Data API answered 401 for a cached token: drop it so the next call refreshes.</summary>
    public void DropToken(Guid userId) => _tokens.Remove(userId);

    /// <summary>Waits at most <see cref="LockWait"/> for the user's link lock; <c>null</c> = still taken.</summary>
    internal async Task<IAsyncDisposable?> LockAsync(Guid userId, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(LockWait, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await locks.AcquireAsync(JobLockKeys.YouTubeAccount(userId), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal string? Decrypt(string encrypted)
    {
        try
        {
            return _protector.Unprotect(encrypted);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private async Task MarkNeedsRelinkAsync(Guid linkId, Guid userId, string reason, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await YouTubeLinkRows.MarkNeedsRelinkAsync(db, linkId, reason, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        _tokens.Remove(userId);
    }

    /// <summary>Drops the user's access token and live caches (the link rows are gone or about to go).</summary>
    internal void Forget(Guid userId)
    {
        _tokens.Remove(userId);
        LinkChanged?.Invoke(userId);
    }

    private static YouTubeCache<Guid, CachedToken> Subscribe(YouTubeCache<Guid, CachedToken> cache, YouTubeSettingsService settings)
    {
        settings.ClientChanged += cache.Clear;
        return cache;
    }

    private static YouTubeResult<T> Busy<T>() =>
        YouTubeResult<T>.Fail(StatusCodes.Status409Conflict, YouTubeErrors.Busy, "The YouTube link of this user is being changed; try again.");

    private static YouTubeResult<T> NeedsRelink<T>() =>
        YouTubeResult<T>.Fail(StatusCodes.Status409Conflict, YouTubeErrors.NeedsRelink, "The YouTube account has to be linked again.");

    private void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var (key, pending) in _states)
        {
            if (pending.ExpiresAt <= now)
                _states.TryRemove(key, out _);
        }
    }

    private static string Random() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
