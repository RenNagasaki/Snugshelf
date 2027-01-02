using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// Plex is the addon <c>snugshelf.plex</c>: in <c>src</c> its name appears in identifiers and string literals of C# files
/// and in JSON files only in the files below, each for the reason of its group (<see cref="NameMentions"/>). A new file
/// needs a decision which group it belongs to, never just a line.
/// </summary>
public sealed partial class PlexMentions
{
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["the addon"] = ["src/Snugshelf.Addons.Plex/"],
        ["the token setting Import:Plex:Token and the source connections it applies to"] =
        [
            "src/Snugshelf.Core/Configuration/SnugshelfSettings.cs",
            "src/Snugshelf.Import/Sources/ImportSourceConnections.cs",
        ],
        ["the reserved type of the addon"] = ["src/Snugshelf.Core/Import/Registry/ReservedImportSources.cs"],
        ["the copy of the client identifier with its old column and the migrations"] =
        [
            "src/Snugshelf.Core/Entities/ServerSettings.cs",
            "src/Snugshelf.Data/Configurations/ServerSettingsConfiguration.cs",
            "src/Snugshelf.Data.Postgres/Migrations/",
            "src/Snugshelf.Data.Sqlite/Migrations/",
            "src/Snugshelf.Server/Addons/FirstPartyData/FirstPartyDataRegistration.cs",
            "src/Snugshelf.Server/Addons/FirstPartyData/PlexDataCopy.cs",
            "src/Snugshelf.Server/SnugshelfHost.cs",
        ],
        ["the texts of the settings section"] =
        [
            "src/Snugshelf.Server/Localization/Texts/de/view.other.json",
            "src/Snugshelf.Server/Localization/Texts/en/view.other.json",
        ],
        ["the WebUI page /account/plex and the settings section that links to it"] =
        [
            "src/Snugshelf.Server/Views/Routes/Other/SettingsSelfImportViewRoute.cs",
            "src/Snugshelf.Server/Views/Routes/Other/WebUiPages.cs",
        ],
    };

    [Fact]
    public void Only_the_listed_files_name_plex_and_every_entry_is_needed() => NameMentions.AssertOnlyIn(Name(), Allowed);

    [Theory]
    [InlineData("src/Snugshelf.Import/Plex/PlexSource.cs", "namespace Snugshelf.Import.Plex;")]
    [InlineData("src/Snugshelf.Import/ImportModule.cs", "services.AddSnugshelfPlexSource();")]
    [InlineData("src/Snugshelf.Import/Runs/ImportRunJob.cs", "if (source.Type == \"plex\") return;")]
    [InlineData("src/Snugshelf.Server/Localization/Texts/en/labels.json", "\"labels.source\": \"Plex\"")]
    public void A_mention_in_any_other_file_is_a_violation(string file, string line)
    {
        var mentions = NameMentions.Lines(Name(), file, "\n" + line).Select(l => (file, l)).ToList();

        Assert.Equal([$"not listed: {file}:2"], NameMentions.Violations(mentions, Allowed).Where(v => v.StartsWith("not listed", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_scan_reports_names_types_hosts_and_codes_and_no_other_word()
    {
        const string Sample = """
            var a = "plex"; // plex
            // Plex, plex.tv
            var b = "\"Type\" = 'plex'"; services.AddSingleton<IPlexGuidCache>();
            var c = settings.PlexClientIdentifier;
            const string D = "snugshelf.plex";
            var e = "plex.rate_limited"; var f = "/account/plex";
            var g = "https://plex.tv/api"; var h = "X-Plex-Token";
            var i = "com.plexapp.agents.imdb://tt1"; var j = _plex;
            const string PLEX_URL = "x"; var k = myPlexToken;
            var l = "https://tvthemes.plexapp.com/";
            var m = new ComplexType(); var n = "complex" + COMPLEX + multiplex + perplexed + Plexus + "plexiglass";
            """;

        Assert.Equal([1, 3, 4, 5, 6, 7, 8, 9], NameMentions.Lines(Name(), "a.cs", Sample));
        Assert.Equal([2, 3], NameMentions.Lines(Name(), "a.json", "{\n\"a\": \"Plex\",\n\"errors.plex.x\": \"\",\n\"c\": \"complex\"\n}"));
    }

    // tvthemes.plexapp.com is the theme song host of the video addon, no part of the Plex integration.
    [GeneratedRegex("(?<![A-Za-z]|tvthemes\\.)plex(?:app|tv)?(?![a-z])|Plex(?![a-z])|(?<![A-Z])PLEX(?![A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
