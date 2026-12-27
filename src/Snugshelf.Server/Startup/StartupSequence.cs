using Snugshelf.Core.Data;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Server.Api;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Backup;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Database;
using Snugshelf.Server.Http;
using Snugshelf.Server.Keys;

namespace Snugshelf.Server.Startup;

/// <summary>
/// Startschritte 1 bis 10, 13 und 14 (ARCHITECTURE §9, D54) auf dem gebauten Host, vor dem Öffnen des Ports (Schritt 16).
/// Die DB-Schritte 4 bis 8 liegen in <see cref="DatabaseStartup"/> (auch für die CLI), Schritt 9 in
/// <see cref="RestoreFollowUp"/>, 11 und 12 sind reservierte Plätze für <see cref="IStartupStep"/>s der Fachmodule (D63). Gibt <see cref="ExitCodes.Ok"/> oder den Abbruch-Code.
/// </summary>
public static partial class StartupSequence
{
    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var code = RunPreflight(services);
        if (code != ExitCodes.Ok)
            return code;

        // After 3) and before the database step: the first-party bundle the image ships (work package scope item 3). An
        // image built wrong stops here, before migrations and the pre-migration backup; the result is cached for 8a.
        code = await ReadFirstPartyBundleAsync(services, cancellationToken).ConfigureAwait(false);
        if (code != ExitCodes.Ok)
            return code;

        // 4) bis 8): Datenbank, vor einer Migration ein Backup. Den Start-Lock hält der Host danach bis zum Ende,
        // InstanceLockMonitor prüft ihn.
        var settings = services.GetRequiredService<Snugshelf.Core.Configuration.SnugshelfSettings>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Snugshelf.Startup");
        var mode = settings.Database.AutoMigrate ? DatabaseStartupMode.Server : DatabaseStartupMode.ServerWithoutAutoMigrate;
        var startup = new DatabaseStartup(
            services.GetRequiredService<Snugshelf.Data.IDatabaseProvider>(),
            services.GetRequiredService<IInstanceLock>(),
            services.GetRequiredService<Snugshelf.Data.DatabaseMigrator>(),
            services.GetRequiredService<ProviderLockFile>(),
            new LoggerStartupReporter(logger),
            async ct => (await services.GetRequiredService<BackupService>().CreateAsync(BackupArchiveKind.Backup, ct).ConfigureAwait(false)).Path);
        code = await startup.RunAsync(mode, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (code != ExitCodes.Ok)
            return code;
        services.GetRequiredService<InstanceLockHolder>().Set(services.GetRequiredService<IInstanceLock>());

        // Nach 8): Schlüssel laden bzw. beim ersten Start anlegen (T8). Erst unter dem Start-Lock, damit nie zwei
        // Instanzen zugleich neue Schlüssel schreiben.
        try
        {
            await services.GetRequiredService<KeyStore>().LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (KeyStoreException e)
        {
            LogKeysUnusable(logger, e, e.Message);
            return ExitCodes.KeysUnusable;
        }

        // 8a) Load addons (ADDONS.md 4.2): after the keys (secrets), before step 9, which runs the loaded addons'
        // restore follow-up steps. A failing addon is marked failed and never stops the start. Then the library types
        // and item kinds are frozen (D168), then the metadata and catalogue providers (D169), then the request backends and
        // media managers, whose service rows get their points reconciled (contract 1.5.0), then the import and feed
        // sources (contract 1.6.0); a crashing loader still freezes the built-ins.
        var libraryTypesValid = false;
        try
        {
            await services.GetRequiredService<Addons.Loading.IAddonLoader>().LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            libraryTypesValid = FreezeLibraryTypes(services, logger);
        }
        if (!libraryTypesValid)
            return ExitCodes.LibraryTypesInvalid;
        await services.GetRequiredService<Addons.Registries.ServicePointReconciliation>().RunAsync(cancellationToken).ConfigureAwait(false);

        // 9) Nachlauf einer Restore-Marke Ready (D52), in einer Transaktion, vor allen weiteren Schritten.
        await services.GetRequiredService<RestoreFollowUp>().RunAsync(cancellationToken).ConfigureAwait(false);

        // 10) Jobs, die beim letzten Ende noch liefen, auf Interrupted (M1).
        await Jobs.JobStartup.InterruptRunningAsync(
            services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<Snugshelf.Data.SnugshelfDbContext>>(),
            services.GetRequiredService<TimeProvider>(), cancellationToken).ConfigureAwait(false);

        // 11) Sessions (M3) und 12) cleanup-run (M4): Schritte der Fachmodule auf reservierten Plätzen (D63).
        await RunModuleStepsAsync(services.GetServices<IStartupStep>(), logger, cancellationToken).ConfigureAwait(false);

        // 13) Setup-Token erzeugen bzw. Admin per Env vorbelegen, nur solange es keinen Admin gibt (D18, §11, T10).
        code = await SetupBootstrap.RunAsync(services, cancellationToken).ConfigureAwait(false);
        if (code != ExitCodes.Ok)
            return code;

        // 14) Eigenes TLS-Zertifikat laden, falls Http:CertificatePath gesetzt ist (§11, T9). Vor Schritt 15 (Timer
        // certificate-check) und 16 (Port, Kestrel fragt das Zertifikat bei jedem Handshake ab).
        try
        {
            services.GetRequiredService<TlsCertificateStore>().Load();
        }
        catch (CertificateLoadException e)
        {
            LogCertificateUnusable(logger, e, e.Message);
            return ExitCodes.CertificateUnusable;
        }

        // 15) Job-Scheduler und Timer starten mit dem Host, der Scheduler wartet auf dieses Signal. The addon registries
        // are sealed first, so every addon endpoint, job kind and timer is fixed before any of them runs.
        services.GetRequiredService<Addons.Registries.AddonRegistry>().Seal();
        services.GetRequiredService<StartupCompletion>().MarkCompleted();
        return ExitCodes.Ok;
    }

    private static async Task<int> ReadFirstPartyBundleAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        try
        {
            await services.GetRequiredService<Addons.FirstParty.IFirstPartyBundle>().ReadAsync(cancellationToken).ConfigureAwait(false);
            return ExitCodes.Ok;
        }
        catch (Addons.FirstParty.FirstPartyBundleException e)
        {
            LogFirstPartyBundleInvalid(services.GetRequiredService<ILoggerFactory>().CreateLogger("Snugshelf.Startup"), e.File, e.Message);
            return ExitCodes.Config;
        }
    }

    private static bool FreezeLibraryTypes(IServiceProvider services, ILogger logger)
    {
        try
        {
            services.GetRequiredService<Addons.Registries.ContractLibraryTypes>().Freeze();
            services.GetRequiredService<Addons.Registries.ContractMetadataProviders>().Freeze();
            services.GetRequiredService<Addons.Registries.ContractCatalogueProviders>().Freeze();
            services.GetRequiredService<Addons.Registries.ContractServices>().Freeze();
            services.GetRequiredService<Addons.Registries.ContractImportSources>().Freeze();
            services.GetRequiredService<Addons.Registries.ContractFeedSources>().Freeze();
            return true;
        }
        catch (InvalidOperationException e)
        {
            LogLibraryTypesInvalid(logger, e, e.Message);
            return false;
        }
    }

    /// <summary>
    /// Startschritte der Fachmodule nach <see cref="IStartupStep.Slot"/>, im selben Platz nach <see cref="IStartupStep.Name"/>.
    /// Ein Platz außerhalb von <see cref="StartupSlots"/> ist ein Programmierfehler und bricht den Start ab.
    /// </summary>
    public static async Task RunModuleStepsAsync(IEnumerable<IStartupStep> steps, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var ordered = steps.OrderBy(s => s.Slot).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();
        if (ordered.FirstOrDefault(s => !StartupSlots.All.Contains(s.Slot)) is { } unknown)
            throw new InvalidOperationException($"Startup step '{unknown.Name}' uses slot {unknown.Slot}, which is not reserved (StartupSlots).");
        foreach (var step in ordered)
        {
            LogModuleStep(logger, step.Slot, step.Name);
            await step.RunAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Schritte 1 bis 3, ohne Datenbank.</summary>
    public static int RunPreflight(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Snugshelf.Startup");

        // 1) Konfiguration lesen und prüfen, Zeitzone (Serilog ist zu diesem Zeitpunkt schon eingerichtet).
        var result = services.GetRequiredService<SettingsLoadResult>();
        if (!result.IsValid)
        {
            foreach (var error in result.Errors)
                LogConfigurationError(logger, error);
            return ExitCodes.Config;
        }
        var settings = result.Settings!;
        var info = services.GetRequiredService<ISystemInfo>().Get();
        LogStarting(logger, info.Version, result.TimeZone!.Id, settings.Http.Port);

        // 2) Ordner schreibbar?
        var folderErrors = FolderAccessCheck.Check(
            [("Paths:Config", settings.Paths.Config), ("Paths:Cache", settings.Paths.Cache), ("Paths:Transcode", settings.Paths.Transcode)],
            UnixIdentity.Current());
        if (folderErrors.Count > 0)
        {
            foreach (var error in folderErrors)
                LogFolderError(logger, error);
            return ExitCodes.CannotCreate;
        }

        // 3) Verwaiste Transcode-Ordner löschen.
        TranscodeCleanup.Run(settings.Paths.Transcode, logger);
        return ExitCodes.Ok;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "Configuration error: {Error}")]
    private static partial void LogConfigurationError(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup aborted: {Error}")]
    private static partial void LogFolderError(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup aborted: first-party bundle file {File}: {Error}")]
    private static partial void LogFirstPartyBundleInvalid(ILogger logger, string file, string error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup aborted: {Error}")]
    private static partial void LogKeysUnusable(ILogger logger, Exception exception, string error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup aborted: {Error}")]
    private static partial void LogLibraryTypesInvalid(ILogger logger, Exception exception, string error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup aborted: {Error}")]
    private static partial void LogCertificateUnusable(ILogger logger, Exception exception, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Startup step {Slot}: {Name}")]
    private static partial void LogModuleStep(ILogger logger, int slot, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Snugshelf {Version} starting (time zone {TimeZone}, port {Port})")]
    private static partial void LogStarting(ILogger logger, string version, string timeZone, int port);
}
