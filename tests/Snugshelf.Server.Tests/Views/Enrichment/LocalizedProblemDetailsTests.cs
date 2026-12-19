using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Views.Enrichment;

/// <summary>
/// The host's <c>CustomizeProblemDetails</c> wrapped by <see cref="LocalizedProblemDetails"/> (VIEWS.md 9.3): the code
/// of <see cref="ProblemCodes.Apply"/> stays, codes with a server text get the detail in the request language.
/// </summary>
public sealed class LocalizedProblemDetailsTests
{
    private sealed class FixedLanguage(string language) : IRequestLanguage
    {
        public int Calls { get; private set; }

        public ValueTask<string> GetAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(language);
        }
    }

    private static (ProblemDetails Problem, FixedLanguage Language) Customize(string language, int status, string? code, string? detail = "English detail.")
    {
        var services = new ServiceCollection();
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ProblemCodes.Apply);
        services.AddSnugshelfLocalizedProblemDetails();
        services.AddSingleton<ILocalizedProblems>(new LocalizedProblems(new ServerTexts(
            ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly), fallBackToEnglish: false)));
        var fixedLanguage = new FixedLanguage(language);
        services.AddSingleton<IRequestLanguage>(fixedLanguage);
        using var provider = services.BuildServiceProvider();
        var problem = new ProblemDetails { Status = status, Detail = detail };
        if (code is not null)
            problem.Extensions[ProblemCodes.Extension] = code;
        var context = new ProblemDetailsContext { HttpContext = new DefaultHttpContext { RequestServices = provider }, ProblemDetails = problem };

        provider.GetRequiredService<IOptions<ProblemDetailsOptions>>().Value.CustomizeProblemDetails!(context);
        return (problem, fixedLanguage);
    }

    [Theory]
    [InlineData("de", "Diese Seite gibt es nicht. Geh zurück zur vorigen Seite.")]
    [InlineData("en", "This page does not exist. Go back to the previous page.")]
    public void View_not_found_gets_the_detail_in_the_request_language(string language, string detail)
    {
        var (problem, _) = Customize(language, 404, "view.not_found");

        Assert.Equal(("view.not_found", detail), (problem.Extensions[ProblemCodes.Extension], problem.Detail));
    }

    [Fact]
    public void A_code_without_a_text_keeps_its_detail_and_never_asks_for_the_language()
    {
        var (problem, language) = Customize("de", 404, "request.not_found");

        Assert.Equal(("request.not_found", "English detail.", 0), (problem.Extensions[ProblemCodes.Extension], problem.Detail, language.Calls));
    }

    [Fact]
    public void The_host_delegate_still_adds_the_code_first()
    {
        var (problem, _) = Customize("de", 409, code: null, detail: null);

        Assert.Equal(("request.conflict", (string?)null), (problem.Extensions[ProblemCodes.Extension], problem.Detail));
    }
}
