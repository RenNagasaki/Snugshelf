using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Web;

/// <summary>
/// Auslieferung der WebUI aus <c>wwwroot</c> (ARCHITECTURE §8): gehashte Vite-Assets unter <c>assets/</c> mit
/// <c>max-age=31536000, immutable</c> (<c>immutable</c> wirkt laut MDN nur im Secure Context, <c>max-age</c> überall),
/// alles andere mit <c>no-cache</c>. Jeder andere GET-Pfad ohne Dateiendung bekommt <c>index.html</c> mit der
/// Laufzeit-Konfiguration (SPA-Routen), <c>/api</c> und <c>/health</c> nie.
/// </summary>
public static class SpaHosting
{
    public const string ImmutableCacheControl = "public, max-age=31536000, immutable";
    public const string NoCache = "no-cache";
    private const string IndexFile = "index.html";

    public static IServiceCollection AddSnugshelfSpa(this IServiceCollection services)
    {
        services.AddSingleton<SpaIndex>();
        return services;
    }

    /// <summary>Statische Dateien, vor dem Routing. <c>index.html</c> kommt nie roh, nur über <see cref="MapSnugshelfSpa"/>.</summary>
    public static IApplicationBuilder UseSnugshelfStaticFiles(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var environment = app.ApplicationServices.GetRequiredService<IWebHostEnvironment>();
        return app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new WithoutIndexFileProvider(environment.WebRootFileProvider),
            ContentTypeProvider = new FileExtensionContentTypeProvider(),
            OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = IsHashedAsset(c.Context.Request.Path) ? ImmutableCacheControl : NoCache,
        });
    }

    /// <summary>Vite legt gehashte Dateien nach <c>assets/</c>, Dateien aus <c>public/</c> liegen ungehasht in der Wurzel.</summary>
    public static bool IsHashedAsset(PathString path) => path.StartsWithSegments("/assets", StringComparison.Ordinal);

    public static IEndpointRouteBuilder MapSnugshelfSpa(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        // Nur GET/HEAD: sonst nähme die Fallback-Route einem falschen Verb auf einem API-Pfad die 405.
        endpoints.MapMethods("{*path:nonfile}", [HttpMethods.Get, HttpMethods.Head], ServeIndexAsync)
            .WithOrder(int.MaxValue)
            .AllowAnonymous()
            .ExcludeFromDescription();
        // index.html hat eine Endung, die Fallback-Route nimmt es nicht. Die Static-Files-Middleware sieht es nicht.
        endpoints.MapMethods("/" + IndexFile, [HttpMethods.Get, HttpMethods.Head], ServeIndexAsync)
            .AllowAnonymous()
            .ExcludeFromDescription();
        return endpoints;
    }

    private static async Task ServeIndexAsync(HttpContext context, SpaIndex index)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
            || index.Html is not { } html)
        {
            await ApiProblem.WriteAsync(context, StatusCodes.Status404NotFound, ProblemCodes.NotFound, "Not found.").ConfigureAwait(false);
            return;
        }
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = NoCache;
        await context.Response.WriteAsync(html, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>Versteckt <c>index.html</c> vor der Static-Files-Middleware, damit der Datenblock nie unersetzt rausgeht.</summary>
    private sealed class WithoutIndexFileProvider(IFileProvider inner) : IFileProvider
    {
        public IDirectoryContents GetDirectoryContents(string subpath) => inner.GetDirectoryContents(subpath);

        public IFileInfo GetFileInfo(string subpath) =>
            subpath.TrimStart('/').Equals(IndexFile, StringComparison.OrdinalIgnoreCase) ? new NotFoundFileInfo(subpath) : inner.GetFileInfo(subpath);

        public IChangeToken Watch(string filter) => inner.Watch(filter);
    }
}

/// <summary>
/// <c>index.html</c> mit Laufzeit-Konfiguration, einmal je Prozess gebaut. Der Server ersetzt den JSON-Datenblock
/// <c>snugshelf-config</c> (kein Inline-Script, die CSP bleibt ohne <c>unsafe-inline</c>) und setzt
/// <c>&lt;base href&gt;</c> auf <c>Http:BaseUrl</c>, sonst lösten die relativen Assets (Vite <c>base: './'</c>) unter
/// einer tiefen SPA-Route falsch auf.
/// </summary>
public sealed partial class SpaIndex(IWebHostEnvironment environment, SettingsLoadResult settings)
{
    public const string ConfigElementId = "snugshelf-config";

    private readonly Lazy<string?> _html = new(() => Load(environment.WebRootFileProvider, settings.Settings?.Http.BaseUrl));

    /// <summary><c>null</c>, wenn die WebUI nicht gebaut ist (z. B. in Tests ohne <c>wwwroot</c>).</summary>
    public string? Html => _html.Value;

    private static string? Load(IFileProvider files, string? baseUrl)
    {
        var file = files.GetFileInfo("index.html");
        if (!file.Exists || file.IsDirectory)
            return null;
        using var stream = file.CreateReadStream();
        using var reader = new StreamReader(stream);
        return Render(reader.ReadToEnd(), baseUrl);
    }

    /// <summary>Setzt Datenblock und <c>&lt;base&gt;</c>. Fehlt der Block, kommt er an das Ende von <c>&lt;head&gt;</c>.</summary>
    public static string Render(string html, string? baseUrl)
    {
        ArgumentNullException.ThrowIfNull(html);
        var prefix = baseUrl ?? string.Empty;
        // JsonSerializer maskiert <, > und &, ein "</script>" im Wert kann den Block also nicht beenden.
        var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["baseUrl"] = prefix });
        var block = $"<script type=\"application/json\" id=\"{ConfigElementId}\">{json}</script>";
        var baseTag = $"<base href=\"{WebUtility.HtmlEncode(prefix + "/")}\">";

        html = BaseTag().Replace(html, string.Empty);
        html = ConfigBlock().IsMatch(html)
            ? ConfigBlock().Replace(html, block.Replace("$", "$$", StringComparison.Ordinal), 1)
            : HeadEnd().Replace(html, block.Replace("$", "$$", StringComparison.Ordinal) + "</head>", 1);
        // <base> muss vor jedem relativen Verweis stehen, also direkt hinter <head>.
        return HeadStart().Replace(html, "$0" + baseTag.Replace("$", "$$", StringComparison.Ordinal), 1);
    }

    [GeneratedRegex("""<script\b[^>]*\bid\s*=\s*["']snugshelf-config["'][^>]*>.*?</script\s*>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ConfigBlock();

    [GeneratedRegex("""<base\b[^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex BaseTag();

    [GeneratedRegex("""<head\b[^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex HeadStart();

    [GeneratedRegex("""</head\s*>""", RegexOptions.IgnoreCase)]
    private static partial Regex HeadEnd();
}
