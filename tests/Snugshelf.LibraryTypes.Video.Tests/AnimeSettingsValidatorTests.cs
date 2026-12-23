using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;

namespace Snugshelf.LibraryTypes.Video.Tests;

public class AnimeSettingsValidatorTests
{
    private readonly AnimeSettingsValidator validator = new();

    private static JsonObject Settings(string json) => JsonNode.Parse(json)!.AsObject();

    [Theory]
    [InlineData(LibraryTypeNames.Movies, "true")]
    [InlineData(LibraryTypeNames.Shows, "false")]
    [InlineData(LibraryTypeNames.Shows, "null")]
    [InlineData(LibraryTypeNames.Clips, "null")]
    public void Movies_and_shows_accept_true_or_false(string type, string value) =>
        Assert.Null(validator.ValidateLibrarySettings(type, Settings($$"""{"Anime":{{value}}}""")));

    [Theory]
    [InlineData(LibraryTypeNames.Clips)]
    [InlineData(LibraryTypeNames.Movies)]
    public void Without_the_key_nothing_is_checked(string type) =>
        Assert.Null(validator.ValidateLibrarySettings(type, Settings("""{"Other":1}""")));

    [Theory]
    [InlineData(LibraryTypeNames.Movies, "\"true\"")]
    [InlineData(LibraryTypeNames.Shows, "1")]
    [InlineData(LibraryTypeNames.Shows, "{}")]
    [InlineData(LibraryTypeNames.Clips, "true")]
    [InlineData(LibraryTypeNames.Clips, "false")]
    public void Other_values_and_other_types_are_refused_naming_the_key(string type, string value)
    {
        var error = validator.ValidateLibrarySettings(type, Settings($$"""{"Anime":{{value}}}"""));

        Assert.Equal((ItemErrors.SettingInvalid, "Anime"), (error?.Code, error?.Field));
    }
}
