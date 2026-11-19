using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Snugshelf.Server.Configuration;

namespace Snugshelf.Server.Logging;

/// <summary>
/// Serilog (ARCHITECTURE §9): JSON nach stdout, Datei in <c>{Paths:Config}/logs</c> mit täglicher Rotation und
/// <c>Logging:RetentionDays</c>, Maskierung von Tokens. Zusätzliche Senken (Tests) kommen über DI (<c>ILogEventSink</c>).
/// </summary>
public static class LoggingSetup
{
    public const string LogFolderName = "logs";

    public static IServiceCollection AddSnugshelfLogging(this IServiceCollection services, IHostEnvironment environment)
    {
        // preserveStaticLogger: Sonst setzt jeder Host das statische Log.Logger, und mehrere Hosts in einem Prozess
        // (Tests) schreiben in die Senken des zuletzt gebauten. Snugshelf nutzt Log.Logger nicht.
        services.AddSerilog((sp, lc) => Configure(lc, sp.GetRequiredService<SettingsLoadResult>(), environment, sp), preserveStaticLogger: true);
        return services;
    }

    internal static void Configure(LoggerConfiguration lc, SettingsLoadResult result, IHostEnvironment environment, IServiceProvider? services)
    {
        var level = LogEventLevel.Information;
        if (result.Settings is { } s && Enum.TryParse<LogEventLevel>(s.Logging.MinimumLevel, ignoreCase: true, out var configured))
            level = configured;

        lc.MinimumLevel.Is(level)
            // „Request starting/finished“ von ASP.NET doppelt das Request-Log und enthält die Query (Masking greift trotzdem).
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .Enrich.FromLogContext()
            .Enrich.With<MaskingEnricher>();

        if (environment.IsDevelopment())
            lc.WriteTo.Console(formatProvider: System.Globalization.CultureInfo.InvariantCulture);
        else
            lc.WriteTo.Console(new RenderedCompactJsonFormatter());

        // Ungültige Einstellungen: nur stdout, Startschritt 1 meldet die Fehler und beendet den Prozess.
        if (result.Settings is { } settings)
        {
            lc.WriteTo.File(
                new CompactJsonFormatter(),
                Path.Combine(settings.Paths.Config, LogFolderName, "snugshelf-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: settings.Logging.RetentionDays);
        }

        if (services is not null)
            lc.ReadFrom.Services(services);
    }
}
