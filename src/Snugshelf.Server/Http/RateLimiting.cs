using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Configuration;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Configuration;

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
/// Grenzen der Policies. Standard und Einstellung: <c>Http:RateLimits:&lt;Policy&gt;:PermitLimit</c> (D69, §9), die
/// Standardwerte stehen nur in <see cref="RateLimitSettings"/>. Das Fenster bleibt fest bei einer Minute.
/// Tests setzen die Werte weiterhin per <c>services.Configure</c> (nach der Einstellung, also mit Vorrang).
/// </summary>
public sealed class RateLimitOptions
{
    private static readonly RateLimitSettings Defaults = new();

    public RateLimitWindow Auth { get; set; } = new() { PermitLimit = Defaults.Auth.PermitLimit };

    public RateLimitWindow Api { get; set; } = new() { PermitLimit = Defaults.Api.PermitLimit };

    /// <summary>HLS-Segmente, Range-Abrufe und Bilder eines Rasters kommen in Schüben.</summary>
    public RateLimitWindow Media { get; set; } = new() { PermitLimit = Defaults.Media.PermitLimit };

    public RateLimitWindow Hooks { get; set; } = new() { PermitLimit = Defaults.Hooks.PermitLimit };

    /// <summary>Sofortsuche: ein Request je Tastendruck nach kurzer Pause im Client.</summary>
    public RateLimitWindow Search { get; set; } = new() { PermitLimit = Defaults.Search.PermitLimit };

    /// <summary>Übernimmt die Grenzen aus den Einstellungen.</summary>
    internal void Apply(RateLimitSettings settings)
    {
        Auth.PermitLimit = settings.Auth.PermitLimit;
        Api.PermitLimit = settings.Api.PermitLimit;
        Media.PermitLimit = settings.Media.PermitLimit;
        Hooks.PermitLimit = settings.Hooks.PermitLimit;
        Search.PermitLimit = settings.Search.PermitLimit;
    }
}

public static class SnugshelfRateLimiting
{
    public static IServiceCollection AddSnugshelfRateLimiting(this IServiceCollection services)
    {
        // Über SettingsLoadResult, und nur wenn registriert: Der OpenAPI-Export baut die Pipeline ohne gültige
        // Einstellungen, schlanke Test-Hosts ganz ohne. Dann gelten die Standardwerte.
        services.AddOptions<RateLimitOptions>()
            .Configure<IServiceProvider>((o, sp) =>
            {
                if (sp.GetService<SettingsLoadResult>()?.Settings is { } settings)
                    o.Apply(settings.Http.RateLimits);
            });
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
