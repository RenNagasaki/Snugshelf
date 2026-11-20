using Snugshelf.Core.Data;
using Snugshelf.Server.Api;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Database;
using Snugshelf.Server.Http;
using Snugshelf.Server.Keys;

namespace Snugshelf.Server.Startup;

/// <summary>
/// Startschritte 1 bis 6, 8 samt Schlüsseln, 13 und 14 (ARCHITECTURE §9, D54) auf dem gebauten Host, vor dem Öffnen des Ports (Schritt 16).
/// Die DB-Schritte liegen in <see cref="DatabaseStartup"/> (auch für die CLI), Schritt 7 und 9 bis 12 kommen mit ihren
/// Meilensteinen. Gibt <see cref="ExitCodes.Ok"/> oder den Abbruch-Code.
/// </summary>
public static partial class StartupSequence
{
    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var code = RunPreflight(services);
        if (code != ExitCodes.Ok)
            return code;

        // 4) bis 6) und 8): Datenbank. Den Start-Lock hält der Host danach bis zum Ende, InstanceLockMonitor prüft ihn.
        var settings = services.GetRequiredService<Snugshelf.Core.Configuration.SnugshelfSettings>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Snugshelf.Startup");
        var mode = settings.Database.AutoMigrate ? DatabaseStartupMode.Server : DatabaseStartupMode.ServerWithoutAutoMigrate;
        code = await DatabaseProviders.CreateStartup(services, logger).RunAsync(mode, cancellationToken: cancellationToken).ConfigureAwait(false);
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

        // 10) Jobs, die beim letzten Ende noch liefen, auf Interrupted (M1). 9) (Restore-Nachlauf) kommt mit dem Plan backup davor.
        await Jobs.JobStartup.InterruptRunningAsync(
            services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<Snugshelf.Data.SnugshelfDbContext>>(),
            services.GetRequiredService<TimeProvider>(), cancellationToken).ConfigureAwait(false);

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

        // 15) Job-Scheduler und Timer starten mit dem Host, der Scheduler wartet auf dieses Signal.
        services.GetRequiredService<StartupCompletion>().MarkCompleted();
        return ExitCodes.Ok;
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

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup aborted: {Error}")]
    private static partial void LogKeysUnusable(ILogger logger, Exception exception, string error);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup aborted: {Error}")]
    private static partial void LogCertificateUnusable(ILogger logger, Exception exception, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Snugshelf {Version} starting (time zone {TimeZone}, port {Port})")]
    private static partial void LogStarting(ILogger logger, string version, string timeZone, int port);
}
