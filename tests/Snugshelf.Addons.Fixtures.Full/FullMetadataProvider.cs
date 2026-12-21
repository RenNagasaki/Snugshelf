using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The behaviour of <c>fullmeta</c> and <c>fullfiles</c> (only <see cref="FilesThrows"/>), a singleton of the addon. A test marks the refresh transaction open through
/// <see cref="IObserver{T}"/> of <see cref="bool"/> (a type both load contexts share); calls made while it is open are
/// counted apart, so a test can show that no provider call runs inside a core transaction.
/// </summary>
public sealed class FullMetaState : IObserver<bool>
{
    public const string Normal = "normal";
    public const string Throws = "throws";
    public const string Outage = "outage";
    public const string Slow = "slow";
    public const string Inactive = "inactive";
    public const string FilesThrows = "files-throws";

    public static IReadOnlySet<string> Modes { get; } = new HashSet<string>(StringComparer.Ordinal) { Normal, Throws, Outage, Slow, Inactive, FilesThrows };

    private int _calls;
    private int _callsInTransaction;
    private volatile bool _transactionOpen;

    public string Mode { get; set; } = Normal;

    public int Calls => Volatile.Read(ref _calls);

    public int CallsInTransaction => Volatile.Read(ref _callsInTransaction);

    public void Count()
    {
        Interlocked.Increment(ref _calls);
        if (_transactionOpen)
            Interlocked.Increment(ref _callsInTransaction);
    }

    public void OnNext(bool value) => _transactionOpen = value;

    public void OnCompleted() => _transactionOpen = false;

    public void OnError(Exception error) => _transactionOpen = false;
}

/// <summary>
/// The metadata provider <c>fullmeta</c> (contract 1.4.0) for movies: always fills <c>Tags</c> and <c>Rating</c>, and a
/// summary only for titles it knows (<see cref="Known"/>). The mode set through <c>POST meta-mode/{mode}</c> makes every
/// call throw, report an outage, wait on the injected clock past the host's limit, or the provider inactive.
/// </summary>
public sealed class FullMetadataProvider(FullMetaState state, TimeProvider time) : IMetadataProvider
{
    public const string Id = "fullmeta";
    public const string Tag = "full-tag";
    public const int Rating = 77;
    public const string Summary = "Summary from fullmeta.";

    /// <summary>Titles <c>fullmeta</c> knows, by lower-case title.</summary>
    public static IReadOnlyDictionary<string, string> Known { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["The Matrix"] = "matrix",
    };

    public IReadOnlyList<string> Kinds { get; } = ["movie"];

    public bool IsActive => state.Mode != FullMetaState.Inactive;

    public async Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await BehaveAsync(cancellationToken);
        return Known.TryGetValue(query.Title, out var key) ? new MetadataMatch(key, true) : null;
    }

    public async Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await BehaveAsync(cancellationToken);
        var known = query.OwnKey is { } key && Known.Values.Contains(key, StringComparer.Ordinal);
        return new MetadataResult { Tags = [Tag], Rating = Rating, Summary = known ? Summary : null };
    }

    private async Task BehaveAsync(CancellationToken cancellationToken)
    {
        state.Count();
        switch (state.Mode)
        {
            case FullMetaState.Throws:
                throw new InvalidOperationException("fullmeta is switched to fail.");
            case FullMetaState.Outage:
                throw new ProviderUnavailableException("fullmeta is switched to an outage.");
            case FullMetaState.Slow:
                await Task.Delay(TimeSpan.FromMinutes(5), time, cancellationToken);
                break;
        }
    }

    internal static void Register(IAddonBuilder builder)
    {
        builder.Services.AddSingleton<FullMetaState>();
        builder.Services.AddSingleton<IObserver<bool>>(sp => sp.GetRequiredService<FullMetaState>());
        builder.AddMetadataProvider<FullMetadataProvider>(Id);
        builder.MapPost("meta-mode/{mode}", AddonEndpointPolicy.Admin, AddonRateLimit.Api, SetModeAsync, "meta-mode");
        builder.MapGet("meta-calls", AddonEndpointPolicy.Admin, AddonRateLimit.Api, GetCallsAsync, "meta-calls").Produces<MetaCalls>();
    }

    private static Task<AddonResult> SetModeAsync(AddonRequest request)
    {
        var mode = request.RouteValues["mode"];
        if (!FullMetaState.Modes.Contains(mode))
            return Task.FromResult(AddonResult.Problem("meta_mode_unknown", 400, $"Mode '{mode}' is none of {string.Join(", ", FullMetaState.Modes.Order(StringComparer.Ordinal))}."));
        request.Services.GetRequiredService<FullMetaState>().Mode = mode;
        return Task.FromResult(AddonResult.NoContent());
    }

    private static Task<AddonResult> GetCallsAsync(AddonRequest request)
    {
        var state = request.Services.GetRequiredService<FullMetaState>();
        return Task.FromResult(AddonResult.Json(new MetaCalls(state.Mode, state.Calls, state.CallsInTransaction)));
    }
}

/// <summary>The body of <c>GET meta-calls</c>.</summary>
public sealed record MetaCalls(string Mode, int Calls, int CallsInTransaction);
