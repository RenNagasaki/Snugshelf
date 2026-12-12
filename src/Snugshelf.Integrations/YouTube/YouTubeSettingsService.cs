using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Integrations.YouTube;

/// <summary>What <c>GET /youtube/settings</c> shows: the client id, whether a secret and an API key are stored (never their values).</summary>
public sealed record YouTubeSettingsView(string? ClientId, bool HasSecret, bool HasApiKey);

/// <summary>
/// Body of <c>PUT /youtube/settings</c>. Each field: <c>null</c> (or missing) keeps the stored value, an empty string
/// removes it, anything else replaces it.
/// </summary>
public sealed record YouTubeSettingsInput(string? ClientId = null, string? ClientSecret = null, string? ApiKey = null);

/// <summary>The decrypted credentials for the server's own calls; a value the key ring cannot read is <c>null</c>.</summary>
public sealed record YouTubeCredentials(string? ClientId, string? ClientSecret, string? ApiKey)
{
    public bool OAuthConfigured => ClientId is not null && ClientSecret is not null;
}

/// <summary>
/// Optional Google OAuth client and Data API key of the YouTube library (D155 (i)), stored in <c>ServerSettings</c>.
/// Secret and key are encrypted with Data Protection (purposes <see cref="OAuthPurpose"/>, <see cref="ApiKeyPurpose"/>;
/// changing them makes the stored values unreadable). The write touches only these three columns, so it never races
/// with <c>PUT /server-settings</c> and leaves its <c>Version</c> alone.
/// </summary>
public sealed class YouTubeSettingsService(IDbContextFactory<SnugshelfDbContext> contexts, IDataProtectionProvider dataProtection)
{
    public const string OAuthPurpose = "youtube-oauth";

    public const string ApiKeyPurpose = "youtube-api-key";

    public const int MaxSecretLength = 500;

    private readonly IDataProtector _secretProtector = dataProtection.CreateProtector(OAuthPurpose);

    private readonly IDataProtector _keyProtector = dataProtection.CreateProtector(ApiKeyPurpose);

    private sealed record Row(string? ClientId, string? Secret, string? Key);

    public async Task<YouTubeSettingsView> GetAsync(CancellationToken cancellationToken)
    {
        var row = await RowAsync(cancellationToken).ConfigureAwait(false);
        return new YouTubeSettingsView(row.ClientId, row.Secret is not null, row.Key is not null);
    }

    public async Task<YouTubeCredentials> CredentialsAsync(CancellationToken cancellationToken)
    {
        var row = await RowAsync(cancellationToken).ConfigureAwait(false);
        return new YouTubeCredentials(row.ClientId, Unprotect(_secretProtector, row.Secret), Unprotect(_keyProtector, row.Key));
    }

    public async Task<YouTubeResult<YouTubeSettingsView>> SetAsync(YouTubeSettingsInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Invalid(input.ClientId, ServerSettings.MaxYouTubeClientIdLength) || Invalid(input.ClientSecret, MaxSecretLength) || Invalid(input.ApiKey, MaxSecretLength))
            return YouTubeResult<YouTubeSettingsView>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.SettingsInvalid,
                $"Values must have no spaces or control characters; client id at most {ServerSettings.MaxYouTubeClientIdLength}, secret and key at most {MaxSecretLength} characters.");
        var clientId = Change(input.ClientId);
        var secret = Change(input.ClientSecret) is { } s ? new Box(s.Value is null ? null : _secretProtector.Protect(s.Value)) : null;
        var key = Change(input.ApiKey) is { } k ? new Box(k.Value is null ? null : _keyProtector.Protect(k.Value)) : null;
        if (clientId is not null || secret is not null || key is not null)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await db.ServerSettings.Where(x => x.Id == ServerSettings.SingletonId).ExecuteUpdateAsync(u =>
            {
                if (clientId is not null)
                    u.SetProperty(x => x.YouTubeOAuthClientId, clientId.Value);
                if (secret is not null)
                    u.SetProperty(x => x.YouTubeOAuthClientSecretEncrypted, secret.Value);
                if (key is not null)
                    u.SetProperty(x => x.YouTubeApiKeyEncrypted, key.Value);
            }, cancellationToken).ConfigureAwait(false);
        }
        return YouTubeResult<YouTubeSettingsView>.Ok(await GetAsync(cancellationToken).ConfigureAwait(false));
    }

    private sealed record Box(string? Value);

    private static Box? Change(string? value) => value is null ? null : new Box(value.Length == 0 ? null : value);

    private static bool Invalid(string? value, int max) =>
        value is not null && (value.Length > max || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)));

    private async Task<Row> RowAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.ServerSettings.AsNoTracking().Where(x => x.Id == ServerSettings.SingletonId)
            .Select(x => new Row(x.YouTubeOAuthClientId, x.YouTubeOAuthClientSecretEncrypted, x.YouTubeApiKeyEncrypted))
            .SingleAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string? Unprotect(IDataProtector protector, string? encrypted)
    {
        if (encrypted is null)
            return null;
        try
        {
            return protector.Unprotect(encrypted);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
