using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Localization;

/// <summary>Server-localized problem details of the M8 codes (VIEWS.md 9.3).</summary>
public sealed class LocalizedProblemsTests
{
    private readonly LocalizedProblems _problems = new(new ServerTexts(
        ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly), fallBackToEnglish: false));

    [Theory]
    [InlineData("view.catalogue_required")]
    [InlineData("view.not_found")]
    [InlineData("view.format_unsupported")]
    [InlineData("catalogue.unknown")]
    [InlineData("catalogue.primitives_missing")]
    [InlineData("social.report_own")]
    [InlineData("social.block_self")]
    [InlineData("social.block_unknown_user")]
    public void Every_new_code_has_a_german_and_a_different_english_detail(string code)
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
    }

    [Theory]
    [InlineData("request.invalid")]
    [InlineData("not_found")]
    [InlineData("")]
    public void Codes_without_a_text_keep_their_detail(string code) => Assert.Null(_problems.Detail(code, "de"));
}
