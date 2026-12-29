using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// YouTube is the addon <c>snugshelf.youtube</c>: in <c>src</c> its name appears in any case in identifiers and string
/// literals (comments do not count) of C# files and in JSON files only in the files below, each for the reason of its
/// group. An entry ending in <c>/</c> is a folder. A new file needs a decision which group it belongs to, never just a line.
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
            "src/Snugshelf.Metadata/Providers/Tmdb/TmdbClient.DiscoverDetails.cs",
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
        var entries = Allowed.Values.SelectMany(e => e).ToList();
        var mentions = Mentions();

        Assert.Equal([], mentions.Where(m => !entries.Any(e => Covers(e, m.File))).Select(m => $"{m.File}:{m.Line}"));
        Assert.Equal([], entries.Where(e => !mentions.Any(m => Covers(e, m.File))));
        Assert.Equal(entries.Distinct(StringComparer.Ordinal), entries);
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

        Assert.Equal([1, 4, 5, 7, 8, 10], Lines("a.cs", Sample));
        Assert.Equal([2], Lines("a.json", "{\n\"a\": \"// YouTube\"\n}"));
    }

    [Theory]
    [InlineData("src/Snugshelf.Server/Http/SecurityHeaders.cs", true)]
    [InlineData("src/Snugshelf.Server/Localization/Texts/de/labels.json", true)]
    [InlineData("src/Snugshelf.Data.Sqlite/Migrations/20261120120000_Initial.cs", true)]
    [InlineData("src/Snugshelf.Server/Snugshelf.Server.csproj", false)]
    [InlineData("src/Snugshelf.Server/CLAUDE.md", false)]
    [InlineData("src/Snugshelf.Server/obj/Debug/net10.0/Generated.cs", false)]
    [InlineData("src/Snugshelf.Server/bin/Debug/net10.0/a.json", false)]
    [InlineData("src/Snugshelf.Server/wwwroot/manifest.json", false)]
    public void The_scope_is_the_code_and_json_of_src_without_build_output(string path, bool inScope) => Assert.Equal(inScope, InScope(path));

    private static List<(string File, int Line)> Mentions()
    {
        var root = RepoPaths.Root;
        return
        [
            .. Directory.EnumerateFiles(Path.Combine(root, "src"), "*", SearchOption.AllDirectories)
                .Select(file => (Full: file, Relative: Path.GetRelativePath(root, file).Replace('\\', '/')))
                .Where(f => InScope(f.Relative))
                .SelectMany(f => Lines(f.Relative, File.ReadAllText(f.Full)).Select(line => (f.Relative, line)))
                .Order(),
        ];
    }

    private static bool Covers(string entry, string file) =>
        entry.EndsWith('/') ? file.StartsWith(entry, StringComparison.Ordinal) : file == entry;

    private static bool InScope(string relative) =>
        (relative.EndsWith(".cs", StringComparison.Ordinal) || relative.EndsWith(".json", StringComparison.Ordinal))
        && !relative.Contains("/bin/", StringComparison.Ordinal)
        && !relative.Contains("/obj/", StringComparison.Ordinal)
        && !relative.Contains("/wwwroot/", StringComparison.Ordinal);

    private static List<int> Lines(string file, string text)
    {
        var lines = (file.EndsWith(".cs", StringComparison.Ordinal) ? CSharpComments.Blank(text) : text).Split('\n');
        return [.. Enumerable.Range(0, lines.Length).Where(i => Name().IsMatch(lines[i])).Select(i => i + 1)];
    }

    [GeneratedRegex("you[_-]?tube", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
