using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Import;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Import.Export;
using Snugshelf.Import.Matching;
using Snugshelf.Import.Plex;
using Snugshelf.Import.Rematch;
using Snugshelf.Import.Runs;
using Snugshelf.Import.Sources;
using Snugshelf.Import.Sources.Jobs;
using Snugshelf.Import.Sync;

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
        services.AddSingleton<IHistorySync, HistorySync>();
        services.AddSingleton<IHousekeepingStep, ImportRunRetentionStep>();
        // m35-merge: Matcher transient (Cache der Bibliothek je Lauf), Lauf-Optionen per DI überschreibbar (Tests).
        services.AddTransient<IImportMatcher, ImportMatcher>();
        services.AddSingleton<IJobHandler, ImportRunJob>();
        services.AddSingleton<IModuleJobRecovery, ImportRunRecovery>();
        services.AddSingleton(new ImportRunOptions());
        services.AddSingleton<ImportRecordUpdater>();
        services.AddSingleton<ImportRunService>();
        services.AddSingleton<ImportScheduleService>();
        services.AddHostedService(sp => sp.GetRequiredService<ImportScheduleService>());
        services.AddSingleton<ImportSourceConnections>();
        // m35-sources: Quellen-Dienst, Export, Jobs import-purge, cleanup-import-orphans, rebuild-playcounts.
        services.AddSingleton<IJobHandler, CleanupImportOrphansJobHandler>();
        services.AddSingleton<IJobHandler, ImportPurgeJobHandler>();
        services.AddSingleton<ImportSourceService>();
        services.AddSingleton<IJobHandler, RebuildPlayCountsJobHandler>();
        services.AddSingleton<ISourceInstanceGuard, SourceInstanceGuard>();
        services.AddSnugshelfPlexSource();
        // Nur für E2E, sichtbar erst mit Import:TestSource=true (WatchHistorySources, D103).
        services.AddSingleton<IWatchHistorySource, Testing.TestWatchHistorySource>();
        services.AddSingleton<UserExporter>();
        services.AddSingleton<WatchHistorySources>();
        // m35-rematch: Job import-rematch, Abo auf ItemIdentityChanged, manuelle Zuordnung.
        services.AddSingleton<IJobHandler, ImportRematchJob>();
        services.AddSingleton<ImportMatchService>();
        services.AddHostedService<ItemIdentitySubscriber>();
        // Feedback I (D155 (h)): watchlists, invitation profiles, self-import.
        services.AddSingleton<Watchlists.SourceCapabilities>();
        services.AddSingleton<Watchlists.WatchlistApplier>();
        services.AddSingleton<SelfImport.SelfImportSessions>();
        services.AddSingleton<SelfImport.PlaylistImporter>();
        services.AddSingleton<SelfImport.SelfImportService>();
        return services;
    }
}
