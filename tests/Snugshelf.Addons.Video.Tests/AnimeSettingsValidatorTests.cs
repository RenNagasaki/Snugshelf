using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video.Tests;

public class AnimeSettingsValidatorTests
{
    private readonly AnimeSettingsValidator validator = new();

    private static JsonObject Settings(string json) => JsonNode.Parse(json)!.AsObject();

    [Theory]
    [InlineData(VideoTypeNames.Movies, "true")]
    [InlineData(VideoTypeNames.Shows, "false")]
    [InlineData(VideoTypeNames.Shows, "null")]
    [InlineData(VideoTypeNames.Clips, "null")]
    public void Movies_and_shows_accept_true_or_false(string type, string value) =>
        Assert.Null(validator.ValidateLibrarySettings(type, Settings($$"""{"Anime":{{value}}}""")));

    [Theory]
    [InlineData(VideoTypeNames.Clips)]
    [InlineData(VideoTypeNames.Movies)]
    public void Without_the_key_nothing_is_checked(string type) =>
        Assert.Null(validator.ValidateLibrarySettings(type, Settings("""{"Other":1}""")));

    [Theory]
    [InlineData(VideoTypeNames.Movies, "\"true\"")]
    [InlineData(VideoTypeNames.Shows, "1")]
    [InlineData(VideoTypeNames.Shows, "{}")]
    [InlineData(VideoTypeNames.Clips, "true")]
    [InlineData(VideoTypeNames.Clips, "false")]
    public void Other_values_and_other_types_are_refused_naming_the_key(string type, string value)
    {
        var error = validator.ValidateLibrarySettings(type, Settings($$"""{"Anime":{{value}}}"""));

        Assert.Equal(("item.setting_invalid", "Anime"), (error?.Code, error?.Field));
    }
}
