using Microsoft.Extensions.Options;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Addons.Http;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Http;

/// <summary>
/// Server-localized problem <c>detail</c> and <c>errors</c> (VIEWS.md 4.5, 9.3, D173): wraps the host's
/// <c>CustomizeProblemDetails</c> (<see cref="ProblemCodes.Apply"/>), then fills <c>detail</c> in the request language in
/// this order: (1) an addon code takes the addon's translation when <c>detail</c> is missing (D168), with an attached
/// <see cref="ProblemText"/> in its variant and arguments, else the English <c>title</c>; (2) the site's
/// <see cref="ProblemText"/>; (3) the default text <c>problems.&lt;code&gt;</c>; (4) <c>problems.http</c> for
/// <c>http.&lt;status&gt;</c>; (5) a core code without a text throws outside production and gets <c>problems.http</c> in
/// production. A core <c>detail</c> set by a site is always replaced.
/// The fields of the problem (<see cref="ProblemPayloads"/>) become <c>errors</c> keyed by field name.
/// </summary>
public static class LocalizedProblemDetails
{
    public const string ErrorsExtension = "errors";

    private const string StatusCodePrefix = "http.";

    public static IServiceCollection AddSnugshelfLocalizedProblemDetails(this IServiceCollection services)
    {
        services.AddOptions<ProblemDetailsOptions>().PostConfigure(options =>
        {
            var inner = options.CustomizeProblemDetails;
            options.CustomizeProblemDetails = context =>
            {
                inner?.Invoke(context);
                Localize(context);
            };
        });
        return services;
    }

    public static void Localize(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var problem = context.ProblemDetails;
        ProblemPayloads.TryTake(problem, out var payload);
        if (!problem.Extensions.TryGetValue(ProblemCodes.Extension, out var value) || value is not string code)
            return;
        var services = context.HttpContext.RequestServices;
        if (services.GetService<ILocalizedProblems>() is not { } problems)
            return;
        var addons = services.GetService<AddonRegistry>();
        string? language = null;
        string Language() => language ??= RequestLanguage(context.HttpContext);

        if (addons is not null && IsAddonCode(addons, code))
        {
            if (problem.Detail is null && payload?.Text is { } addonText)
                problem.Detail = AddonText(addons, code, addonText, Language()) ?? problem.Title;
            else if (problem.Detail is null && AddonProblemTexts.Detail(addons, code, UiLanguages.Default) is not null)
                problem.Detail = AddonProblemTexts.Detail(addons, code, Language());
        }
        else
        {
            var status = problem.Status ?? context.HttpContext.Response.StatusCode;
            problem.Detail = (payload?.Text is { } text ? problems.Format(text, Language()) : null)
                ?? (problems.Detail(code, UiLanguages.Default) is not null ? problems.Detail(code, Language()) : null)
                ?? (code.StartsWith(StatusCodePrefix, StringComparison.Ordinal) ? problems.Generic(status, Language()) : null)
                ?? Missing(context.HttpContext, code, () => problems.Generic(status, Language()));
        }

        if (payload?.Fields is { Count: > 0 } fields && Errors(fields, problems, addons, Language) is { Count: > 0 } errors)
            problem.Extensions.TryAdd(ErrorsExtension, errors);
    }

    /// <summary>A core code without a text: a bug outside production, the generic status text in production.</summary>
    private static string? Missing(HttpContext context, string code, Func<string?> generic) =>
        context.RequestServices.GetService<IHostEnvironment>()?.IsProduction() == false
            ? throw new InvalidOperationException($"No problem text for {code}")
            : generic();

    /// <summary>A code whose prefix is the id of a registered addon, in any state (D168).</summary>
    private static bool IsAddonCode(AddonRegistry addons, string code) =>
        addons.Addons.Any(a => code.Length > a.Id.Length + 1 && code.StartsWith(a.Id + ".", StringComparison.Ordinal));

    /// <summary>
    /// The addon's text for the variant and arguments of <paramref name="text"/> (key <c>problems.&lt;code&gt;[.&lt;variant&gt;]</c>), else
    /// its text of the code; <c>null</c> when neither exists or formats, so a refusal never fails on its text.
    /// </summary>
    private static string? AddonText(AddonRegistry addons, string code, ProblemText text, string language)
    {
        var addon = addons.Addons.Where(a => code.StartsWith(a.Id + ".", StringComparison.Ordinal)).MaxBy(a => a.Id.Length);
        if (addon is null)
            return null;
        var local = code[(addon.Id.Length + 1)..];
        var prefix = AddonProblemTexts.Prefix + local + ".";
        var variant = text.Key.StartsWith(prefix, StringComparison.Ordinal) ? text.Key[prefix.Length..] : null;
        return TryFormat(variant) ?? (variant is null ? null : TryFormat(null));

        string? TryFormat(string? name)
        {
            try
            {
                return AddonProblemTexts.Format(addon.Texts, local, name, text.Arguments, language);
            }
#pragma warning disable CA1031 // A text with an argument the addon left out has no answer of its own.
            catch (Exception)
#pragma warning restore CA1031
            {
                return null;
            }
        }
    }

    /// <summary>Per field its text (with an addon code the addon's), else the addon's translation of its addon code, else its literal; a field without any is left out.</summary>
    private static Dictionary<string, string> Errors(
        IReadOnlyList<ProblemField> fields, ILocalizedProblems problems, AddonRegistry? addons, Func<string> language)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field is { Text: { } fieldAddonText, AddonCode: { } fieldCode } && addons is not null)
            {
                if ((AddonText(addons, fieldCode, fieldAddonText, language()) ?? field.Literal) is { } refused)
                    errors.TryAdd(field.Name, refused);
                continue;
            }
            var text = (field.Text is { } fieldText ? problems.Format(fieldText, language()) : null)
                ?? (field.AddonCode is { } addonCode && addons is not null ? AddonProblemTexts.Detail(addons, addonCode, language()) : null)
                ?? field.Literal;
            if (text is not null)
                errors.TryAdd(field.Name, text);
        }
        return errors;
    }

    /// <summary>
    /// The request language of a problem. Middleware problems read <c>Accept-Language</c> only; the others ask
    /// <see cref="IRequestLanguage"/>, and when that fails or is cancelled, read <c>Accept-Language</c>, then <c>en</c>.
    /// </summary>
    private static string RequestLanguage(HttpContext context)
    {
        if (ProblemLanguage.IsHeaderOnly(context) || context.RequestServices.GetService<IRequestLanguage>() is not { } language)
            return HeaderLanguage(context);
        try
        {
            var pending = language.GetAsync(context.RequestAborted);
            // CustomizeProblemDetails is synchronous; the language is usually resolved already, else one small read waits.
            return pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
        }
#pragma warning disable CA1031 // A problem answer never fails on its language.
        catch (Exception)
#pragma warning restore CA1031
        {
            return HeaderLanguage(context);
        }
    }

    private static string HeaderLanguage(HttpContext context) =>
        RequestLanguages.Resolve(null, context.Request.Headers.AcceptLanguage.ToString(), UiLanguages.Default);
}
