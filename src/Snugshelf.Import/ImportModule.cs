using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Jobs;
using Snugshelf.Import.Export;
using Snugshelf.Import.Plex;
using Snugshelf.Import.Sources;
using Snugshelf.Import.Sources.Jobs;

namespace Snugshelf.Import;

/// <summary>
/// DI des Moduls <c>Import</c> (M3.5 Welle 0). Teilnehmer der harten Löschung und des Zusammenführens sowie der
/// Löschschritt liegen in <c>Data/Import</c> (Kontext und Transaktion des Aufrufers), registriert über
/// <c>AddSnugshelfItemPurge</c> bzw. <c>CoreUserDeletionSteps</c>. Andockstellen der Pläne, hier registrieren:
/// <list type="bullet">
/// <item><c>m35-plex</c>: <c>IWatchHistorySource</c> für <c>plex</c> in <c>Plex/</c>.</item>
/// <item><c>m35-merge</c>: <c>IImportMatcher</c>, Job <c>import-run</c>, <c>IHistorySync</c>, Zeitplan.</item>
/// <item><c>m35-sources</c>: Quellen-Dienst, Jobs <c>import-purge</c>, <c>cleanup-import-orphans</c>, <c>rebuild-playcounts</c>, Export.</item>
/// <item><c>m35-rematch</c> (Welle 2): Job <c>import-rematch</c>, Abo auf <c>ItemIdentityChanged</c>.</item>
/// </list>
/// Endpunkte in <c>Server/Api/Import*Endpoints</c>, <c>UserExportEndpoints</c>, <c>LibraryHistoryEndpoints</c>.
/// </summary>
public static class ImportModule
{
    public static IServiceCollection AddSnugshelfImport(this IServiceCollection services)
    {
        services.AddSingleton<ImportSourceConnections>();
        // m35-sources: Quellen-Dienst, Export, Jobs import-purge, cleanup-import-orphans, rebuild-playcounts.
        services.AddSingleton<IJobHandler, CleanupImportOrphansJobHandler>();
        services.AddSingleton<IJobHandler, ImportPurgeJobHandler>();
        services.AddSingleton<ImportSourceService>();
        services.AddSingleton<IJobHandler, RebuildPlayCountsJobHandler>();
        services.AddSingleton<ISourceInstanceGuard, SourceInstanceGuard>();
        services.AddSnugshelfPlexSource();
        services.AddSingleton<UserExporter>();
        services.AddSingleton<WatchHistorySources>();
        return services;
    }
}
