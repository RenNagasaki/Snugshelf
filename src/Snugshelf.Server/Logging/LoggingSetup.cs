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

    /// <summary>Kategorie der EF-Core-Logs je ausgeführter SQL-Abfrage („Executed DbCommand“).</summary>
    public const string SqlCommandCategory = "Microsoft.EntityFrameworkCore.Database.Command";

    /// <summary>Category prefix of the request lines of <c>IHttpClientFactory</c>, one category per client name.</summary>
    public const string HttpClientCategory = "System.Net.Http.HttpClient";

    /// <summary>
    /// Stufen je Kategorie (D70). <c>Microsoft.AspNetCore</c> bleibt auf <c>Warning</c>. Die SQL-Abfragen von EF Core
    /// loggen erst ab <c>Logging:MinimumLevel=Debug</c>, sonst ab <c>Warning</c>: Auf <c>Information</c> schreibt jede
    /// Abfrage eine Zeile (ein <c>library-delete</c> von 50.000 Items gut 600 MB), gescheiterte Abfragen loggt EF als <c>Error</c>.
    /// The HTTP client request lines carry foreign addresses, which may hold a key, so they stay off at every level below <c>Warning</c>.
    /// </summary>
    internal static LoggerConfiguration ApplyLevels(LoggerConfiguration lc, LogEventLevel level) =>
        lc.MinimumLevel.Is(level)
            // „Request starting/finished“ von ASP.NET doppelt das Request-Log und enthält die Query (Masking greift trotzdem).
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
            .MinimumLevel.Override(HttpClientCategory, (LogEventLevel)Math.Max((int)level, (int)LogEventLevel.Warning))
            .MinimumLevel.Override(SqlCommandCategory, level <= LogEventLevel.Debug ? level : (LogEventLevel)Math.Max((int)level, (int)LogEventLevel.Warning));

    internal static void Configure(LoggerConfiguration lc, SettingsLoadResult result, IHostEnvironment environment, IServiceProvider? services)
    {
        var level = LogEventLevel.Information;
        if (result.Settings is { } s && Enum.TryParse<LogEventLevel>(s.Logging.MinimumLevel, ignoreCase: true, out var configured))
            level = configured;

        ApplyLevels(lc, level)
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
