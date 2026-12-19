using Microsoft.AspNetCore.Diagnostics;
using Serilog;
using Serilog.Events;

namespace Snugshelf.Server.Logging;

/// <summary>Eine Zeile je Request. Pfad und Query werden maskiert, Health-Abfragen nur auf Verbose.</summary>
public static class RequestLogging
{
    /// <summary>„Client closed request“ (Konvention von nginx): Der Client hat abgebrochen, bevor die Antwort begann.</summary>
    public const int ClientClosedRequest = 499;

    public static IApplicationBuilder UseSnugshelfRequestLogging(this IApplicationBuilder app)
    {
        app.UseSerilogRequestLogging(o =>
        {
            // Der Logger des Hosts, nicht das statische Log.Logger (LoggingSetup: preserveStaticLogger).
            o.Logger = app.ApplicationServices.GetRequiredService<Serilog.ILogger>();
            o.MessageTemplate = "HTTP {RequestMethod:l} {RequestPath:l}{QueryString:l} responded {StatusCode} in {Elapsed:0.0} ms";
            o.EnrichDiagnosticContext = (diagnostics, http) =>
                diagnostics.Set("QueryString", LogMasking.Apply(http.Request.QueryString.Value ?? string.Empty));
            o.GetLevel = (http, _, exception) =>
                exception is not null || http.Response.StatusCode >= 500 ? LogEventLevel.Error
                : http.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase) ? LogEventLevel.Verbose
                : LogEventLevel.Information;
        });
        return app.Use(IgnoreClientAbortAsync);
    }

    /// <summary>
    /// Bricht der Client einen Request ab (hls.js beim Scrubben: wartende Segmente, halb ausgelieferte Dateien), endet der
    /// Request mit <see cref="OperationCanceledException"/>. Ohne diesen Schritt loggt das Request-Log das als Error mit
    /// 500 (Geräte-Spike iOS, PLAYBACK „Spikes M3“), obwohl niemand mehr zuhört. Wie <c>Results.File</c>: Ausnahme
    /// schlucken, Verbindung abbrechen. Vor Beginn der Antwort steht 499 im Log (Information), danach der gesendete
    /// Status. Nur bei <see cref="HttpContext.RequestAborted"/>, jeder andere Abbruch bleibt ein Fehler.
    /// </summary>
    internal static async Task IgnoreClientAbortAsync(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted)
                context.Response.StatusCode = ClientClosedRequest;
            // Sonst schriebe UseStatusCodePages einen Body für 499 in die abgebrochene Verbindung.
            if (context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
                statusCodePages.Enabled = false;
            context.Abort();
        }
    }
}
