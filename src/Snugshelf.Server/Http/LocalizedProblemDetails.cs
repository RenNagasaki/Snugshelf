using Microsoft.Extensions.Options;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Http;

/// <summary>
/// Server-localized problem <c>detail</c> (VIEWS.md 9.3): wraps the host's <c>CustomizeProblemDetails</c>
/// (<see cref="ProblemCodes.Apply"/>) and replaces <c>detail</c> with the text of <see cref="ILocalizedProblems"/> in the
/// request language for the codes that have one. Other codes keep their detail.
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
        var problems = services.GetService<ILocalizedProblems>();
        var language = services.GetService<IRequestLanguage>();
        if (problems is null || language is null || problems.Detail(code, Core.Metadata.UiLanguages.Default) is null)
            return;
        var pending = language.GetAsync(context.HttpContext.RequestAborted);
        // CustomizeProblemDetails is synchronous; the language is usually resolved already, else one small read waits.
        var resolved = pending.IsCompletedSuccessfully ? pending.Result : pending.AsTask().GetAwaiter().GetResult();
        context.ProblemDetails.Detail = problems.Detail(code, resolved);
    }
}
