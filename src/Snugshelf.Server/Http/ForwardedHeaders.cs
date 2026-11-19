using Microsoft.AspNetCore.HttpOverrides;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;

namespace Snugshelf.Server.Http;

/// <summary>
/// Forwarded-Header nur von <c>Http:TrustedProxies</c> (D10, §11): <c>X-Forwarded-For</c> und <c>X-Forwarded-Proto</c>,
/// über eine Kette vertrauter Proxys bis zur ersten fremden Adresse. <c>X-Forwarded-Host</c> gilt nie, die Adresse des
/// Servers bestimmt der Betreiber. Ohne <c>Http:TrustedProxies</c> gilt kein Header, dann warnt der erste Request mit
/// <c>X-Forwarded-For</c> (D58).
/// </summary>
public static class SnugshelfForwardedHeaders
{
    public static IApplicationBuilder UseSnugshelfForwardedHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var policy = app.ApplicationServices.GetRequiredService<NetworkPolicy>();
        if (!policy.HasTrustedProxies)
            return app.UseMiddleware<UntrustedForwardedHeaderWarning>();

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            // Ohne Limit läuft die Prüfung die ganze Kette entlang und hält an der ersten nicht vertrauten Adresse.
            ForwardLimit = null,
        };
        // Die Standardwerte (Loopback) gelten nicht: nur, was der Betreiber einträgt.
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var network in policy.TrustedProxies)
            options.KnownIPNetworks.Add(network);
        return app.UseForwardedHeaders(options);
    }
}

/// <summary>
/// Der erste Request mit <c>X-Forwarded-For</c> ohne <c>Http:TrustedProxies</c> warnt im Log und per Admin-Hinweis
/// (dedupliziert, D58). Sonst sähen alle Requests aus wie vom Proxy, und <c>Admin:AllowedNetworks</c> und die
/// Rate-Limits griffen nicht. Einmal je Prozess, scheitert der Hinweis, versucht es der nächste Request.
/// </summary>
public sealed partial class UntrustedForwardedHeaderWarning(RequestDelegate next, ILogger<UntrustedForwardedHeaderWarning> logger)
{
    public const string NoticeCode = "http.forwarded_without_trusted_proxies";

    private int _warned;

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Volatile.Read(ref _warned) == 0 && context.Request.Headers.ContainsKey("X-Forwarded-For")
            && Interlocked.CompareExchange(ref _warned, 1, 0) == 0)
        {
            var remote = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            LogUntrusted(logger, remote);
            try
            {
                // Erst hier aufgelöst: Der OpenAPI-Export baut die Pipeline ohne gültige Einstellungen und ohne DB.
                var notices = context.RequestServices.GetRequiredService<IAdminNotices>();
                await notices.RaiseAsync(AdminNoticeSeverity.Warning, NoticeCode, string.Empty,
                    $"A request from {remote} carried X-Forwarded-For, but Http:TrustedProxies is not set. The header is ignored, "
                    + "so every request looks like it comes from the proxy and Admin:AllowedNetworks and rate limits cannot tell clients apart. "
                    + "Set Http:TrustedProxies to the address of the reverse proxy.",
                    context.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogNoticeFailed(logger, e);
                Interlocked.Exchange(ref _warned, 0);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Exchange(ref _warned, 0);
            }
        }
        await next(context).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request from {Remote} carries X-Forwarded-For, but Http:TrustedProxies is not set. The header is ignored.")]
    private static partial void LogUntrusted(ILogger logger, string remote);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not raise the admin notice about X-Forwarded-For")]
    private static partial void LogNoticeFailed(ILogger logger, Exception exception);
}
