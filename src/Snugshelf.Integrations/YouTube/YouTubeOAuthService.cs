using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Snugshelf.Core.Items;

namespace Snugshelf.Integrations.YouTube;

/// <summary>Where the OAuth callback sends the browser: the library page with an import id, or with an error code.</summary>
public sealed record YouTubeCallbackOutcome(Guid LibraryId, string? ImportId, string? ErrorCode);

/// <summary>The subscription list a callback kept for its user.</summary>
public sealed record YouTubeImportView(Guid LibraryId, IReadOnlyList<YouTubeChannelInfo> Channels);

/// <summary>
/// One-time subscription import (D155 (i), only with a stored OAuth client): <see cref="StartAsync"/> keeps a random
/// <c>state</c> with user, library, redirect URI and PKCE verifier for <see cref="Lifetime"/>; the anonymous callback
/// takes the state once, exchanges the code, reads <c>subscriptions.list mine=true</c>, drops the token and keeps only
/// the channel list under a random one-time id for <see cref="Lifetime"/>, which only its user can take, once. Memory
/// only: a restart drops pending sign-ins and lists. One pending state and one list per user; a new one replaces the old.
/// </summary>
public sealed class YouTubeOAuthService(YouTubeApi api, YouTubeSettingsService settings, YouTubeChannelService channels, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private sealed record PendingState(Guid UserId, Guid LibraryId, string RedirectUri, string Verifier, DateTimeOffset ExpiresAt);

    private sealed record PendingImport(Guid UserId, Guid LibraryId, IReadOnlyList<YouTubeChannelInfo> Channels, DateTimeOffset ExpiresAt);

    private readonly ConcurrentDictionary<string, PendingState> _states = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, PendingImport> _imports = new(StringComparer.Ordinal);

    /// <summary>The Google authorization URL for the caller; 409 <c>youtube.oauth_not_configured</c> without client id and secret.</summary>
    public async Task<YouTubeResult<string>> StartAsync(ItemViewer viewer, Guid libraryId, string redirectUri, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (!await channels.CanUseAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false))
            return YouTubeResult<string>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.LibraryNotFound, "YouTube library not found.");
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        if (!credentials.OAuthConfigured)
            return YouTubeResult<string>.Fail(StatusCodes.Status409Conflict, YouTubeErrors.OAuthNotConfigured, "No Google OAuth client is stored.");
        Sweep();
        foreach (var (key, pending) in _states)
        {
            if (pending.UserId == viewer.UserId)
                _states.TryRemove(key, out _);
        }
        var state = Random();
        var verifier = Random();
        _states[state] = new PendingState(viewer.UserId, libraryId, redirectUri, verifier, time.GetUtcNow() + Lifetime);
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var query = string.Join('&', new Dictionary<string, string>
        {
            ["client_id"] = credentials.ClientId!,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = YouTubeApi.ReadOnlyScope,
            ["state"] = state,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["access_type"] = "online",
            ["include_granted_scopes"] = "false",
        }.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        return YouTubeResult<string>.Ok($"{YouTubeApi.AuthorizeUrl}?{query}");
    }

    /// <summary><c>null</c> = unknown or expired state (nothing to redirect to).</summary>
    public async Task<YouTubeCallbackOutcome?> CallbackAsync(string? state, string? code, string? error, CancellationToken cancellationToken)
    {
        Sweep();
        if (string.IsNullOrEmpty(state) || !_states.TryRemove(state, out var pending) || pending.ExpiresAt <= time.GetUtcNow())
            return null;
        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
            return new YouTubeCallbackOutcome(pending.LibraryId, null, YouTubeErrors.OAuthDenied);
        var credentials = await settings.CredentialsAsync(cancellationToken).ConfigureAwait(false);
        if (!credentials.OAuthConfigured)
            return new YouTubeCallbackOutcome(pending.LibraryId, null, YouTubeErrors.OAuthNotConfigured);
        var token = await api.ExchangeCodeAsync(code, credentials.ClientId!, credentials.ClientSecret!, pending.RedirectUri, pending.Verifier, cancellationToken)
            .ConfigureAwait(false);
        if (token is null)
            return new YouTubeCallbackOutcome(pending.LibraryId, null, YouTubeErrors.OAuthFailed);
        var list = await api.SubscriptionsAsync(token, cancellationToken).ConfigureAwait(false);
        if (list is null)
            return new YouTubeCallbackOutcome(pending.LibraryId, null, YouTubeErrors.OAuthFailed);
        foreach (var (key, import) in _imports)
        {
            if (import.UserId == pending.UserId)
                _imports.TryRemove(key, out _);
        }
        var id = Random();
        _imports[id] = new PendingImport(pending.UserId, pending.LibraryId, list, time.GetUtcNow() + Lifetime);
        return new YouTubeCallbackOutcome(pending.LibraryId, id, null);
    }

    /// <summary>The list once, only for its user; <c>null</c> = unknown, foreign, taken or expired.</summary>
    public YouTubeImportView? Take(Guid userId, string id)
    {
        Sweep();
        if (!_imports.TryGetValue(id, out var import) || import.UserId != userId || import.ExpiresAt <= time.GetUtcNow())
            return null;
        return _imports.TryRemove(new KeyValuePair<string, PendingImport>(id, import)) ? new YouTubeImportView(import.LibraryId, import.Channels) : null;
    }

    private void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var (key, pending) in _states)
        {
            if (pending.ExpiresAt <= now)
                _states.TryRemove(key, out _);
        }
        foreach (var (key, import) in _imports)
        {
            if (import.ExpiresAt <= now)
                _imports.TryRemove(key, out _);
        }
    }

    private static string Random() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
