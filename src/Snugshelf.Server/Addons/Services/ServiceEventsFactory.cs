using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Integrations.Managers;

namespace Snugshelf.Server.Addons.Services;

/// <summary>
/// The host's <see cref="IServiceEventsFactory"/> (decision 9). An event counts only for a service row of the bound addon
/// that has the point and whose kind the addon registers for it at this start; everything else is ignored. The contract's
/// events are synchronous, so the row and library lookups are synchronous reads.
/// </summary>
public sealed partial class ServiceEventsFactory(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IMediaManagerRegistry managers,
    IRequestBackendRegistry backends,
    ILibraryTypeRegistry libraryTypes,
    ManagerScanDebouncer debouncer,
    IRequestSync requestSync,
    IHoldingsSync holdingsSync,
    ILogger<ServiceEventsFactory> logger) : IServiceEventsFactory
{
    public AddonServiceEvents For(string addonId)
    {
        ArgumentException.ThrowIfNullOrEmpty(addonId);
        return new AddonServiceEvents(addonId, new MediaManagerEvents(this, addonId), new RequestBackendEvents(this, addonId));
    }

    /// <summary>The kind of the row <paramref name="serviceId"/> of <paramref name="addonId"/> when it serves <paramref name="registry"/>'s point.</summary>
    private ServicePointInfo? Registration(IServicePointRegistry registry, string addonId, Guid serviceId)
    {
        using var db = contexts.CreateDbContext();
        var row = db.ExternalServices.AsNoTracking().Where(s => s.Id == serviceId && s.AddonId == addonId)
            .Select(s => new { s.Kind, s.Points }).SingleOrDefault();
        if (row is null || !ServicePoints.Has(row.Points, registry.Point))
        {
            LogIgnoredService(logger, addonId, serviceId, registry.Point);
            return null;
        }
        return registry.Find(addonId, row.Kind);
    }

    private void FoldersChanged(string addonId, Guid serviceId, IReadOnlyList<string>? localFolders)
    {
        var folders = (localFolders ?? []).Where(f => f is not null).ToList();
        if (folders.Count == 0 || Registration(managers, addonId, serviceId) is not { } info)
            return;
        var libraries = LibraryFolders(info.ContentKinds.ToHashSet(StringComparer.Ordinal));
        foreach (var folder in folders)
        {
            var local = LocalPaths.NormalizeLocal(folder);
            var library = local is null ? null : libraries.Where(l => LocalPaths.IsUnder(local, l.Folder)).Select(l => (Guid?)l.LibraryId).FirstOrDefault();
            if (library is { } libraryId)
                debouncer.Add(libraryId, local!);
            else
                LogIgnoredFolder(logger, addonId, serviceId);
        }
    }

    /// <summary>Folders of libraries without <c>DeletingAt</c> whose type has one of <paramref name="contentKinds"/>, by library id.</summary>
    private List<(Guid LibraryId, string Folder)> LibraryFolders(IReadOnlySet<string> contentKinds)
    {
        using var db = contexts.CreateDbContext();
        var libraries = db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null).Select(l => new { l.Id, l.Type }).ToList()
            .Where(l => libraryTypes.ContentKindOf(l.Type) is { } kind && contentKinds.Contains(ExternalContentKinds.ToKey(kind)))
            .Select(l => l.Id).ToList();
        if (libraries.Count == 0)
            return [];
        var folders = db.LibraryFolders.AsNoTracking().Where(f => libraries.Contains(f.LibraryId)).Select(f => new { f.LibraryId, f.Path }).ToList();
        return [.. folders.OrderBy(f => f.LibraryId).ThenBy(f => f.Path, StringComparer.Ordinal).Select(f => (f.LibraryId, f.Path))];
    }

    private void QueueChanged(string addonId, Guid serviceId)
    {
        if (Registration(backends, addonId, serviceId) is not null)
            requestSync.Trigger();
    }

    private void HoldingsChanged(string addonId, Guid serviceId)
    {
        if (Registration(backends, addonId, serviceId) is not null)
            holdingsSync.Trigger();
    }

    private sealed class MediaManagerEvents(ServiceEventsFactory factory, string addonId) : IMediaManagerEvents
    {
        public void FoldersChanged(Guid serviceId, IReadOnlyList<string> localFolders) => factory.FoldersChanged(addonId, serviceId, localFolders);
    }

    private sealed class RequestBackendEvents(ServiceEventsFactory factory, string addonId) : IRequestBackendEvents
    {
        public void QueueChanged(Guid serviceId) => factory.QueueChanged(addonId, serviceId);

        public void HoldingsChanged(Guid serviceId) => factory.HoldingsChanged(addonId, serviceId);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Service event of addon {AddonId}: service {ServiceId} is not one of its {Point} rows, ignored")]
    private static partial void LogIgnoredService(ILogger logger, string addonId, Guid serviceId, string point);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Folder change of addon {AddonId}, service {ServiceId}: folder outside every library of its content kinds, ignored")]
    private static partial void LogIgnoredFolder(ILogger logger, string addonId, Guid serviceId);
}
