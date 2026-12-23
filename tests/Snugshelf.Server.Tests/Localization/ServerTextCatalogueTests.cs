using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Localization;

/// <summary>The embedded de/en server texts (VIEWS.md 9): parity, ICU syntax, key constants, wording limits.</summary>
public sealed partial class ServerTextCatalogueTests
{
    private const string ProblemPrefix = "problems.";

    private static readonly ServerTextCatalogue Catalogue = ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly);

    [Fact]
    public void German_and_English_are_the_only_languages_and_have_the_same_keys()
    {
        Assert.Equal(["de", "en"], Catalogue.Texts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(
            Catalogue.Texts["en"].Keys.Order(StringComparer.Ordinal),
            Catalogue.Texts["de"].Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Problem texts (<c>problems.</c>) need no constant (D173): defaults are looked up by code and site keys are complete
    /// literals at sites outside the server too; <c>ProblemTextsTests</c> and <c>ServerTextUsageTests</c> guard them.
    /// </summary>
    [Fact]
    public void Every_key_constant_is_in_both_languages_and_every_key_but_the_problem_texts_has_a_constant()
    {
        var constants = KeyConstants();
        Assert.Equal(constants.Count, constants.Distinct(StringComparer.Ordinal).Count());
        foreach (var language in new[] { "de", "en" })
        {
            Assert.Empty(constants.Except(Catalogue.Texts[language].Keys, StringComparer.Ordinal));
            Assert.Empty(Catalogue.Texts[language].Keys.Where(k => !k.StartsWith(ProblemPrefix, StringComparison.Ordinal)).Except(constants, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Every_value_formats_as_icu_for_zero_one_and_many()
    {
        var texts = new ServerTexts(Catalogue, fallBackToEnglish: false);
        foreach (var (language, entries) in Catalogue.Texts)
            foreach (var key in entries.Keys)
                foreach (var value in new object[] { 0, 1, 2, 21 })
                {
                    var text = texts.Format(language, key, new AnyArgument(value));
                    Assert.False(string.IsNullOrWhiteSpace(text), $"{language}/{key}");
                    Assert.DoesNotContain('{', text);
                    Assert.DoesNotContain('}', text);
                }
    }

    [Fact]
    public void No_text_names_the_media_managers_or_says_download()
    {
        var hits = Catalogue.Texts
            .SelectMany(l => l.Value.Select(t => $"{l.Key}/{t.Key}: {t.Value}"))
            .Where(line => BannedWords().IsMatch(line.Split(": ", 2)[1]))
            .ToList();
        Assert.Empty(hits);
    }

    [Fact]
    public void A_key_in_two_files_of_one_language_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ServerTextCatalogue.From(
        [
            new ServerTextFile("de", "a.json", """{ "x.one": "A" }"""),
            new ServerTextFile("de", "b.json", """{ "x.one": "B" }"""),
        ]));
        Assert.Contains("'x.one'", error.Message, StringComparison.Ordinal);
        Assert.Contains("a.json", error.Message, StringComparison.Ordinal);
        Assert.Contains("b.json", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_key_in_two_languages_and_files_of_one_language_merge()
    {
        var catalogue = ServerTextCatalogue.From(
        [
            new ServerTextFile("de", "a.json", """{ "x.one": "Eins" }"""),
            new ServerTextFile("de", "b.json", """{ "x.two": "Zwei" }"""),
            new ServerTextFile("en", "a.json", """{ "x.one": "One" }"""),
        ]);
        Assert.Equal("Zwei", catalogue.Texts["de"]["x.two"]);
        Assert.Equal("Eins", catalogue.Texts["de"]["x.one"]);
        Assert.Equal("One", catalogue.Texts["en"]["x.one"]);
    }

    [Fact]
    public void A_non_string_value_is_refused() =>
        Assert.Throws<InvalidOperationException>(() => ServerTextCatalogue.From([new ServerTextFile("en", "a.json", """{ "x.one": 1 }""")]));

    [Fact]
    public void A_missing_key_reads_english_in_production_and_throws_elsewhere()
    {
        var catalogue = ServerTextCatalogue.From(
        [
            new ServerTextFile("de", "a.json", """{ "x.both": "Beide" }"""),
            new ServerTextFile("en", "a.json", """{ "x.both": "Both", "x.only_en": "Only English" }"""),
        ]);
        var production = new ServerTexts(catalogue, fallBackToEnglish: true);
        Assert.Equal("Only English", production.Format("de", "x.only_en"));
        Assert.Equal("x.nowhere", production.Format("de", "x.nowhere"));
        Assert.Equal("Beide", production.Format("de", "x.both"));
        Assert.Equal("Both", production.Format("fr", "x.both"));

        var strict = new ServerTexts(catalogue, fallBackToEnglish: false);
        Assert.Throws<KeyNotFoundException>(() => strict.Format("de", "x.only_en"));
    }

    private static List<string> KeyConstants() =>
        [.. typeof(TextKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)];

    [GeneratedRegex(@"\b(sonarr|radarr|arr)\b|download", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BannedWords();

    /// <summary>Answers every argument name with the same value, so a pattern formats without knowing its arguments.</summary>
    private sealed class AnyArgument(object value) : IReadOnlyDictionary<string, object?>
    {
        public object? this[string key] => value;

        public IEnumerable<string> Keys => [];

        public IEnumerable<object?> Values => [];

        public int Count => 0;

        public bool ContainsKey(string key) => true;

        public bool TryGetValue(string key, out object? result)
        {
            result = value;
            return true;
        }

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => Enumerable.Empty<KeyValuePair<string, object?>>().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
