using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Integrations.Registries;

namespace Snugshelf.Integrations.Requests;

/// <summary>
/// A request backend that serves now (ADDONS.md 9.2, decision 10): its addon is available, its kind registered at this start
/// and its <see cref="IRequestBackend.IsActive"/> holds; <see cref="Services"/> are its rows with the request-backend point.
/// </summary>
public sealed record ActiveRequestBackend(ServicePointInfo Info, IRequestBackend Backend, IReadOnlyDictionary<Guid, ServiceRecord> Services)
{
    /// <summary>The backend's catalogue support for <paramref name="contentKind"/>; <c>null</c> when it does not serve it.</summary>
    public ServiceCatalogueSupport? SupportFor(string contentKind) =>
        Info.ContentKinds.Contains(contentKind, StringComparer.Ordinal) ? Info.CatalogueSupport.FirstOrDefault(s => s.ContentKind == contentKind) : null;

    /// <summary>The backend takes titles of <paramref name="catalogueProvider"/> for <paramref name="contentKind"/>.</summary>
    public bool Serves(string contentKind, string catalogueProvider) =>
        SupportFor(contentKind)?.ProviderIds.Contains(catalogueProvider, StringComparer.Ordinal) == true;

    /// <summary>The first required alternate provider of <paramref name="contentKind"/> that <paramref name="alternateIds"/> lacks; <c>null</c> when none is missing.</summary>
    public string? MissingAlternate(string contentKind, IReadOnlyDictionary<string, string>? alternateIds) =>
        SupportFor(contentKind)?.RequiredAlternateProviderIds
            .FirstOrDefault(p => alternateIds is null || !alternateIds.TryGetValue(p, out var key) || string.IsNullOrWhiteSpace(key));
}

/// <summary>The active request backends of one moment; take one per operation and pass it on.</summary>
public sealed class RequestBackendState
{
    private readonly Dictionary<Guid, ActiveRequestBackend> _byService;

    public RequestBackendState(IReadOnlyList<ActiveRequestBackend> backends, RequestableTitles requestable)
    {
        ArgumentNullException.ThrowIfNull(backends);
        ArgumentNullException.ThrowIfNull(requestable);
        Backends = backends;
        Requestable = requestable;
        _byService = backends.SelectMany(b => b.Services.Keys.Select(id => (id, b))).ToDictionary(e => e.id, e => e.b);
    }

    public static RequestBackendState None { get; } = new([], RequestableTitles.None);

    /// <summary>In registry order.</summary>
    public IReadOnlyList<ActiveRequestBackend> Backends { get; }

    public RequestableTitles Requestable { get; }

    public bool AnyActive => Backends.Count > 0;

    /// <summary>The active backend of a service; <c>null</c> when the service is not active (or unknown).</summary>
    public ActiveRequestBackend? ForService(Guid serviceId) => _byService.GetValueOrDefault(serviceId);

    /// <summary>The service is active and its backend takes titles of <paramref name="catalogueProvider"/> for <paramref name="contentKind"/>.</summary>
    public bool Serves(Guid serviceId, string contentKind, string catalogueProvider) =>
        ForService(serviceId)?.Serves(contentKind, catalogueProvider) == true;
}

/// <summary>
/// Takes the <see cref="RequestBackendState"/>: one <see cref="IServiceSnapshots"/> read, the available registrations of
/// <see cref="IRequestBackendRegistry"/>, the service rows with their target counts, and per backend one
/// <see cref="IRequestBackend.IsActive"/> call with every service of its addon and kind (decision 15 for the built-in).
/// </summary>
public sealed class RequestBackendStates(
    IServiceSnapshots snapshots,
    IRequestBackendRegistry registry,
    IRequestBackends backends,
    IDbContextFactory<SnugshelfDbContext> contexts) : IRequestableTitleSnapshots
{
    public async Task<RequestBackendState> TakeStateAsync(CancellationToken cancellationToken)
    {
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        var available = registry.Available(snapshot);
        if (available.Count == 0)
            return RequestBackendState.None;

        List<ExternalService> rows;
        List<(Guid ServiceId, string ContentKind, string Quality, bool IsDefault)> targets;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            rows = await db.ExternalServices.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            targets = [.. (await db.ExternalServiceTargets.AsNoTracking().Select(t => new { t.ServiceId, t.ContentKind, t.Quality, t.IsDefault })
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(t => (t.ServiceId, t.ContentKind, t.Quality, t.IsDefault))];
        }

        var active = new List<ActiveRequestBackend>();
        foreach (var info in available)
        {
            if (backends.For(info.AddonId, info.Kind) is not { } backend)
                continue;
            var services = rows
                .Where(r => r.AddonId == info.AddonId && r.Kind == info.Kind && ServicePoints.Has(r.Points, ServicePoints.RequestBackend))
                .OrderBy(r => r.Id).ToList();
            var states = services.Select(s => new RequestServiceState(ServiceRecords.Of(s), targets.Where(t => t.ServiceId == s.Id)
                .GroupBy(t => t.ContentKind, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal))).ToList();
            if (backend.IsActive(states))
                active.Add(new ActiveRequestBackend(info, backend, states.ToDictionary(s => s.Service.Id, s => s.Service)));
        }

        var byService = active.SelectMany(b => b.Services.Keys.Select(id => (id, b))).ToDictionary(e => e.id, e => e.b);
        var defaults = targets
            .Where(t => t.IsDefault && byService.TryGetValue(t.ServiceId, out var backend) && backend.SupportFor(t.ContentKind) is not null)
            .Select(t => (t.ContentKind, t.Quality)).ToHashSet();
        var requestable = new RequestableTitles(active.Count > 0, [.. active.SelectMany(b => b.Info.CatalogueSupport)], defaults);
        return new RequestBackendState(active, requestable);
    }

    public async Task<RequestableTitles> TakeAsync(CancellationToken cancellationToken) =>
        (await TakeStateAsync(cancellationToken).ConfigureAwait(false)).Requestable;
}

/// <summary>DI of the request backend states (<see cref="IRequestableTitleSnapshots"/> for Discover and the views).</summary>
public static class RequestBackendStateServices
{
    /// <summary>Needs the host's <see cref="IServiceSnapshots"/>, <see cref="IRequestBackendRegistry"/> and <see cref="IRequestBackends"/>.</summary>
    public static IServiceCollection AddRequestBackendStates(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<RequestBackendStates>();
        services.AddSingleton<IRequestableTitleSnapshots>(sp => sp.GetRequiredService<RequestBackendStates>());
        return services;
    }
}
