using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// The Library fixture (<c>org.example.books</c>, contract 1.4.0) loads next to the Old conflict fixture: each runs its
/// own Humanizer, its library type and kinds are registered, its translations answer per language with fallback. Both
/// providers.
/// </summary>
public sealed class LibraryFixtureLoadTests(PostgresFixture postgres)
{
    private sealed record BooksInfo(string AddonId, string LibraryVersion, string LibraryLoadContext, Guid AbstractionsMvid,
        string AbstractionsLoadContext, string Humanized);

    private static string LibraryVersionIn(AddonFixture fixture) =>
        AssemblyName.GetAssemblyName(Path.Combine(fixture.Output, "Humanizer.dll")).Version!.ToString();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_library_fixture_runs_its_own_humanizer_next_to_the_old_fixture(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library, AddonFixture.Old);

        var books = await host.ReadAsync<BooksInfo>(await host.AddonAsync(HttpMethod.Get, AddonFixture.Library.Id, "info"));
        var old = await host.ReadAsync<BooksInfo>(await host.AddonAsync(HttpMethod.Get, AddonFixture.Old.Id, "info"));

        Assert.Equal(("2.14.0.0", "2.8.0.0"), (LibraryVersionIn(AddonFixture.Library), LibraryVersionIn(AddonFixture.Old)));
        Assert.Equal(new BooksInfo(AddonFixture.Library.Id, "2.14.0.0", "addon:" + AddonFixture.Library.Id,
            typeof(IAddon).Assembly.ManifestModule.ModuleVersionId, "Default", "books fixture stats"), books);
        Assert.Equal("2.8.0.0", old.LibraryVersion);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_books_library_type_registers_its_kinds_and_parses_paths(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);

        var types = host.Host.Services.GetRequiredService<AddonRegistry>().LibraryTypes;
        Assert.Equal(["movies", "shows", "clips", "youtube", "books"], types.Select(t => t.Type.Name));
        var (addon, type) = types[^1];

        Assert.Equal((AddonFixture.Library.Id, "books"), (addon.Id, type.Name));
        Assert.Equal(
        [
            new KindDescriptor("book-series", KindRole.Series, KindFlags.Listed),
            new KindDescriptor("book-volume", KindRole.SeriesGroup, KindFlags.Listed),
            new KindDescriptor("book", KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader),
            new KindDescriptor("booklet", KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, engine: Engines.PageReader),
        ], type.Kinds);
        Assert.Equal(new ParsedPath(
        [
            new ParsedLevel("book-series", "Saga"),
            new ParsedLevel("book-volume", "Volume 02", indexNumber: 2),
            new ParsedLevel("book", "Third", indexNumber: 3, parentIndexNumber: 2),
        ], "Saga"), type.Type.ParsePath("Saga/Volume 02/03 Third.pdf"));
        Assert.Null(type.Type.ParsePath("Saga/cover.jpg"));
        Assert.Equal(new SettingsProblem("shelf_color_invalid", "shelfColor", "shelfColor is a text of at most 20 characters."),
            type.Type.ValidateLibrarySettings(new JsonObject { ["shelfColor"] = new string('r', 21) }));
        Assert.Null(type.Type.ValidateLibrarySettings(new JsonObject { ["shelfColor"] = new string('r', 20) }));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_fixture_texts_answer_per_language_with_english_and_key_fallback(DatabaseKind kind)
    {
        await using var host = await AddonFixtures.StartWithAsync(kind, postgres, AddonFixture.Library);

        var texts = host.Host.Services.GetRequiredService<AddonRegistry>().Find(AddonFixture.Library.Id)!.Texts;

        Assert.Equal(["de", "en"], texts.Languages.Order(StringComparer.Ordinal));
        Assert.Equal(
            ("Bücher", "Bücher", "Books", "3 Bücher", "1 book", "missing.key"),
            (texts.Format("de", "libraryTypes.books"), texts.Format("de-AT", "libraryTypes.books"), texts.Format("fr", "libraryTypes.books"),
                texts.Format("de", "stats.count", new Dictionary<string, object?> { ["count"] = 3 }),
                texts.Format("en", "stats.count", new Dictionary<string, object?> { ["count"] = 1 }),
                texts.Format("de", "missing.key")));
    }
}

/// <summary>Loading and formatting of addon translation files (ADDONS.md 5.5): file rules, ICU check, fallback order.</summary>
public sealed class AddonTextsTests
{
    private static AddonTexts From(params (string Language, string Json)[] files) => AddonTexts.From(files);

    [Fact]
    public void A_key_missing_in_the_language_falls_back_to_english_then_to_the_key()
    {
        var texts = From(("en", """{ "a": "A", "b": "B {n}" }"""), ("de", """{ "a": "Ä" }"""));

        Assert.Equal(("Ä", "B 7", "c"), (texts.Format("de", "a"), texts.Format("de", "b", new Dictionary<string, object?> { ["n"] = 7 }), texts.Format("de", "c")));
        Assert.Equal((true, false), (texts.Contains("de", "a"), texts.Contains("de", "b")));
    }

    [Fact]
    public void A_region_tag_uses_its_own_file_before_the_primary_language()
    {
        var texts = From(("en", """{ "a": "A" }"""), ("de", """{ "a": "Ä" }"""), ("de-at", """{ "a": "Ö" }"""));

        Assert.Equal(("Ö", "Ä"), (texts.Format("de-AT", "a"), texts.Format("de-CH", "a")));
    }

    [Theory]
    [InlineData("de", """{ "count": "{count, plural, one {ein Heft}" }""", "translations/de.json: 'count' is no valid ICU message")]
    [InlineData("DE", """{ "a": "A" }""", "translations/DE.json: the file name is no lowercase language tag")]
    [InlineData("en", """[ "a" ]""", "translations/en.json is not a JSON object.")]
    [InlineData("en", """{ "a": 1 }""", "translations/en.json: 'a' is not a string.")]
    [InlineData("en", """{ "a": "A", "a": "B" }""", "translations/en.json: 'a' appears twice.")]
    [InlineData("en", """{ "a": """, "translations/en.json is not valid JSON")]
    public void An_invalid_file_is_refused_with_the_reason(string language, string json, string reason)
    {
        var error = Assert.Throws<AddonTextsException>(() => From((language, json)));

        Assert.StartsWith(reason, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_addon_without_a_translations_folder_has_no_texts()
    {
        var folder = Directory.CreateTempSubdirectory("addon-texts-").FullName;
        try
        {
            var texts = AddonTexts.Load(folder);

            Assert.Empty(texts.Languages);
            Assert.Equal("a", texts.Format("en", "a"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
