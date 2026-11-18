using Snugshelf.Server.Api;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Startup;

/// <summary>
/// Startschritte 1 bis 3 (ARCHITECTURE §9, D54) auf dem gebauten Host, vor dem Öffnen des Ports (Schritt 16).
/// Die Schritte 4 bis 15 kommen mit ihren Meilensteinen dazu (DB ab T6). Gibt <see cref="ExitCodes.Ok"/> oder den Abbruch-Code.
/// </summary>
public static partial class StartupSequence
{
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Snugshelf {Version} starting (time zone {TimeZone}, port {Port})")]
    private static partial void LogStarting(ILogger logger, string version, string timeZone, int port);
}
