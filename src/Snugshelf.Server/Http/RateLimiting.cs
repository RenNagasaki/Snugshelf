using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Http;

/// <summary>Namen der Rate-Limit-Policies (§11). Ein Endpunkt wählt seine über <c>RequireRateLimiting</c>.</summary>
public static class RateLimitPolicies
{
    /// <summary>Strikt, je IP: Login, Passwort- und Code-Prüfungen, <c>/setup</c> (D18, D42).</summary>
    public const string Auth = "auth";

    /// <summary>Standard der API-Gruppe, je angemeldetem User, sonst je IP.</summary>
    public const string Api = "api";

    /// <summary>Großzügig, je User bzw. IP: Segmente, Range-Abrufe, Bilder.</summary>
    public const string Media = "media";

    /// <summary>Webhooks der *arr-Instanzen, je IP.</summary>
    public const string Hooks = "hooks";

    /// <summary>Sofortsuche, je User bzw. IP.</summary>
    public const string Search = "search";

    public static readonly IReadOnlyList<string> All = [Auth, Api, Media, Hooks, Search];
}

/// <summary>Ein festes Fenster: höchstens <see cref="PermitLimit"/> Requests je <see cref="Window"/> und Partition.</summary>
public sealed class RateLimitWindow
{
    public int PermitLimit { get; set; }

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Grenzen der Policies. Keine Einstellung in §9: Die Werte sind so gewählt, dass normale Clients sie nie erreichen.
/// Tests setzen sie per <c>services.Configure</c> herab.
/// </summary>
public sealed class RateLimitOptions
{
    public RateLimitWindow Auth { get; set; } = new() { PermitLimit = 10 };

    public RateLimitWindow Api { get; set; } = new() { PermitLimit = 300 };

    /// <summary>HLS-Segmente, Range-Abrufe und Bilder eines Rasters kommen in Schüben.</summary>
    public RateLimitWindow Media { get; set; } = new() { PermitLimit = 3000 };

    public RateLimitWindow Hooks { get; set; } = new() { PermitLimit = 60 };

    /// <summary>Sofortsuche: ein Request je Tastendruck nach kurzer Pause im Client.</summary>
    public RateLimitWindow Search { get; set; } = new() { PermitLimit = 120 };
}

public static class SnugshelfRateLimiting
{
    public static IServiceCollection AddSnugshelfRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<RateLimitOptions>();
        services.AddSingleton<IConfigureOptions<RateLimiterOptions>, ConfigureRateLimiter>();
        services.AddRateLimiter(_ => { });
        return services;
    }

    /// <summary>User aus <c>sub</c>, sonst die Adresse. Nach der Anmeldung, also hinter <c>UseAuthentication</c>.</summary>
    internal static string UserOrAddress(HttpContext context) =>
        SnugshelfClaims.UserId(context.User) is { } id
            ? "user:" + id.ToString("N")
            : "ip:" + NetworkPolicy.PartitionKey(context.Connection.RemoteIpAddress);

    internal static string Address(HttpContext context) => "ip:" + NetworkPolicy.PartitionKey(context.Connection.RemoteIpAddress);

    private sealed class ConfigureRateLimiter(IOptions<RateLimitOptions> limits) : IConfigureOptions<RateLimiterOptions>
    {
        public void Configure(RateLimiterOptions options)
        {
            var l = limits.Value;
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(RateLimitPolicies.Auth, c => Fixed(Address(c), l.Auth));
            options.AddPolicy(RateLimitPolicies.Api, c => Fixed(UserOrAddress(c), l.Api));
            options.AddPolicy(RateLimitPolicies.Media, c => Fixed(UserOrAddress(c), l.Media));
            options.AddPolicy(RateLimitPolicies.Hooks, c => Fixed(Address(c), l.Hooks));
            options.AddPolicy(RateLimitPolicies.Search, c => Fixed(UserOrAddress(c), l.Search));
            options.OnRejected = OnRejectedAsync;
        }

        private static RateLimitPartition<string> Fixed(string key, RateLimitWindow window) =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = window.PermitLimit,
                Window = window.Window,
                QueueLimit = 0,
                AutoReplenishment = true,
            });
    }

    /// <summary>429 als problem+json mit <c>code</c> und <c>Retry-After</c> in Sekunden.</summary>
    private static async ValueTask OnRejectedAsync(OnRejectedContext rejected, CancellationToken cancellationToken)
    {
        var context = rejected.HttpContext;
        if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            ApiProblem.SetRetryAfter(context.Response, retryAfter);
        await ApiProblem.WriteAsync(context, StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyRequests, "Too many requests.").ConfigureAwait(false);
    }
}
