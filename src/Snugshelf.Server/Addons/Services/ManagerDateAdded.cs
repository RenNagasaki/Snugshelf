using Snugshelf.Integrations.Registries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;

namespace Snugshelf.Server.Addons.Services;

/// <summary>
/// <see cref="IManagerDateAdded"/> through the media manager registry (D145, decision 13): one service snapshot per
/// lookup, then every available manager of the content kind with at least one of its service rows, in registry order.
/// A manager without dates, an implausible date and a failing built-in add nothing; an addon manager runs guarded
/// (<c>IMediaManagers</c>), so its failure already answers as no dates.
/// </summary>
public sealed partial class ManagerDateAdded(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IMediaManagerRegistry registry,
    IMediaManagers managers,
    IServiceSnapshots snapshots,
    TimeProvider time,
    ILogger<ManagerDateAdded> logger) : IManagerDateAdded
{
    public async Task<IReadOnlyDictionary<string, ManagerDate>> GetByPathAsync(
        ContentKind content, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(libraryFolders);
        var result = new Dictionary<string, ManagerDate>(StringComparer.Ordinal);
        if (libraryFolders.Count == 0)
            return result;
        var contentKind = ExternalContentKinds.ToKey(content);
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        var serving = registry.Available(snapshot).Where(i => i.ContentKinds.Contains(contentKind, StringComparer.Ordinal)).ToList();
        if (serving.Count == 0)
            return result;

        var rows = await LoadRowsAsync(serving, cancellationToken).ConfigureAwait(false);
        foreach (var info in serving)
        {
            var services = rows.Where(r => r.AddonId == info.AddonId && r.Kind == info.Kind).Select(ServiceRecords.Of).ToList();
            if (services.Count == 0 || managers.For(info.AddonId, info.Kind) is not { } manager)
                continue;
            IReadOnlyDictionary<string, DateTimeOffset>? dates;
            try
            {
                dates = await manager.GetDateAddedAsync(services, contentKind, libraryFolders, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogManagerFailed(logger, e, info.Kind, info.AddonId);
                continue;
            }
            if (dates is not null)
                Merge(result, dates, info.AddonId);
        }
        return result;
    }

    private void Merge(Dictionary<string, ManagerDate> result, IReadOnlyDictionary<string, DateTimeOffset> dates, string addonId)
    {
        var now = time.GetUtcNow();
        foreach (var (path, at) in dates)
        {
            if (!AddedAtRules.IsPlausible(at, now))
                continue;
            if (!result.TryGetValue(path, out var known) || at < known.At)
                result[path] = new ManagerDate(at, addonId);
        }
    }

    private async Task<List<ExternalService>> LoadRowsAsync(IReadOnlyList<ServicePointInfo> serving, CancellationToken cancellationToken)
    {
        var addonIds = serving.Select(i => i.AddonId).Distinct(StringComparer.Ordinal).ToList();
        var kinds = serving.Select(i => i.Kind).Distinct(StringComparer.Ordinal).ToList();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.ExternalServices.AsNoTracking()
            .Where(s => addonIds.Contains(s.AddonId) && kinds.Contains(s.Kind))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Where(r => ServicePoints.Has(r.Points, ServicePoints.MediaManager))
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Id)];
    }


    [LoggerMessage(Level = LogLevel.Warning, Message = "The date added of media manager '{Kind}' of {AddonId} failed, scanning without it")]
    private static partial void LogManagerFailed(ILogger logger, Exception exception, string kind, string addonId);
}

public static class ManagerDateAddedRegistration
{
    /// <summary>The scanner's date added through the media managers; idempotent.</summary>
    public static IServiceCollection AddManagerDateAdded(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IManagerDateAdded, ManagerDateAdded>();
        return services;
    }
}
