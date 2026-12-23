using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Views.Enrichment;

/// <summary>
/// The host's <c>CustomizeProblemDetails</c> wrapped by <see cref="LocalizedProblemDetails"/> (VIEWS.md 4.5, 9.3, D173): the
/// code of <see cref="ProblemCodes.Apply"/> stays, <c>detail</c> follows the order site text, default text, <c>problems.http</c>,
/// a core <c>detail</c> set by a site is replaced, a core code without a text throws outside production, fields become
/// <c>errors</c>, and the language falls back to <c>Accept-Language</c> when its read fails.
/// </summary>
public sealed class LocalizedProblemDetailsTests
{
    private const string RateLimitedGerman = "Zu viele Aufrufe in kurzer Zeit. Versuch es in 3 Sekunden noch einmal.";
    private const string RateLimitedEnglish = "Too many requests in a short time. Try again in 1 second.";

    private sealed class FixedLanguage(Func<CancellationToken, ValueTask<string>> read) : IRequestLanguage
    {
        public int Calls { get; private set; }

        public ValueTask<string> GetAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return read(cancellationToken);
        }

        public static FixedLanguage Of(string language) => new(_ => ValueTask.FromResult(language));
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Snugshelf.Server";

        public string ContentRootPath { get; set; } = "";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static LocalizedProblems Problems() => new(new ServerTexts(
        ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly), fallBackToEnglish: false));

    private static ProblemDetails Customize(
        FixedLanguage language, int status, string? code, string? detail = null, ProblemText? text = null,
        IReadOnlyList<ProblemField>? fields = null, string? acceptLanguage = null, bool headerOnly = false,
        string environment = "Development")
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new Environment(environment));
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ProblemCodes.Apply);
        services.AddSnugshelfLocalizedProblemDetails();
        services.AddSingleton<ILocalizedProblems>(Problems());
        services.AddSingleton<IRequestLanguage>(language);
        using var provider = services.BuildServiceProvider();
        var problem = new ProblemDetails { Status = status, Detail = detail };
        if (code is not null)
            problem.Extensions[ProblemCodes.Extension] = code;
        ProblemPayloads.Attach(problem, text, fields);
        var http = new DefaultHttpContext { RequestServices = provider };
        if (acceptLanguage is not null)
            http.Request.Headers.AcceptLanguage = acceptLanguage;
        if (headerOnly)
            ProblemLanguage.UseHeaderOnly(http);

        provider.GetRequiredService<IOptions<ProblemDetailsOptions>>().Value.CustomizeProblemDetails!(
            new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem });
        return problem;
    }

    private static ProblemText RetryAfter(int seconds) => ProblemText.Of("problems.request.rate_limited.retry_after", ("seconds", seconds));

    private static Dictionary<string, string> Errors(ProblemDetails problem) =>
        Assert.IsType<Dictionary<string, string>>(problem.Extensions[LocalizedProblemDetails.ErrorsExtension]);

    [Theory]
    [InlineData("de", "Diese Seite gibt es nicht. Geh zurück zur vorigen Seite.")]
    [InlineData("en", "This page does not exist. Go back to the previous page.")]
    public void View_not_found_gets_the_detail_in_the_request_language(string language, string detail)
    {
        var problem = Customize(FixedLanguage.Of(language), 404, "view.not_found");

        Assert.Equal(("view.not_found", detail), (problem.Extensions[ProblemCodes.Extension], problem.Detail));
    }

    [Fact]
    public void A_d163_code_replaces_a_detail_already_set()
    {
        var problem = Customize(FixedLanguage.Of("de"), 404, "view.not_found", detail: "English detail.");

        Assert.Equal("Diese Seite gibt es nicht. Geh zurück zur vorigen Seite.", problem.Detail);
    }

    [Fact]
    public void A_core_detail_set_by_a_site_is_replaced_by_the_text_of_its_code()
    {
        var problem = Customize(FixedLanguage.Of("de"), 404, "request.not_found", detail: "English detail.");

        Assert.Equal(("request.not_found", "Das gibt es nicht. Lade die Seite neu und versuch es noch einmal."),
            (problem.Extensions[ProblemCodes.Extension], problem.Detail));
    }

    [Theory]
    [InlineData("de", "Das gibt es nicht. Lade die Seite neu und versuch es noch einmal.")]
    [InlineData("en", "This could not be found. Reload the page and try again.")]
    public void A_code_without_a_site_text_gets_its_default_text(string language, string detail) =>
        Assert.Equal(detail, Customize(FixedLanguage.Of(language), 404, "request.not_found").Detail);

    [Fact]
    public void The_site_text_wins_over_the_default_and_formats_its_arguments()
    {
        Assert.Equal(RateLimitedGerman, Customize(FixedLanguage.Of("de"), 429, "request.rate_limited", text: RetryAfter(3)).Detail);
        Assert.Equal(RateLimitedEnglish, Customize(FixedLanguage.Of("en"), 429, "request.rate_limited", text: RetryAfter(1)).Detail);
    }

    [Fact]
    public void A_site_key_without_a_text_falls_back_to_the_default_text()
    {
        var problem = Customize(FixedLanguage.Of("en"), 400, "request.invalid", text: ProblemText.Of("problems.request.invalid.not_a_key"));

        Assert.Equal("Something in the input is not right. Check it and try again.", problem.Detail);
    }

    [Theory]
    [InlineData("de", "Der Server hat mit Fehler 410 geantwortet. Versuch es später noch einmal.")]
    [InlineData("en", "The server answered with error 410. Try again later.")]
    public void A_status_without_a_code_of_its_own_gets_the_generic_text_with_the_status(string language, string detail)
    {
        var problem = Customize(FixedLanguage.Of(language), 410, code: null);

        Assert.Equal(("http.410", detail), (problem.Extensions[ProblemCodes.Extension], problem.Detail));
    }

    [Fact]
    public void A_core_code_without_any_text_throws_outside_production()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Customize(FixedLanguage.Of("de"), 400, "no.such_code", detail: "Site detail."));

        Assert.Equal("No problem text for no.such_code", error.Message);
    }

    [Fact]
    public void In_production_a_core_code_without_any_text_gets_the_generic_text_with_the_status_never_the_site_detail()
    {
        var problem = Customize(FixedLanguage.Of("de"), 400, "no.such_code", detail: "Site detail.", environment: "Production");

        Assert.Equal("Der Server hat mit Fehler 400 geantwortet. Versuch es später noch einmal.", problem.Detail);
    }

    [Fact]
    public void The_host_delegate_still_adds_the_code_first()
    {
        var problem = Customize(FixedLanguage.Of("de"), 409, code: null);

        Assert.Equal(("request.conflict", "Das wurde inzwischen geändert. Lade die Seite neu und versuch es noch einmal."),
            (problem.Extensions[ProblemCodes.Extension], problem.Detail));
    }

    [Fact]
    public void A_throwing_language_read_falls_back_to_accept_language()
    {
        var throwing = new FixedLanguage(_ => throw new InvalidOperationException("database down"));

        var problem = Customize(throwing, 429, "request.rate_limited", text: RetryAfter(3), acceptLanguage: "de-CH, en;q=0.5");

        Assert.Equal((RateLimitedGerman, 1), (problem.Detail, throwing.Calls));
    }

    [Fact]
    public void A_faulted_asynchronous_language_read_falls_back_to_accept_language()
    {
        var faulted = new FixedLanguage(_ => new ValueTask<string>(Task.FromException<string>(new TimeoutException())));

        var problem = Customize(faulted, 404, "request.not_found", acceptLanguage: "de");

        Assert.Equal("Das gibt es nicht. Lade die Seite neu und versuch es noch einmal.", problem.Detail);
    }

    [Fact]
    public void A_cancelled_language_read_falls_back_to_english_without_accept_language()
    {
        var cancelled = new FixedLanguage(_ => ValueTask.FromCanceled<string>(new CancellationToken(canceled: true)));

        var problem = Customize(cancelled, 429, "request.rate_limited", text: RetryAfter(1));

        Assert.Equal(RateLimitedEnglish, problem.Detail);
    }

    [Fact]
    public void A_middleware_problem_reads_only_accept_language()
    {
        var language = FixedLanguage.Of("en");

        var problem = Customize(language, 429, "request.rate_limited", text: RetryAfter(3), acceptLanguage: "de", headerOnly: true);

        Assert.Equal((RateLimitedGerman, 0), (problem.Detail, language.Calls));
    }

    [Fact]
    public void Fields_become_errors_keyed_by_name_from_text_else_literal_first_failure_first()
    {
        var problem = Customize(FixedLanguage.Of("de"), 400, "item.ordering_unavailable", fields:
        [
            new ProblemField("settings.EpisodeOrdering", ProblemText.Of("problems.item.ordering_unavailable.choices", ("value", "dvd"), ("choices", "file, tmdb.aired"))),
            new ProblemField("settings.Language", Literal: "Addon literal."),
            new ProblemField("settings.EpisodeOrdering", Literal: "A second failure of the same field."),
            new ProblemField("settings.Nothing"),
        ]);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["settings.EpisodeOrdering"] = "Die Episodenordnung „dvd“ ist nicht verfügbar. Wähl eine davon: file, tmdb.aired.",
                ["settings.Language"] = "Addon literal.",
            },
            Errors(problem));
        Assert.Equal("Diese Episodenordnung ist nicht verfügbar. Wähl eine andere Episodenordnung.", problem.Detail);
    }

    [Fact]
    public void Fields_become_errors_beside_the_replaced_core_detail()
    {
        var problem = Customize(FixedLanguage.Of("en"), 400, "item.setting_invalid", detail: "Site detail.",
            fields: [new ProblemField("Language", ProblemText.Of("problems.item.setting_invalid.language_tag", ("value", "german")))]);

        Assert.Equal(("This setting is not valid. Check the value and try again.", "“german” is not a language tag. Enter a tag like de-DE."),
            (problem.Detail, Errors(problem)["Language"]));
    }

    [Fact]
    public void No_fields_means_no_errors()
    {
        var problem = Customize(FixedLanguage.Of("en"), 400, "request.invalid", fields: [new ProblemField("name")]);

        Assert.False(problem.Extensions.ContainsKey(LocalizedProblemDetails.ErrorsExtension));
    }

    [Fact]
    public void An_existing_errors_extension_is_never_replaced()
    {
        var services = new ServiceCollection().AddSingleton<ILocalizedProblems>(Problems());
        using var provider = services.BuildServiceProvider();
        var blocks = new Dictionary<string, object?> { ["blocks"] = new[] { "x" } };
        var problem = new ProblemDetails { Status = 400, Extensions = { [ProblemCodes.Extension] = "catalogue.invalid", [LocalizedProblemDetails.ErrorsExtension] = blocks } };
        ProblemPayloads.Attach(problem, text: null, [new ProblemField("name", Literal: "Name.")]);

        LocalizedProblemDetails.Localize(new ProblemDetailsContext { HttpContext = new DefaultHttpContext { RequestServices = provider }, ProblemDetails = problem });

        Assert.Same(blocks, problem.Extensions[LocalizedProblemDetails.ErrorsExtension]);
    }

    [Fact]
    public void The_payload_is_taken_once()
    {
        var problem = new ProblemDetails();
        ProblemPayloads.Attach(problem, RetryAfter(2), fields: null);

        Assert.True(ProblemPayloads.TryTake(problem, out var payload));
        Assert.Equal(("problems.request.rate_limited.retry_after", (object?)2), (payload.Text!.Key, payload.Text.Arguments!["seconds"]));
        Assert.False(ProblemPayloads.TryTake(problem, out _));
    }
}
