using System.Text.RegularExpressions;

namespace Snugshelf.ArchitectureTests;

/// <summary>
/// NFO, TMDB and AniList are the addons <c>snugshelf.nfo</c> and <c>snugshelf.tmdb</c>: in <c>src</c> their names appear in
/// identifiers and string literals of C# files and in JSON files only in the files below, each for the reason of its
/// group (<see cref="NameMentions"/>). A new file needs a decision which group it belongs to, never just a line.
/// </summary>
public sealed partial class MetadataProviderMentions
{
    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["the addons"] =
        [
            "src/Snugshelf.Addons.Nfo/",
            "src/Snugshelf.Addons.Tmdb/",
        ],
        ["the image pass-through /images/tmdb with its signed references, stored form and image client"] =
        [
            "src/Snugshelf.Metadata/Discover/DiscoverService.Details.cs",
            "src/Snugshelf.Metadata/Images/CandidatePosters.cs",
            "src/Snugshelf.Metadata/Images/ProviderImageKeys.cs",
            "src/Snugshelf.Metadata/Images/ProviderImageUrls.cs",
            "src/Snugshelf.Metadata/Images/TmdbImageCache.cs",
            "src/Snugshelf.Metadata/Images/TmdbPassThrough.cs",
            "src/Snugshelf.Metadata/People/PersonPhotoService.cs",
            "src/Snugshelf.Server/Addons/Hosting/AddonImageClients.cs",
            "src/Snugshelf.Server/Api/ItemEndpoints.cs",
        ],
        ["the added date the scanner reads from NFO files"] =
        [
            "src/Snugshelf.Core/Items/AddedAtRules.cs",
            "src/Snugshelf.Scanning/Discovery/NfoDateAdded.cs",
            "src/Snugshelf.Scanning/LibraryScanner.cs",
        ],
        ["the legacy list triple of GET /discover"] =
        [
            "src/Snugshelf.Metadata/Discover/DiscoverService.cs",
        ],
        ["tmdbId in the payload of episode-aired"] =
        [
            "src/Snugshelf.Data/Notifications/NotificationDetails.cs",
            "src/Snugshelf.Metadata/Notifications/EpisodeAirCheckJob.cs",
        ],
        ["the reserved provider ids and the old name of the key setting"] =
        [
            "src/Snugshelf.Core/Configuration/SnugshelfSettings.cs",
            "src/Snugshelf.Core/Metadata/Providers/ReservedProviders.cs",
            "src/Snugshelf.Server/Addons/Loading/AddonSettingFallbacks.cs",
        ],
        ["the *arr and Plex code"] =
        [
            "src/Snugshelf.Core/Catalogue/TransitionalCatalogue.cs",
            "src/Snugshelf.Import/Plex/",
            "src/Snugshelf.Integrations/Arr/",
        ],
        ["OpenAPI descriptions and examples"] =
        [
            "src/Snugshelf.Server/Api/AdminContentEndpoints.cs",
            "src/Snugshelf.Server/Api/CollectionEndpoints.cs",
            "src/Snugshelf.Server/Api/DiscoverEndpoints.cs",
            "src/Snugshelf.Server/Api/LibraryEndpoints.cs",
            "src/Snugshelf.Server/Api/PersonEndpoints.cs",
            "src/Snugshelf.Server/Api/RecommendationEndpoints.cs",
            "src/Snugshelf.Server/Api/RequestEndpoints.cs",
            "src/Snugshelf.Server/Api/ServerSettingsEndpoints.cs",
            "src/Snugshelf.Server/Api/SimilarEndpoints.cs",
            "src/Snugshelf.Server/SnugshelfHost.cs",
        ],
        ["problem and notice texts"] =
        [
            "src/Snugshelf.Integrations/Requests/RequestService.cs",
            "src/Snugshelf.Metadata/Collections/CollectionService.cs",
            "src/Snugshelf.Metadata/Refresh/MetadataRefresher.Versions.cs",
            "src/Snugshelf.Server/Localization/Texts/de/problems.items.json",
            "src/Snugshelf.Server/Localization/Texts/de/problems.social.json",
            "src/Snugshelf.Server/Localization/Texts/en/problems.items.json",
            "src/Snugshelf.Server/Localization/Texts/en/problems.social.json",
        ],
        ["migrations"] =
        [
            "src/Snugshelf.Data.Postgres/Migrations/",
            "src/Snugshelf.Data.Sqlite/Migrations/",
        ],
        ["default provider list and path tags of the video library types"] =
        [
            "src/Snugshelf.Addons.Video/Parsing/VideoNames.cs",
            "src/Snugshelf.Addons.Video/Types/VideoMetadataProviders.cs",
        ],
        ["the public problem code recommendation.no_tmdb_id"] =
        [
            "src/Snugshelf.Data/Social/RecommendationService.cs",
            "src/Snugshelf.Data/Social/SocialResult.cs",
        ],
    };

    [Fact]
    public void Only_the_listed_files_name_the_providers_and_every_entry_is_needed() => NameMentions.AssertOnlyIn(Name(), Allowed);

    [Fact]
    public void The_scan_reports_the_three_names_and_no_other_word()
    {
        const string Sample = """
            var a = "tmdb"; // tmdb
            // TMDB, AniList, NFO
            if (id == 'x') TmdbClient.Get(tmdbId);
            var b = "https://graphql.anilist.co"; var c = 1;
            services.AddSingleton<AniListClient>();
            var d = NfoReader.Read(path);
            var e = Path.ChangeExtension(path, ".nfo"); var nfoOk = true;
            var f = "TMDB and NFO collections";
            var g = await ReadNfoAsync(_nfo);
            const string TMDB_KEY = "x"; var anilist_id = 0;
            var info = new FileInfo(path); var h = Info.Of(info);
            var i = seasonFolder + runFolder + UnfollowAsync() + NormalizationForm.FormC + knownFor;
            var j = "Reihenfolge der Anforderungen"; var k = CONFORM; // the NFO reader
            """;

        Assert.Equal([1, 3, 4, 5, 6, 7, 8, 9, 10], NameMentions.Lines(Name(), "a.cs", Sample));
        Assert.Equal([2, 3], NameMentions.Lines(Name(), "a.json", "{\n\"a\": \"TMDB\",\n\"b.nfo\": \"\",\n\"c\": \"info\"\n}"));
    }

    [GeneratedRegex("[Tt]mdb|TMDB|[Aa]ni_?[Ll]ist|ANILIST|Nfo(?![a-z])|(?<![A-Za-z])nfo(?![a-z])|(?<![A-Z])NFO(?![A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
