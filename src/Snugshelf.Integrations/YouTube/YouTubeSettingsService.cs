using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Data;

namespace Snugshelf.Integrations.YouTube;

/// <summary>What <c>GET /youtube/settings</c> shows: the client id and whether a secret is stored (never its value).</summary>
public sealed record YouTubeSettingsView(string? ClientId, bool HasSecret);

/// <summary>
/// Body of <c>PUT /youtube/settings</c>. Each field: <c>null</c> (or missing) keeps the stored value, an empty string
/// removes it, anything else replaces it.
/// </summary>
public sealed record YouTubeSettingsInput(string? ClientId = null, string? ClientSecret = null);

/// <summary>The decrypted OAuth client for the server's own calls; a secret the key ring cannot read is <c>null</c>.</summary>
public sealed record YouTubeCredentials(string? ClientId, string? ClientSecret)
{
    public bool OAuthConfigured => ClientId is not null && ClientSecret is not null;
}

/// <summary>
/// The Google OAuth client of the YouTube account link (D155 (i), D164), stored in <c>ServerSettings</c>. The secret is
/// encrypted with Data Protection (purpose <see cref="OAuthPurpose"/>). The write touches only these two columns, so it
/// never races with <c>PUT /server-settings</c>. Changing the client id marks every active link <c>needs-relink</c>
/// (<see cref="YouTubeErrors.ClientChanged"/>), removing it with <see cref="YouTubeErrors.OAuthNotConfigured"/>, in the
/// same transaction; afterwards <see cref="ClientChanged"/> fires so cached access tokens go.
/// </summary>
public sealed class YouTubeSettingsService(IDbContextFactory<SnugshelfDbContext> contexts, IDataProtectionProvider dataProtection, TimeProvider time)
{
    public const string OAuthPurpose = "youtube-oauth";

    public const int MaxSecretLength = 500;

    private readonly IDataProtector _secretProtector = dataProtection.CreateProtector(OAuthPurpose);

    private sealed record Row(string? ClientId, string? Secret);

    /// <summary>Raised after a commit that changed or removed the client id.</summary>
    public event Action? ClientChanged;

    public async Task<YouTubeSettingsView> GetAsync(CancellationToken cancellationToken)
    {
        var row = await RowAsync(cancellationToken).ConfigureAwait(false);
        return new YouTubeSettingsView(row.ClientId, row.Secret is not null);
    }

    public async Task<YouTubeCredentials> CredentialsAsync(CancellationToken cancellationToken)
    {
        var row = await RowAsync(cancellationToken).ConfigureAwait(false);
        return new YouTubeCredentials(row.ClientId, Unprotect(row.Secret));
    }

    public async Task<YouTubeResult<YouTubeSettingsView>> SetAsync(YouTubeSettingsInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Invalid(input.ClientId, ServerSettings.MaxYouTubeClientIdLength) || Invalid(input.ClientSecret, MaxSecretLength))
            return YouTubeResult<YouTubeSettingsView>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.SettingsInvalid,
                $"Values must have no spaces or control characters; client id at most {ServerSettings.MaxYouTubeClientIdLength}, secret at most {MaxSecretLength} characters.",
                ProblemText.Of("problems.youtube.settings_invalid.length", ("clientMax", ServerSettings.MaxYouTubeClientIdLength), ("secretMax", MaxSecretLength)));
        var clientId = Change(input.ClientId);
        var secret = Change(input.ClientSecret) is { } s ? new Box(s.Value is null ? null : _secretProtector.Protect(s.Value)) : null;
        var changed = false;
        if (clientId is not null || secret is not null)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var before = await db.ServerSettings.AsNoTracking().Where(x => x.Id == ServerSettings.SingletonId).Select(x => x.YouTubeOAuthClientId)
                .SingleAsync(cancellationToken).ConfigureAwait(false);
            await db.ServerSettings.Where(x => x.Id == ServerSettings.SingletonId).ExecuteUpdateAsync(u =>
            {
                if (clientId is not null)
                    u.SetProperty(x => x.YouTubeOAuthClientId, clientId.Value);
                if (secret is not null)
                    u.SetProperty(x => x.YouTubeOAuthClientSecretEncrypted, secret.Value);
            }, cancellationToken).ConfigureAwait(false);
            if (clientId is not null && !string.Equals(before, clientId.Value, StringComparison.Ordinal))
            {
                var reason = clientId.Value is null ? YouTubeErrors.OAuthNotConfigured : YouTubeErrors.ClientChanged;
                await YouTubeLinkRows.MarkAllNeedsRelinkAsync(db, reason, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                changed = true;
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        if (changed)
            ClientChanged?.Invoke();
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
            .Select(x => new Row(x.YouTubeOAuthClientId, x.YouTubeOAuthClientSecretEncrypted))
            .SingleAsync(cancellationToken).ConfigureAwait(false);
    }

    private string? Unprotect(string? encrypted)
    {
        if (encrypted is null)
            return null;
        try
        {
            return _secretProtector.Unprotect(encrypted);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>Writes of <c>YouTubeAccountLink</c> shared by the settings, the account service and the ticker.</summary>
internal static class YouTubeLinkRows
{
    public static Task<int> MarkAllNeedsRelinkAsync(SnugshelfDbContext db, string reason, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.YouTubeAccountLinks.Where(l => l.State == YouTubeAccountLink.Active)
            .ExecuteUpdateAsync(u => u
                .SetProperty(l => l.State, YouTubeAccountLink.NeedsRelink)
                .SetProperty(l => l.RelinkReason, reason)
                .SetProperty(l => l.NeedsRelinkSince, now), cancellationToken);

    public static Task<int> MarkNeedsRelinkAsync(SnugshelfDbContext db, Guid linkId, string reason, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.YouTubeAccountLinks.Where(l => l.Id == linkId && l.State == YouTubeAccountLink.Active)
            .ExecuteUpdateAsync(u => u
                .SetProperty(l => l.State, YouTubeAccountLink.NeedsRelink)
                .SetProperty(l => l.RelinkReason, reason)
                .SetProperty(l => l.NeedsRelinkSince, now), cancellationToken);
}
