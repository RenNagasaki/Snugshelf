using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.YouTube;

/// <summary>The stored client id and whether a secret is stored (never its value).</summary>
internal sealed record YouTubeSettingsView(string? ClientId, bool HasSecret);

/// <summary>
/// Body of <c>PUT /youtube/settings</c>. Each field: <c>null</c> (or missing) keeps the stored value, an empty string
/// removes it, anything else replaces it.
/// </summary>
internal sealed record YouTubeSettingsInput(string? ClientId = null, string? ClientSecret = null);

/// <summary>The OAuth client for the addon's own calls; a secret the server's keys cannot read is <c>null</c>.</summary>
internal sealed record YouTubeCredentials(string? ClientId, string? ClientSecret)
{
    public bool OAuthConfigured => ClientId is not null && ClientSecret is not null;
}

/// <summary>
/// The Google OAuth client of the account links (D155 (i), D164). Changing the client id marks every active link of another
/// client <c>needs-relink</c> (<see cref="YouTubeErrors.ClientChanged"/>), removing it with
/// <see cref="YouTubeErrors.OAuthNotConfigured"/>; a link missed by an interrupted change is marked at its next use.
/// </summary>
internal sealed partial class YouTubeSettingsService(
    IAddonStore store,
    IAddonSecrets secrets,
    IAddonTransactions transactions,
    YouTubeLinkStore links,
    YouTubeTokenCache tokens,
    ILogger<YouTubeSettingsService> logger) : IDisposable
{
    public const int MaxClientIdLength = 300;

    public const int MaxSecretLength = 500;

    // An older change that still marks links would otherwise mark those made with the client of a newer one.
    private readonly SemaphoreSlim _oneChange = new(1, 1);

    public void Dispose() => _oneChange.Dispose();

    public async Task<YouTubeSettingsView> GetAsync(CancellationToken cancellationToken)
    {
        var client = await ClientAsync(cancellationToken).ConfigureAwait(false);
        var (stored, _) = await SecretAsync(cancellationToken).ConfigureAwait(false);
        return new YouTubeSettingsView(client?.ClientId, stored);
    }

    public async Task<YouTubeCredentials> CredentialsAsync(CancellationToken cancellationToken)
    {
        var client = await ClientAsync(cancellationToken).ConfigureAwait(false);
        var (_, secret) = await SecretAsync(cancellationToken).ConfigureAwait(false);
        return new YouTubeCredentials(client?.ClientId, secret);
    }

    public async Task<YouTubeResult<YouTubeSettingsView>> SetAsync(YouTubeSettingsInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Invalid(input.ClientId, MaxClientIdLength) || Invalid(input.ClientSecret, MaxSecretLength))
            return YouTubeResult<YouTubeSettingsView>.Fail(400, YouTubeErrors.SettingsInvalid, "length", ("clientMax", MaxClientIdLength), ("secretMax", MaxSecretLength));
        if (input.ClientId is not null || input.ClientSecret is not null)
        {
            await _oneChange.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var outcome = await ChangeAsync(input, cancellationToken).ConfigureAwait(false);
                if (outcome != YouTubeWrite.Done)
                    return YouTubeLinkedWrites.Failure<YouTubeSettingsView>(outcome);
            }
            finally
            {
                _oneChange.Release();
            }
        }
        return YouTubeResult<YouTubeSettingsView>.Ok(await GetAsync(cancellationToken).ConfigureAwait(false));
    }

    private async Task<YouTubeWrite> ChangeAsync(YouTubeSettingsInput input, CancellationToken cancellationToken)
    {
        var clientId = input.ClientId is { Length: > 0 } id ? id : null;
        var clientChanged = false;
        var outcome = YouTubeWrite.Done;
        await transactions.RunAsync(async (transaction, stop) =>
        {
            if (input.ClientId is not null)
            {
                outcome = await YouTubeRows.ChangeAsync<YouTubeOAuthClient>(transaction.Store, AddonStoreTarget.Global(), YouTubeStoreKeys.OAuthClient, stored =>
                {
                    clientChanged = stored?.ClientId != clientId;
                    if (!clientChanged)
                        return YouTubeChange<YouTubeOAuthClient>.Keep;
                    return clientId is null ? YouTubeChange<YouTubeOAuthClient>.Delete : YouTubeChange<YouTubeOAuthClient>.Write(new YouTubeOAuthClient(clientId));
                }, stop).ConfigureAwait(false);
            }
            if (outcome != YouTubeWrite.Done)
                return false;
            if (input.ClientSecret is { Length: > 0 } secret)
                await transaction.Secrets.SetAsync(YouTubeStoreKeys.OAuthClientSecret, secret, stop).ConfigureAwait(false);
            else if (input.ClientSecret is not null)
                await transaction.Secrets.DeleteAsync(YouTubeStoreKeys.OAuthClientSecret, stop).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        if (outcome != YouTubeWrite.Done || !clientChanged)
            return outcome;
        tokens.ForgetAll();
        // The client is stored, so its links are marked even when the caller is gone.
        await MarkLinksAsync(clientId, CancellationToken.None).ConfigureAwait(false);
        return outcome;
    }

    private async Task MarkLinksAsync(string? clientId, CancellationToken cancellationToken)
    {
        var unmarked = 0;
        Guid? after = null;
        do
        {
            var page = await links.ListAsync(after, cancellationToken).ConfigureAwait(false);
            foreach (var (userId, _) in page.Links.Where(l => l.Link is { IsActive: true } && l.Link.ClientIdAtLink != clientId))
            {
                var outcome = await links.MarkOtherClientAsync(userId, clientId, cancellationToken).ConfigureAwait(false);
                if (outcome is YouTubeWrite.Busy or YouTubeWrite.Full)
                    unmarked++;
            }
            after = page.NextAfterUserId;
        }
        while (after is not null);
        if (unmarked > 0)
            LogUnmarked(logger, unmarked);
    }

    private Task<YouTubeOAuthClient?> ClientAsync(CancellationToken cancellationToken) =>
        YouTubeRows.ReadAsync<YouTubeOAuthClient>(store, AddonStoreTarget.Global(), YouTubeStoreKeys.OAuthClient, cancellationToken);

    private async Task<(bool Stored, string? Value)> SecretAsync(CancellationToken cancellationToken)
    {
        try
        {
            var value = await secrets.GetAsync(YouTubeStoreKeys.OAuthClientSecret, cancellationToken).ConfigureAwait(false);
            return (value is not null, value);
        }
        catch (CryptographicException)
        {
            return (true, null);
        }
    }

    private static bool Invalid(string? value, int max) =>
        value is not null && (value.Length > max || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)));

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} YouTube links of the former OAuth client could not be marked; each is marked at its next use")]
    private static partial void LogUnmarked(ILogger logger, int count);
}
