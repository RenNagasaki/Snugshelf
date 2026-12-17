using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.LibraryTypes.Video.Tests;

public class ClipSettingsValidatorTests
{
    private readonly ClipSettingsValidator validator = new();

    private static JsonObject Settings(string json) => JsonNode.Parse(json)!.AsObject();

    [Theory]
    [InlineData("0")]
    [InlineData("6")]
    [InlineData("12")]
    [InlineData("16")]
    [InlineData("18")]
    [InlineData("null")]
    public void Clips_accept_an_age_stage_or_null(string value)
    {
        Assert.Null(validator.ValidateLibrarySettings(LibraryTypeNames.Clips, Settings($$"""{"DefaultAgeRating":{{value}}}""")));
    }

    [Theory]
    [InlineData("7")]
    [InlineData("16.5")]
    [InlineData("\"16\"")]
    [InlineData("true")]
    [InlineData("-6")]
    [InlineData("{}")]
    public void Clips_refuse_other_default_age_ratings(string value)
    {
        var error = validator.ValidateLibrarySettings(LibraryTypeNames.Clips, Settings($$"""{"DefaultAgeRating":{{value}}}"""));

        Assert.Equal(ItemErrors.SettingInvalid, error?.Code);
    }

    [Theory]
    [InlineData(LibraryTypeNames.Movies)]
    [InlineData(LibraryTypeNames.Shows)]
    public void Other_library_types_refuse_a_default_age_rating(string type)
    {
        var error = validator.ValidateLibrarySettings(type, Settings("""{"DefaultAgeRating":16}"""));

        Assert.Equal(new SettingsError(ItemErrors.SettingInvalid, "DefaultAgeRating is a setting of clips libraries."), error);
    }

    [Fact]
    public void Clips_without_the_key_are_valid()
    {
        Assert.Null(validator.ValidateLibrarySettings(LibraryTypeNames.Clips, Settings("{}")));
    }

    [Fact]
    public void Clips_refuse_a_metadata_language_other_types_keep_it()
    {
        var error = validator.ValidateLibrarySettings(LibraryTypeNames.Clips, Settings("""{"Language":"de-DE"}"""));

        Assert.Equal(new SettingsError(ItemErrors.SettingInvalid, "Language is not a setting of clips libraries."), error);
        Assert.Null(validator.ValidateLibrarySettings(LibraryTypeNames.Movies, Settings("""{"Language":"de-DE"}""")));
    }

    [Fact]
    public void Item_settings_are_not_checked()
    {
        Assert.Null(validator.ValidateItemSettings(VideoKinds.Clip, Settings("""{"DefaultAgeRating":7}""")));
    }
}
