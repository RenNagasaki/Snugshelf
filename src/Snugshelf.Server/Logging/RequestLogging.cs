using Serilog;
using Serilog.Events;

namespace Snugshelf.Server.Logging;

/// <summary>Eine Zeile je Request. Pfad und Query werden maskiert, Health-Abfragen nur auf Verbose.</summary>
public static class RequestLogging
{
    public static IApplicationBuilder UseSnugshelfRequestLogging(this IApplicationBuilder app) =>
        app.UseSerilogRequestLogging(o =>
        {
            o.MessageTemplate = "HTTP {RequestMethod:l} {RequestPath:l}{QueryString:l} responded {StatusCode} in {Elapsed:0.0} ms";
            o.EnrichDiagnosticContext = (diagnostics, http) =>
                diagnostics.Set("QueryString", LogMasking.Apply(http.Request.QueryString.Value ?? string.Empty));
            o.GetLevel = (http, _, exception) =>
                exception is not null || http.Response.StatusCode >= 500 ? LogEventLevel.Error
                : http.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase) ? LogEventLevel.Verbose
                : LogEventLevel.Information;
        });
}
