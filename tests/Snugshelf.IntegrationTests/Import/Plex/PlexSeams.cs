using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>
/// The only place that knows how the host reaches Plex and what depends on where the Plex code lives: the named HTTP
/// client, the wait between two tries, the stored client identifier, a log text and the
/// codes of the self-import. Everything else checks behaviour through HTTP, stored data and the requests of the fake.
/// </summary>
internal static class PlexSeams
{
    /// <summary>The stored type of a Plex source, also the <c>{type}</c> of the self-import paths.</summary>
    public const string Type = "plex";

    public const string AddonId = "snugshelf.plex";

    public const string RateLimited = "import.source_rate_limited";
    public const string SignInExpired = "import.sign_in_expired";
    public const string SignInNotFound = "import.sign_in_not_found";
    public const string ServerNotConfigured = "import.server_not_configured";
    public const string AccountMappedElsewhere = "import.account_mapped_elsewhere";
    public const string AccountSkipped = "import.account_skipped";
    public const string AccountNotOnServer = "import.account_not_on_server";

    /// <summary>Part of the warning when plex.tv gives no server tokens.</summary>
    public const string PlexTvUnavailableLog = "plex.tv did not give the server tokens";

    private const string ClientIdentifierKey = "client-identifier";

    /// <summary>Every request to Plex and plex.tv goes to <paramref name="handler"/>, without a wait between two tries.</summary>
    public static void Use(IServiceCollection services, Func<HttpMessageHandler> handler)
    {
        services.AddHttpClient(TestFirstPartyClients.Plex).ConfigurePrimaryHttpMessageHandler(handler);
        services.AddSingleton(new TestHostSetting("Addons:snugshelf.plex:retry-delay", "00:00:00"));
    }

    /// <summary>The client identifier the server keeps for plex.tv, <c>null</c> before the first sign-in.</summary>
    public static async Task<string?> StoredClientIdentifierAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var stored = await db.AddonData.AsNoTracking().Where(d => d.AddonId == AddonId && d.Key == ClientIdentifierKey).ToListAsync(cancellationToken);
        return stored.Count == 0 ? null : JsonSerializer.Deserialize<string>(stored.Single().Value);
    }
}
