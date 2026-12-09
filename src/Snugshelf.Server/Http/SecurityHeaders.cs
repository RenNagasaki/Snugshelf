using Snugshelf.Server.Configuration;
using Snugshelf.Server.Settings;

namespace Snugshelf.Server.Http;

/// <summary>
/// Security-Header auf jeder Antwort (§11, D10): CSP ohne <c>unsafe-inline</c> (ohne Cookie liegt das Refresh-Token im
/// Browser), <c>X-Content-Type-Options</c>, <c>Referrer-Policy: no-referrer</c> (Medien-URLs tragen <c>st</c>) und
/// Schutz gegen Einbetten. HSTS setzt <see cref="SnugshelfSecurity.UseSnugshelfSecurityHeaders"/> nur auf HTTPS-Antworten,
/// CORS nur für <c>Http:CorsOrigins</c>.
/// </summary>
public static class SnugshelfSecurity
{
    public const string CorsPolicy = "configured-origins";

    /// <summary>
    /// <c>blob:</c> für hls.js (MediaSource, Worker), <c>data:</c> für kleine Bilder aus dem Build. <c>style-src 'self'</c>
    /// sperrt nur <c>style</c>-Attribute im HTML, Styles per CSSOM (React <c>style={…}</c>) bleiben erlaubt.
    /// <c>'wasm-unsafe-eval'</c> lets the subtitle renderer (JASSUB, D134) compile its WebAssembly; it allows no JavaScript eval.
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; "
        + "connect-src 'self'; font-src 'self'; worker-src 'self' blob:; manifest-src 'self'; object-src 'none'; "
        + "base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    /// <summary>
    /// <see cref="ContentSecurityPolicy"/> plus the YouTube player without cookies for Discover trailers, only while
    /// <c>ServerSettings.TrailerEmbedEnabled</c> is on (<see cref="ServerSettingsSnapshot"/>).
    /// </summary>
    public const string ContentSecurityPolicyWithTrailers = ContentSecurityPolicy + "; frame-src https://www.youtube-nocookie.com";

    public static IServiceCollection AddSnugshelfSecurity(this IServiceCollection services)
    {
        // HSTS (laut MDN für alle Ports des Hosts) nur, wo die Antwort per HTTPS geht: eigenes TLS oder
        // X-Forwarded-Proto: https von Http:TrustedProxies. Ohne includeSubDomains, das entscheidet der Betreiber.
        // Die Middleware lässt localhost aus.
        services.AddHsts(o =>
        {
            o.MaxAge = TimeSpan.FromDays(365);
            o.IncludeSubDomains = false;
            o.Preload = false;
        });
        services.AddCors();
        services.AddSingleton<ServerSettingsSnapshot>();
        services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>, ConfigureCors>();
        return services;
    }

    public static IApplicationBuilder UseSnugshelfSecurityHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Use(static async (context, next) =>
        {
            var trailers = await context.RequestServices.GetRequiredService<ServerSettingsSnapshot>()
                .TrailerEmbedEnabledAsync(context.RequestAborted).ConfigureAwait(false);
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = trailers ? ContentSecurityPolicyWithTrailers : ContentSecurityPolicy;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            await next(context).ConfigureAwait(false);
        });
        app.UseHsts();
        return app;
    }

    /// <summary>CORS nur für konfigurierte Origins (§11). Native Apps brauchen keins, ohne Liste ist es aus.</summary>
    public static IApplicationBuilder UseSnugshelfCors(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var settings = app.ApplicationServices.GetRequiredService<SettingsLoadResult>().Settings;
        return SettingList.Split(settings?.Http.CorsOrigins).Count == 0 ? app : app.UseCors(CorsPolicy);
    }

    private sealed class ConfigureCors(SettingsLoadResult settings)
        : Microsoft.Extensions.Options.IConfigureOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>
    {
        public void Configure(Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions options)
        {
            var origins = SettingList.Split(settings.Settings?.Http.CorsOrigins).Select(o => o.TrimEnd('/')).ToArray();
            // Ohne Cookie (D17) keine Credentials. Last-Event-ID für die Wiederaufnahme von /events.
            options.AddPolicy(CorsPolicy, p => p
                .WithOrigins(origins)
                .AllowAnyMethod()
                .WithHeaders("Authorization", "Content-Type", "Last-Event-ID", "If-None-Match", "Range")
                .WithExposedHeaders("Retry-After", "ETag", "Location", "Content-Range", "Accept-Ranges")
                .SetPreflightMaxAge(TimeSpan.FromMinutes(10)));
        }
    }
}
