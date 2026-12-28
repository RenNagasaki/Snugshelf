using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata;
using Snugshelf.Server.Localization;

namespace Snugshelf.IntegrationTests.Problems;

/// <summary>
/// The metadata settings validator of the running host names its site text and the refused settings key (D173 "Settings
/// fields"): the key relative and unprefixed, the field text the same site text, and every site text formats in both
/// languages. SQLite only: the validator reads no rows.
/// </summary>
public sealed class SettingsProblemTextTests(PostgresFixture postgres)
{
    private static Library Library(string type) => new() { Name = "Library", Type = type, Settings = "{}" };

    private static async Task<(ItemHost Host, MetadataSettingsValidator Validator, IServerTexts Texts)> StartAsync(PostgresFixture postgres)
    {
        var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        return (host, host.Host.Services.GetRequiredService<MetadataSettingsValidator>(), host.Host.Services.GetRequiredService<IServerTexts>());
    }

    [Fact]
    public async Task Every_refusal_names_its_site_text_and_the_relative_settings_key()
    {
        var (host, validator, _) = await StartAsync(postgres);
        await using var _ = host;

        var refusals = new[]
        {
            (VideoTypeNames.Movies, new JsonObject { ["Language"] = "german" }, ItemErrors.SettingInvalid, "problems.item.setting_invalid.language_tag", "Language"),
            (VideoTypeNames.Movies, new JsonObject { ["FileNumbering"] = "tvdb.aired" }, ItemErrors.SettingInvalid, "problems.item.setting_invalid.file_numbering_shows_only", "FileNumbering"),
            (VideoTypeNames.Shows, new JsonObject { ["FileNumbering"] = "aired" }, ItemErrors.SettingInvalid, "problems.item.setting_invalid.file_numbering_pair", "FileNumbering"),
            (VideoTypeNames.Movies, new JsonObject { ["EpisodeOrdering"] = "file" }, ItemErrors.SettingInvalid, "problems.item.setting_invalid.episode_ordering_shows_only", "EpisodeOrdering"),
            (VideoTypeNames.Shows, new JsonObject { ["EpisodeOrdering"] = "tvdb.dvd" }, ItemErrors.OrderingUnavailable, "problems.item.ordering_unavailable.choices", "EpisodeOrdering"),
            (VideoTypeNames.Shows, new JsonObject { ["MetadataProviders"] = "nfo" }, LibrarySettingsErrors.SettingsInvalid, "problems.library.settings_invalid.providers_not_list", "MetadataProviders"),
            (VideoTypeNames.Shows, new JsonObject { ["MetadataProviders"] = new JsonArray("nfo", "nfo") }, LibrarySettingsErrors.SettingsInvalid, "problems.library.settings_invalid.provider_twice", "MetadataProviders"),
            (VideoTypeNames.Shows, new JsonObject { ["MetadataProviders"] = new JsonArray("unknown") }, LibrarySettingsErrors.SettingsInvalid, "problems.library.settings_invalid.provider_unknown", "MetadataProviders"),
        };

        foreach (var (type, settings, code, key, field) in refusals)
        {
            var error = validator.ValidateLibrarySettings(Library(type), settings);
            Assert.NotNull(error);
            Assert.Equal((code, key, field), (error.Code, error.Text?.Key, error.Field?.Name));
            Assert.Same(error.Text, error.Field!.Text);
        }
    }

    [Fact]
    public async Task The_ordering_site_text_names_the_sent_value_and_the_choices_in_both_languages()
    {
        var (host, validator, texts) = await StartAsync(postgres);
        await using var _ = host;

        var error = validator.ValidateLibrarySettings(Library(VideoTypeNames.Shows), new JsonObject { ["EpisodeOrdering"] = "tvdb.dvd" })!;
        var choices = string.Join(", ", validator.Available(VideoTypeNames.Shows, null));

        Assert.Equal(new Dictionary<string, object?> { ["value"] = "tvdb.dvd", ["choices"] = choices }, error.Text!.Arguments);
        Assert.Equal($"Die Episodenordnung „tvdb.dvd“ ist nicht verfügbar. Wähl eine davon: {choices}.", texts.Format("de", error.Text.Key, error.Text.Arguments));
        Assert.Equal($"The episode ordering “tvdb.dvd” is not available. Choose one of: {choices}.", texts.Format("en", error.Text.Key, error.Text.Arguments));
    }

    [Fact]
    public async Task A_refused_item_setting_names_the_same_settings_key()
    {
        var (host, validator, texts) = await StartAsync(postgres);
        await using var _ = host;

        var error = validator.ValidateItemSettings(Library(VideoTypeNames.Movies), ItemKind.Parse("movie"), new JsonObject { ["EpisodeOrdering"] = "file" }, storedExtra: null)!;

        Assert.Equal((ItemErrors.SettingInvalid, "EpisodeOrdering"), (error.Code, error.Field!.Name));
        Assert.Equal("Die Episodenordnung ist eine Einstellung von Serien. Entferne sie hier.", texts.Format("de", error.Field.Text!.Key));
    }

    [Fact]
    public async Task A_non_string_value_is_shown_as_json_and_a_string_without_quotes()
    {
        var (host, validator, _) = await StartAsync(postgres);
        await using var _ = host;

        var number = validator.ValidateLibrarySettings(Library(VideoTypeNames.Shows), new JsonObject { ["EpisodeOrdering"] = 5 })!;
        var text = validator.ValidateLibrarySettings(Library(VideoTypeNames.Movies), new JsonObject { ["Language"] = "german" })!;

        Assert.Equal(("5", "german"), (number.Text!.Arguments!["value"], text.Text!.Arguments!["value"]));
    }
}
