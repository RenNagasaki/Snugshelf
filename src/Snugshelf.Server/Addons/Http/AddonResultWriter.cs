using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Data.Addons;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Addons.Http;

/// <summary>
/// Calls a handler of an addon and turns its <see cref="AddonResult"/> into the HTTP answer, for the addon endpoints and
/// the legacy operations. <c>legacy</c> keeps a problem code with a core text <c>problems.&lt;code&gt;</c> without prefix (rule of
/// D176 (5)); every other code gets the addon id in front.
/// </summary>
public sealed class AddonResultWriter(
    IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json,
    SettingsLoadResult settings,
    IServerTexts serverTexts,
    AddonFailureGuard guard)
{
    /// <summary>
    /// The answer of <paramref name="handler"/>: invalid JSON gives 400, any other failure is reported as <paramref name="what"/>
    /// of the addon and gives 500; <see cref="AddonFailureException"/> passes through.
    /// </summary>
    public async Task<IResult> CallAsync(HttpContext context, LoadedAddon addon, string what, bool legacy, Func<Task<AddonResult>> handler)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(addon);
        ArgumentNullException.ThrowIfNull(handler);
        try
        {
            var result = await handler().ConfigureAwait(false);
            return await ToResultAsync(context, addon.Id, addon.Texts, legacy, result).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The body is no valid JSON for this endpoint.",
                text: ProblemText.Of("problems.request.invalid.addons_body_json"));
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }
        catch (AddonFailureException)
        {
            throw;
        }
#pragma warning disable CA1031 // A throwing addon endpoint answers 500 and is reported with the addon id.
        catch (Exception e)
#pragma warning restore CA1031
        {
            guard.Report(addon.Id, what, e);
            return ApiProblem.Create(StatusCodes.Status500InternalServerError, ProblemCodes.InternalError, "The addon endpoint failed.",
                text: ProblemText.Of("problems.server.internal_error.addons_endpoint_failed"), extensions: AddonErrors.Concerning(addon.Id));
        }
    }

    /// <summary>The HTTP answer of <paramref name="result"/>, written when it is executed.</summary>
    public async Task<IResult> ToResultAsync(HttpContext context, string addonId, AddonTexts texts, bool legacy, AddonResult result)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(addonId);
        ArgumentNullException.ThrowIfNull(texts);
        return result switch
        {
            AddonJsonResult value => new Written(http => WriteJsonAsync(http, value.Value, value.StatusCode)),
            AddonCreatedResult created => Created(context.Request, created),
            AddonStatusResult status => TypedResults.StatusCode(status.StatusCode),
            AddonRedirectResult redirect => TypedResults.Redirect(Location(context.Request, redirect.Path)),
            AddonProblemResult problem => await ProblemAsync(context, addonId, texts, legacy, problem).ConfigureAwait(false),
            AddonStoreLimitResult => ApiProblem.Create(StatusCodes.Status409Conflict, AddonStoreErrors.StoreLimit, "The addon's store limit is reached.",
                text: ProblemText.Of("problems.addon.store_limit"), extensions: AddonErrors.Concerning(addonId)),
            AddonImageResult image => new Written(http => WriteImageAsync(http, addonId, image)),
            _ => throw new InvalidOperationException($"Addon {addonId} returned an unknown result {result?.GetType().Name ?? "null"}."),
        };
    }

    private Task WriteJsonAsync(HttpContext context, object value, int statusCode)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(value, value.GetType(), json.Value.SerializerOptions, context.RequestAborted);
    }

    private Written Created(HttpRequest request, AddonCreatedResult created)
    {
        var location = Location(request, created.Path);
        return new Written(http =>
        {
            http.Response.Headers.Location = location;
            return WriteJsonAsync(http, created.Value, StatusCodes.Status201Created);
        });
    }

    private string Location(HttpRequest request, string path)
    {
        // Kestrel refuses such a Location header only when it is written, too late to blame the addon.
        if (!Ascii.IsValid(path))
            throw new InvalidOperationException("The path of a redirect or a created resource has to be percent-encoded outside ASCII.");
        return ServerUrls.BasePath(request, settings.Settings?.Http.BaseUrl) + path;
    }

    private async Task<IResult> ProblemAsync(HttpContext context, string addonId, AddonTexts texts, bool legacy, AddonProblemResult problem)
    {
        var title = ReasonPhrases.GetReasonPhrase(problem.StatusCode);
        var name = AddonProblemTexts.Prefix + problem.Code;
        if (legacy && serverTexts.Contains(UiLanguages.Default, name))
        {
            if (problem.Variant is { } variant && serverTexts.Contains(UiLanguages.Default, name + "." + variant))
                name += "." + variant;
            // Formatted once here, so an argument the addon left out counts as its failure, not as one of the problem writer.
            _ = serverTexts.Format(UiLanguages.Default, name, problem.Arguments);
            return ApiProblem.Create(problem.StatusCode, problem.Code, title, new ProblemText(name, problem.Arguments));
        }
        var detail = problem.Detail;
        if (detail is null && (problem.Variant is not null || problem.Arguments is not null))
            detail = AddonProblemTexts.Format(texts, problem.Code, problem.Variant, problem.Arguments, await LanguageAsync(context).ConfigureAwait(false));
        return ApiProblem.CreateAddon(problem.StatusCode, addonId + "." + problem.Code, title, detail);
    }

    private static async Task<string> LanguageAsync(HttpContext context)
    {
        try
        {
            return await context.RequestServices.GetRequiredService<IRequestLanguage>().GetAsync(context.RequestAborted).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A problem answer never fails on its language.
        catch (Exception)
#pragma warning restore CA1031
        {
            return RequestLanguages.Resolve(null, context.Request.Headers.AcceptLanguage.ToString(), UiLanguages.Default);
        }
    }

    private static async Task WriteImageAsync(HttpContext context, string addonId, AddonImageResult image)
    {
        await using var content = image.Content;
        var tag = ImageEtagFor(addonId, image.EtagInputs);
        context.Response.Headers.ETag = tag;
        context.Response.Headers.CacheControl = "private, no-cache";
        if (EntityTagHeaderValue.TryParseList([.. context.Request.Headers.IfNoneMatch.OfType<string>()], out var sent)
            && sent.Any(t => t.Tag.Equals(tag, StringComparison.Ordinal) || t.Tag.Equals("*", StringComparison.Ordinal)))
        {
            context.Response.StatusCode = StatusCodes.Status304NotModified;
            return;
        }
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = image.ContentType;
        await content.CopyToAsync(context.Response.Body, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// The ETag of an addon image (D157 (6)): a hash over the addon id and the inputs, each length-prefixed so no two
    /// input lists give the same text.
    /// </summary>
    public static string ImageEtagFor(string addonId, IReadOnlyList<string> inputs)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        ArgumentNullException.ThrowIfNull(inputs);
        var text = new StringBuilder();
        foreach (var part in inputs.Prepend(addonId))
            text.Append(part.Length).Append(':').Append(part).Append('\n');
        return ImageEtag.Compute(Encoding.UTF8.GetBytes(text.ToString()));
    }

    private sealed class Written(Func<HttpContext, Task> write) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => write(httpContext);
    }
}
