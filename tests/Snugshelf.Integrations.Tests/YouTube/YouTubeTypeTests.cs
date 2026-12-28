using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Integrations.YouTube;

namespace Snugshelf.Integrations.Tests.YouTube;

/// <summary>The built-in library type <c>youtube</c> (D155 (i), D164): no folders, items or kinds, and no video settings.</summary>
public sealed class YouTubeTypeTests
{
    private readonly YouTubeType type = new();

    private static JsonObject Settings(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void The_type_has_no_folders_items_kinds_or_default_providers_and_parses_nothing()
    {
        ILibraryType contract = type;

        Assert.Equal((LibraryTypeNames.YouTube, false, false), (contract.Name, contract.HasFolders, contract.HasItems));
        Assert.Empty(contract.Kinds);
        Assert.Empty(contract.DefaultMetadataProviders);
        Assert.Null(contract.ParsePath("a.mkv"));
    }

    [Theory]
    [InlineData("16")]
    [InlineData("7")]
    [InlineData("null")]
    public void A_default_age_rating_is_refused_with_any_value(string value) =>
        Assert.Equal(new SettingsProblem(ItemErrors.SettingInvalid, "DefaultAgeRating", "DefaultAgeRating is a setting of clips libraries."),
            type.ValidateLibrarySettings(Settings($$"""{"DefaultAgeRating":{{value}}}""")));

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("\"yes\"")]
    public void An_anime_switch_is_refused_with_any_value_but_null(string value) =>
        Assert.Equal(new SettingsProblem(ItemErrors.SettingInvalid, "Anime", "Anime is a setting of movie and show libraries."),
            type.ValidateLibrarySettings(Settings($$"""{"Anime":{{value}}}""")));

    [Fact]
    public void The_default_age_rating_is_reported_before_the_anime_switch() =>
        Assert.Equal("DefaultAgeRating", type.ValidateLibrarySettings(Settings("""{"Anime":true,"DefaultAgeRating":16}"""))?.Field);

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"Anime":null}""")]
    [InlineData("""{"Language":"de-DE","Other":1}""")]
    public void Other_settings_are_accepted(string json) => Assert.Null(type.ValidateLibrarySettings(Settings(json)));

    [Fact]
    public void No_setting_affects_the_identity()
    {
        var before = Settings("""{"Other":1}""");
        var after = Settings("""{"Other":2}""");

        Assert.Equal((SettingsImpact.None, SettingsImpact.None), (type.LibrarySettingsImpact(before, after), type.ItemSettingsImpact(before, after)));
    }

    [Fact]
    public void The_integrations_module_registers_the_type_once()
    {
        var services = new ServiceCollection();

        services.AddSnugshelfYouTube();

        Assert.Equal([typeof(YouTubeType)], services.Where(d => d.ServiceType == typeof(ILibraryType)).Select(d => d.ImplementationType));
    }
}
