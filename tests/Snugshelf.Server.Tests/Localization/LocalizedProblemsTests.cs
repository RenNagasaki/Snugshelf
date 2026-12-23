using System.Reflection;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Localization;

/// <summary>Server-localized problem details (VIEWS.md 9.3, D173): default texts, site texts and the generic status text.</summary>
public sealed class LocalizedProblemsTests
{
    private readonly LocalizedProblems _problems = new(new ServerTexts(
        ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly), fallBackToEnglish: false));

    /// <summary>The codes whose default text T1a owns: every <see cref="ProblemCodes"/> constant, the D163 codes and the three settings codes.</summary>
    public static TheoryData<string> OwnedCodes()
    {
        var codes = typeof(ProblemCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true } && f.Name != nameof(ProblemCodes.Extension))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Concat(
            [
                "view.catalogue_required", "view.not_found", "view.format_unsupported", "catalogue.unknown", "catalogue.primitives_missing",
                "social.report_own", "social.block_self", "social.block_unknown_user",
                ItemErrors.SettingInvalid, LibrarySettingsErrors.SettingsInvalid, ItemErrors.OrderingUnavailable,
            ]);
        return [.. codes];
    }

    [Fact]
    public void The_owned_codes_are_the_38_constants_the_8_d163_codes_and_the_3_settings_codes() =>
        Assert.Equal(49, OwnedCodes().Count);

    [Theory]
    [MemberData(nameof(OwnedCodes))]
    public void Every_owned_code_has_a_german_and_a_different_english_detail(string code)
    {
        var german = _problems.Detail(code, "de");
        var english = _problems.Detail(code, "en");
        Assert.NotNull(german);
        Assert.NotNull(english);
        Assert.NotEqual(german, english);
        Assert.EndsWith(".", german, StringComparison.Ordinal);
        Assert.EndsWith(".", english, StringComparison.Ordinal);
    }

    [Fact]
    public void Concrete_texts_of_not_found()
    {
        Assert.Equal("Diese Seite gibt es nicht. Geh zurück zur vorigen Seite.", _problems.Detail("view.not_found", "de"));
        Assert.Equal("This page does not exist. Go back to the previous page.", _problems.Detail("view.not_found", "en"));
        Assert.Equal("This page does not exist. Go back to the previous page.", _problems.Detail("view.not_found", "fr"));
        Assert.Equal("Das gibt es nicht. Lade die Seite neu und versuch es noch einmal.", _problems.Detail(ProblemCodes.NotFound, "de"));
    }

    [Theory]
    [InlineData("not_found")]
    [InlineData("no.such_code")]
    [InlineData("")]
    public void Codes_without_a_text_have_no_detail(string code) => Assert.Null(_problems.Detail(code, "de"));

    [Theory]
    [InlineData("de", 1, "Zu viele Aufrufe in kurzer Zeit. Versuch es in 1 Sekunde noch einmal.")]
    [InlineData("de", 30, "Zu viele Aufrufe in kurzer Zeit. Versuch es in 30 Sekunden noch einmal.")]
    [InlineData("en", 1, "Too many requests in a short time. Try again in 1 second.")]
    [InlineData("en", 30, "Too many requests in a short time. Try again in 30 seconds.")]
    public void A_site_text_formats_its_plural_argument(string language, int seconds, string expected) =>
        Assert.Equal(expected, _problems.Format(ProblemText.Of("problems.request.rate_limited.retry_after", ("seconds", seconds)), language));

    [Fact]
    public void A_site_key_without_a_text_formats_to_nothing() =>
        Assert.Null(_problems.Format(ProblemText.Of("problems.request.invalid.not_a_key"), "de"));

    [Theory]
    [InlineData("de", "Der Server hat mit Fehler 402 geantwortet. Versuch es später noch einmal.")]
    [InlineData("en", "The server answered with error 402. Try again later.")]
    [InlineData("fr", "The server answered with error 402. Try again later.")]
    public void The_generic_text_names_the_status(string language, string expected) =>
        Assert.Equal(expected, _problems.Generic(402, language));

    [Theory]
    [InlineData("de", "Die Episodenordnung „dvd“ ist nicht verfügbar. Wähl eine davon: file, tmdb.aired.")]
    [InlineData("en", "The episode ordering “dvd” is not available. Choose one of: file, tmdb.aired.")]
    public void The_settings_site_texts_quote_the_value_typographically(string language, string expected) =>
        Assert.Equal(expected, _problems.Format(
            ProblemText.Of("problems.item.ordering_unavailable.choices", ("value", "dvd"), ("choices", "file, tmdb.aired")), language));
}
