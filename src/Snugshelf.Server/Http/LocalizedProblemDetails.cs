using Microsoft.Extensions.Options;
using Snugshelf.Server.Addons.Http;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Http;

/// <summary>
/// Server-localized problem <c>detail</c> (VIEWS.md 9.3): wraps the host's <c>CustomizeProblemDetails</c>
/// (<see cref="ProblemCodes.Apply"/>) and replaces <c>detail</c> with the text of <see cref="ILocalizedProblems"/> in the
/// request language for the codes that have one, and fills the missing <c>detail</c> of an addon problem from the addon's
/// translations (<see cref="AddonProblemTexts"/>). Other codes keep their detail.
/// </summary>
public static class LocalizedProblemDetails
{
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
        if (!context.ProblemDetails.Extensions.TryGetValue(ProblemCodes.Extension, out var value) || value is not string code)
            return;
        var services = context.HttpContext.RequestServices;
        var language = services.GetService<IRequestLanguage>();
        if (language is null)
            return;
        if (services.GetService<ILocalizedProblems>() is { } problems && problems.Detail(code, Core.Metadata.UiLanguages.Default) is not null)
        {
            context.ProblemDetails.Detail = problems.Detail(code, Resolve(context, language));
            return;
        }
        if (context.ProblemDetails.Detail is null && services.GetService<AddonRegistry>() is { } addons
            && AddonProblemTexts.Detail(addons, code, Core.Metadata.UiLanguages.Default) is not null)
            context.ProblemDetails.Detail = AddonProblemTexts.Detail(addons, code, Resolve(context, language));
    }

    private static string Resolve(ProblemDetailsContext context, IRequestLanguage language)
    {
        var pending = language.GetAsync(context.HttpContext.RequestAborted);
        // CustomizeProblemDetails is synchronous; the language is usually resolved already, else one small read waits.
        return pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
    }
}
