using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Localization;

namespace Snugshelf.Server.Tests.Addons;

/// <summary>
/// The settings error a contract library type's refusal becomes (D173 "Settings fields"): the field keeps the settings key
/// as validated, an addon field carries the addon-prefixed code for the addon's translation, a built-in field the default
/// setting text, both the English detail as literal. A first-party type (<c>snugshelf.*</c>) answers a code with a core
/// text like a built-in one and any other code like an addon.
/// </summary>
public sealed class ContractLibraryTypeSettingsTests
{
    private const string AddonId = "org.example.books";
    private const string FirstPartyId = "snugshelf.tapes";

    [Fact]
    public void An_addon_library_settings_refusal_names_the_relative_key_with_the_prefixed_addon_code_and_the_detail_as_literal()
    {
        var handler = AddonHandler(new SettingsProblem("narrator_unknown", "Narrator", "Narrator 'x' is not known."));

        Assert.Equal(
            new SettingsError("org.example.books.narrator_unknown", "Narrator 'x' is not known.",
                Field: new ProblemField("Narrator", AddonCode: "org.example.books.narrator_unknown", Literal: "Narrator 'x' is not known.")),
            handler.ValidateLibrarySettings(new JsonObject()));
    }

    [Fact]
    public void An_addon_item_settings_refusal_keeps_the_key_unprefixed_and_without_detail_has_no_literal()
    {
        var handler = AddonHandler(new SettingsProblem("reader_missing", "Reader"));

        Assert.Equal(
            new SettingsError("org.example.books.reader_missing", "reader_missing",
                Field: new ProblemField("Reader", AddonCode: "org.example.books.reader_missing")),
            handler.ValidateItemSettings(ItemKind.Parse("book"), new JsonObject()));
    }

    [Fact]
    public void A_built_in_refusal_keeps_its_code_and_gives_the_field_the_default_setting_text()
    {
        var handler = ContractLibraryTypes.BuiltIn(new RefusingType(new SettingsProblem("item.setting_invalid", "Anime", "Anime '1' is not true or false.")));

        Assert.Equal(
            new SettingsError("item.setting_invalid", "Anime '1' is not true or false.",
                Field: new ProblemField("Anime", new ProblemText("problems.item.setting_invalid"), Literal: "Anime '1' is not true or false.")),
            handler.ValidateLibrarySettings(new JsonObject()));
    }

    [Fact]
    public void A_first_party_refusal_with_a_core_code_equals_the_built_in_one()
    {
        var handler = AddonHandler(new SettingsProblem("item.setting_invalid", "Anime", "Anime '1' is not true or false."), FirstPartyId);
        var expected = new SettingsError("item.setting_invalid", "Anime '1' is not true or false.",
            Field: new ProblemField("Anime", new ProblemText("problems.item.setting_invalid"), Literal: "Anime '1' is not true or false."));

        Assert.Equal(expected, handler.ValidateLibrarySettings(new JsonObject()));
        Assert.Equal(expected, handler.ValidateItemSettings(ItemKind.Parse("tape"), new JsonObject()));
    }

    [Theory]
    [InlineData(FirstPartyId, "speed_unknown", "snugshelf.tapes.speed_unknown")]
    [InlineData(AddonId, "item.setting_invalid", "org.example.books.item.setting_invalid")]
    [InlineData("snugshelfish.books", "item.setting_invalid", "snugshelfish.books.item.setting_invalid")]
    public void A_first_party_code_without_a_core_text_and_a_core_code_of_any_other_addon_get_the_prefix(string addonId, string code, string expected)
    {
        Assert.Equal(
            new SettingsError(expected, "Refused.", Field: new ProblemField("Speed", AddonCode: expected, Literal: "Refused.")),
            AddonHandler(new SettingsProblem(code, "Speed", "Refused."), addonId).ValidateLibrarySettings(new JsonObject()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_refusal_without_a_settings_key_has_no_field(string? field)
    {
        Assert.Equal(
            new SettingsError("org.example.books.too_many", "At most 3 shelves."),
            AddonHandler(new SettingsProblem("too_many", field, "At most 3 shelves.")).ValidateLibrarySettings(new JsonObject()));
        Assert.Equal(
            new SettingsError("item.setting_invalid", "Language is not a setting of clips libraries."),
            ContractLibraryTypes.BuiltIn(new RefusingType(new SettingsProblem("item.setting_invalid", field, "Language is not a setting of clips libraries.")))
                .ValidateLibrarySettings(new JsonObject()));
    }

    [Fact]
    public void Valid_settings_give_no_error()
    {
        Assert.Null(AddonHandler(null).ValidateLibrarySettings(new JsonObject()));
    }

    private static ContractLibraryTypeHandler AddonHandler(SettingsProblem? problem, string addonId = AddonId) =>
        new(new RefusingType(problem), [], addonId,
            new AddonFailureGuard(new ServiceCollection().BuildServiceProvider(), TimeProvider.System, NullLogger<AddonFailureGuard>.Instance),
            new ServerTexts(ServerTextCatalogue.FromAssembly(typeof(ServerTextCatalogue).Assembly), fallBackToEnglish: false));

    private sealed class RefusingType(SettingsProblem? problem) : ILibraryType
    {
        public string Name => "books";

        public IReadOnlyList<KindDescriptor> Kinds => [];

        public bool HasFolders => true;

        public bool HasItems => false;

        public ParsedPath? ParsePath(string relativePath) => null;

        public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

        public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

        public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => problem;

        public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => problem;
    }
}
