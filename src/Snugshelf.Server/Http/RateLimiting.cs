using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Problems;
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

    /// <summary>Reports of reviews and recommendation notes (VIEWS.md 8.2), per user, with a window of one hour.</summary>
    public const string Report = "report";

    public static readonly IReadOnlyList<string> All = [Auth, Api, Media, Hooks, Search, Report];
}

/// <summary>Ein festes Fenster: höchstens <see cref="PermitLimit"/> Requests je <see cref="Window"/> und Partition.</summary>
public sealed class RateLimitWindow
{
    public int PermitLimit { get; set; }

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Grenzen der Policies. Standard und Einstellung: <c>Http:RateLimits:&lt;Policy&gt;:PermitLimit</c> (D69, §9), die
/// Standardwerte stehen nur in <see cref="RateLimitSettings"/>. Das Fenster bleibt fest bei einer Minute, nur
/// <see cref="Report"/> zählt je Stunde.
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

    /// <summary>A report raises an admin notice; an hour keeps a flood of reports from one user small.</summary>
    public RateLimitWindow Report { get; set; } = new() { PermitLimit = Defaults.Report.PermitLimit, Window = TimeSpan.FromHours(1) };

    /// <summary>Übernimmt die Grenzen aus den Einstellungen.</summary>
    internal void Apply(RateLimitSettings settings)
    {
        Auth.PermitLimit = settings.Auth.PermitLimit;
        Api.PermitLimit = settings.Api.PermitLimit;
        Media.PermitLimit = settings.Media.PermitLimit;
        Hooks.PermitLimit = settings.Hooks.PermitLimit;
        Search.PermitLimit = settings.Search.PermitLimit;
        Report.PermitLimit = settings.Report.PermitLimit;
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
        // By type, so the host's container owns the limiter and its timer ends with the host.
        services.AddSingleton<SnugshelfRateLimiter>();
        return services;
    }

    /// <summary>User aus <c>sub</c>, sonst die Adresse. Nach der Anmeldung, also hinter <c>UseAuthentication</c>.</summary>
    internal static string UserOrAddress(HttpContext context) =>
        SnugshelfClaims.UserId(context.User) is { } id
            ? "user:" + id.ToString("N")
            : "ip:" + NetworkPolicy.PartitionKey(context.Connection.RemoteIpAddress);

    internal static string Address(HttpContext context) => "ip:" + NetworkPolicy.PartitionKey(context.Connection.RemoteIpAddress);

    /// <summary>429 als problem+json mit <c>code</c> und <c>Retry-After</c> in Sekunden, <c>detail</c> in the header language.</summary>
    internal static async Task RejectAsync(HttpContext context, RateLimitLease lease)
    {
        ProblemLanguage.UseHeaderOnly(context);
        if (!lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            await ApiProblem.WriteAsync(context, StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyRequests, "Too many requests.").ConfigureAwait(false);
            return;
        }
        ApiProblem.SetRetryAfter(context.Response, retryAfter);
        await ApiProblem.WriteAsync(context, StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyRequests, "Too many requests.",
            text: ProblemText.Of("problems.request.rate_limited.retry_after", ("seconds", ApiProblem.RetryAfterSeconds(retryAfter)))).ConfigureAwait(false);
    }
}

/// <summary>
/// The partitioned fixed windows of the policies in <see cref="RateLimitPolicies"/> (ARCHITECTURE section 11). A
/// singleton of the host's container: disposing the host disposes the limiters and ends their replenishment timers.
/// Not the framework rate-limiting middleware: it builds a limiter of its own that it never disposes, and that timer
/// would keep every stopped host alive.
/// </summary>
public sealed class SnugshelfRateLimiter : IAsyncDisposable, IDisposable
{
    private readonly Dictionary<string, PartitionedRateLimiter<HttpContext>> _policies;
    private int _disposed;

    public SnugshelfRateLimiter(IOptions<RateLimitOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var l = options.Value;
        _policies = new(StringComparer.Ordinal)
        {
            [RateLimitPolicies.Auth] = Fixed(SnugshelfRateLimiting.Address, l.Auth),
            [RateLimitPolicies.Api] = Fixed(SnugshelfRateLimiting.UserOrAddress, l.Api),
            [RateLimitPolicies.Media] = Fixed(SnugshelfRateLimiting.UserOrAddress, l.Media),
            [RateLimitPolicies.Hooks] = Fixed(SnugshelfRateLimiting.Address, l.Hooks),
            [RateLimitPolicies.Search] = Fixed(SnugshelfRateLimiting.UserOrAddress, l.Search),
            [RateLimitPolicies.Report] = Fixed(SnugshelfRateLimiting.UserOrAddress, l.Report),
        };
    }

    /// <summary>
    /// A lease of <paramref name="policy"/> for the request, or null once the limiter is disposed (a request during
    /// shutdown). An unknown policy throws, so a misnamed endpoint never runs without a limit.
    /// </summary>
    public RateLimitLease? TryAcquire(HttpContext context, string policy)
    {
        if (!_policies.TryGetValue(policy, out var limiter))
            throw new InvalidOperationException($"No rate-limit policy named '{policy}' exists.");
        if (Volatile.Read(ref _disposed) != 0)
            return null;
        try
        {
            return limiter.AttemptAcquire(context);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        foreach (var limiter in _policies.Values)
            limiter.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        foreach (var limiter in _policies.Values)
            await limiter.DisposeAsync().ConfigureAwait(false);
    }

    private static PartitionedRateLimiter<HttpContext> Fixed(Func<HttpContext, string> partitionKey, RateLimitWindow window) =>
        PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(partitionKey(context), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = window.PermitLimit,
                Window = window.Window,
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
}
