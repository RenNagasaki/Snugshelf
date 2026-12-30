using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// YouTube is the addon <c>snugshelf.youtube</c>: in <c>src</c> its name appears in any case in identifiers and string
/// literals (comments do not count) of C# files and in JSON files only in the files below, each for the reason of its
/// group (<see cref="NameMentions"/>). A new file needs a decision which group it belongs to, never just a line.
/// </summary>
public sealed partial class YouTubeMentions
{
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["the addon"] = ["src/Snugshelf.Addons.YouTube/"],
        ["the host operations with schemas, codes and registration"] =
        [
            "src/Snugshelf.Server/Api/YouTubeLegacyEndpoints.cs",
            "src/Snugshelf.Server/Api/YouTubeProblemCodes.cs",
            "src/Snugshelf.Server/Api/YouTubeSchemas.cs",
            "src/Snugshelf.Server/SnugshelfHost.cs",
        ],
        ["the enriched models of the operations and their model routes"] = ["src/Snugshelf.Server/Views/Enrichment/"],
        ["the engine name"] =
        [
            "src/Snugshelf.Addons.Abstractions/LibraryTypes/KindDescriptor.cs",
            "src/Snugshelf.Server/Views/Resolution/ViewEngines.cs",
        ],
        ["the data copy and the check of the old rows"] =
        [
            "src/Snugshelf.Data/YouTube/YouTubeOldRows.cs",
            "src/Snugshelf.Data/YouTube/YouTubeOldRowsStep.cs",
            "src/Snugshelf.Data/YouTube/YouTubeStoreLayout.cs",
            "src/Snugshelf.Server/Addons/FirstPartyData/FirstPartyDataRegistration.cs",
            "src/Snugshelf.Server/Addons/FirstPartyData/YouTubeDataCopy.cs",
            "src/Snugshelf.Server/Addons/FirstPartyData/YouTubeOldRowsCheck.cs",
        ],
        ["the old entities with configuration, context, user deletion and migrations"] =
        [
            "src/Snugshelf.Core/Entities/ServerSettings.cs",
            "src/Snugshelf.Core/Entities/YouTube.cs",
            "src/Snugshelf.Data/Configurations/ServerSettingsConfiguration.cs",
            "src/Snugshelf.Data/Configurations/SocialConfigurations.cs",
            "src/Snugshelf.Data/SnugshelfDbContext.cs",
            "src/Snugshelf.Data/Users/SocialUserDeletionStep.cs",
            "src/Snugshelf.Data.Postgres/Migrations/",
            "src/Snugshelf.Data.Sqlite/Migrations/",
        ],
        ["the old audit names"] = ["src/Snugshelf.Core/Security/ISecurityAudit.cs"],
        ["the core texts of the codes"] =
        [
            "src/Snugshelf.Server/Localization/Texts/de/problems.feeds.json",
            "src/Snugshelf.Server/Localization/Texts/en/problems.feeds.json",
        ],
        ["the account page of the WebUI"] = ["src/Snugshelf.Server/Views/Routes/Other/WebUiPages.cs"],
        ["trailers"] =
        [
            "src/Snugshelf.Addons.Tmdb/Client/TmdbClient.DiscoverDetails.cs",
            "src/Snugshelf.Server/Api/DiscoverEndpoints.cs",
            "src/Snugshelf.Server/Api/ItemEndpoints.cs",
            "src/Snugshelf.Server/Api/ServerSettingsEndpoints.cs",
            "src/Snugshelf.Server/Http/SecurityHeaders.cs",
            "src/Snugshelf.Server/Views/Engine/Blocks/ExternalLinks.cs",
            "src/Snugshelf.Server/Views/Routes/Browse/DiscoverViewRoutes.cs",
            "src/Snugshelf.Server/Views/Sections/ItemPage.Actions.cs",
        ],
        ["OpenAPI descriptions of other operations"] =
        [
            "src/Snugshelf.Server/Api/HomeEndpoints.cs",
            "src/Snugshelf.Server/Api/SurpriseEndpoints.cs",
            "src/Snugshelf.Server/Events/EventStreamEndpoints.cs",
        ],
    };

    [Fact]
    public void Only_the_listed_files_name_youtube_and_every_entry_is_needed()
    {
        NameMentions.AssertOnlyIn(Name(), Allowed);
    }

    [Fact]
    public void The_scan_reports_identifiers_and_literals_in_any_case_and_no_comment()
    {
        const string Sample = """"
            var a = YouTubeType.Name; // the name
            // YouTube
            /* YouTube
               youtube */ var b = "x.youtube.y";
            var c = $"{Get("https://youtube.example")} // text"; /// YOUTUBE
            var d = @"c:\"; var e = '"'; // youtube
            var f = $$"""{ "a": {{Find("//")}} } // YOUTUBE """;
            var g = "\"// you_tube";
            var h = """
                // YouTube
                """;
            var i = $"{(x ? "/*" : "}")}"; // youtube
            var j = Tube.You;
            """";

        Assert.Equal([1, 4, 5, 7, 8, 10], NameMentions.Lines(Name(), "a.cs", Sample));
        Assert.Equal([2], NameMentions.Lines(Name(), "a.json", "{\n\"a\": \"// YouTube\"\n}"));
    }

    [GeneratedRegex("you[_-]?tube", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
