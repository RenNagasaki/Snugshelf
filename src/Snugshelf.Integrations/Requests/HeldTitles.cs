using Snugshelf.Integrations.Registries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Data.Requests;

namespace Snugshelf.Integrations.Requests;

/// <summary>
/// <see cref="IHeldTitles"/> over the request backends (D148, decisions 7 and 10 of plan <c>m8-ext-requests-managers</c>):
/// rows of <see cref="HoldingQueries"/> whose service is active in the <see cref="RequestBackendState"/>, whose content kind
/// is the title's and whose matching catalogue id row is the title's catalogue id or an alternate id of a provider the
/// service's backend declares for that content kind. The quality comes from the backend's
/// <see cref="IRequestBackend.HoldingQuality"/>; a row it cannot tell (<c>null</c> or any other value) is left out.
/// </summary>
public sealed class HeldTitles(RequestBackendStates states, IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time) : IHeldTitles
{
    public async Task<IReadOnlyDictionary<(DiscoverKind Kind, CatalogueId CatalogueId), IReadOnlyList<HeldTitle>>> HeldAsync(
        IReadOnlyCollection<(DiscoverKind Kind, CatalogueId CatalogueId)> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0)
            return new Dictionary<(DiscoverKind, CatalogueId), IReadOnlyList<HeldTitle>>();
        var state = await states.TakeStateAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await HeldAsync(db, state, keys, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<HeldTitle>> HeldForTitleAsync(
        DiscoverKind kind, CatalogueId catalogueId, IReadOnlyDictionary<string, string>? alternateIds, CancellationToken cancellationToken)
    {
        var state = await states.TakeStateAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await HeldForTitleAsync(db, state, kind, catalogueId, alternateIds, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><see cref="HeldAsync(IReadOnlyCollection{ValueTuple{DiscoverKind, CatalogueId}}, CancellationToken)"/> with the caller's context and backend state.</summary>
    internal async Task<IReadOnlyDictionary<(DiscoverKind Kind, CatalogueId CatalogueId), IReadOnlyList<HeldTitle>>> HeldAsync(
        SnugshelfDbContext db, RequestBackendState state, IReadOnlyCollection<(DiscoverKind Kind, CatalogueId CatalogueId)> keys,
        CancellationToken cancellationToken)
    {
        var wanted = keys.ToHashSet();
        var result = new Dictionary<(DiscoverKind, CatalogueId), IReadOnlyList<HeldTitle>>();
        if (!state.AnyActive || wanted.Count == 0)
            return result;
        var matches = (await HoldingQueries.MatchAsync(db, [.. wanted.Select(k => k.CatalogueId)], time.GetUtcNow(), cancellationToken).ConfigureAwait(false))
            .Where(m => state.ForService(m.Holding.ServiceId) is not null)
            .Select(m => (Match: m, Kind: KindOf(m.Holding)))
            .Where(m => m.Kind is { } kind && wanted.Contains((kind, m.Match.CatalogueId)))
            .ToList();
        var held = await QualityAsync(db, state, [.. matches.Select(m => m.Match.Holding)], cancellationToken).ConfigureAwait(false);
        foreach (var group in matches.Where(m => held.ContainsKey(m.Match.Holding.Id)).GroupBy(m => (m.Kind!.Value, m.Match.CatalogueId)))
            result[group.Key] = Ordered(group.Select(m => m.Match.Holding.Id).Distinct().Select(id => held[id]));
        return result;
    }

    /// <summary><see cref="HeldForTitleAsync(DiscoverKind, CatalogueId, IReadOnlyDictionary{string, string}?, CancellationToken)"/> with the caller's context and backend state.</summary>
    internal async Task<IReadOnlyList<HeldTitle>> HeldForTitleAsync(
        SnugshelfDbContext db, RequestBackendState state, DiscoverKind kind, CatalogueId catalogueId,
        IReadOnlyDictionary<string, string>? alternateIds, CancellationToken cancellationToken)
    {
        if (!state.AnyActive)
            return [];
        var alternates = new List<CatalogueId>();
        foreach (var (provider, value) in alternateIds ?? new Dictionary<string, string>())
        {
            if (!string.IsNullOrWhiteSpace(value) && CatalogueId.TryCreate(provider, value.Trim(), out var alternate) && alternate != catalogueId)
                alternates.Add(alternate);
        }
        var contentKind = RequestTargetKeys.ContentKindOf(kind);
        var rows = (await HoldingQueries.MatchAsync(db, [catalogueId, .. alternates], time.GetUtcNow(), cancellationToken).ConfigureAwait(false))
            .Where(m => m.Holding.ContentKind == contentKind && state.ForService(m.Holding.ServiceId) is { } backend
                && (m.CatalogueId == catalogueId
                    || backend.SupportFor(contentKind)?.AlternateProviderIds.Contains(m.CatalogueId.Provider, StringComparer.Ordinal) == true))
            .Select(m => m.Holding)
            .DistinctBy(h => h.Id)
            .ToList();
        var held = await QualityAsync(db, state, rows, cancellationToken).ConfigureAwait(false);
        return Ordered(held.Values);
    }

    private static DiscoverKind? KindOf(ExternalHolding row) =>
        ExternalContentKinds.TryParse(row.ContentKind, out var content) ? content.ToDiscoverKind() : null;

    private static List<HeldTitle> Ordered(IEnumerable<HeldTitle> titles) =>
        [.. titles.OrderBy(t => t.EntryKey, StringComparer.Ordinal).ThenBy(t => t.ServiceId)];

    private static async Task<Dictionary<Guid, HeldTitle>> QualityAsync(
        SnugshelfDbContext db, RequestBackendState state, IReadOnlyCollection<ExternalHolding> rows, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, HeldTitle>();
        if (rows.Count == 0)
            return result;
        var services = rows.Select(r => r.ServiceId).Distinct().ToList();
        var targets = (await HoldingQueries.TargetsAsync(db, services, cancellationToken).ConfigureAwait(false))
            .GroupBy(t => t.ServiceId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ServiceTargetRecord>)[.. g.Select(ServiceRecords.Of)]);
        var overrides = await HoldingQueries.UhdRequestOverridesAsync(db, services, cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            if (state.ForService(row.ServiceId) is not { } backend)
                continue;
            var quality = backend.Backend.HoldingQuality(new HoldingQualityInput(
                row.QualityKey, targets.GetValueOrDefault(row.ServiceId) ?? [], overrides.GetValueOrDefault(row.ServiceId) ?? []));
            bool? is4K = quality switch
            {
                ServiceRules.Uhd => true,
                ServiceRules.Standard => false,
                _ => null,
            };
            if (is4K is { } value)
                result[row.Id] = new HeldTitle(value, row.ServiceId, row.ExternalEntryKey, row.HeldSeasons);
        }
        return result;
    }
}

/// <summary>DI of <see cref="IHeldTitles"/>.</summary>
public static class HeldTitlesServices
{
    /// <summary>Needs <see cref="RequestBackendStates"/> (<c>AddRequestBackendStates</c>).</summary>
    public static IServiceCollection AddHeldTitles(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<HeldTitles>();
        services.AddSingleton<IHeldTitles>(sp => sp.GetRequiredService<HeldTitles>());
        return services;
    }
}
