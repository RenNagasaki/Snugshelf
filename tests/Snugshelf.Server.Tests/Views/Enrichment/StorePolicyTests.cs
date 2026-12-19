using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Server.Views.Enrichment;
using static Snugshelf.Server.Tests.Views.Enrichment.EnrichmentRig;

namespace Snugshelf.Server.Tests.Views.Enrichment;

/// <summary>Store policy <c>apple</c> (D147, VIEWS.md 6.4 item 5) and the admin field rule on serialized models.</summary>
public sealed partial class StorePolicyTests
{
    private const string Target = "0195f0aa-0000-7000-8000-000000000001";

    /// <summary>A request as <c>getRequest</c> serializes it: downloading at 40 % to a 4K target with overrides.</summary>
    private static JsonObject Request(string status = "sent", string? failureCode = null) => Parse($$"""
        {"id": "0195d1aa-0000-7000-8000-000000000001", "userId": "0195d1aa-0000-7000-8000-0000000000aa", "userName": "jane",
         "kind": "movie", "catalogueId": "tmdb:693134", "title": "Dune: Part Two", "year": 2024, "posterUrl": "/api/v1/images/tmdb/dune.jpg?st=1",
         "is4K": true, "seasons": null, "status": "{{status}}", "targetId": "{{Target}}", "targetName": "UHD", "targetFallback": true,
         "qualityProfileId": 8, "rootFolderPath": "/movies4k", "tags": [3, 5], "failureCode": {{(failureCode is null ? "null" : $"\"{failureCode}\"")}},
         "decidedByUserId": null, "decidedAt": null, "declineReason": null, "createdAt": "2027-01-01T10:00:00+00:00",
         "sentAt": "2027-01-01T10:00:01+00:00", "availableAt": null, "progress": 0.4, "visibleToYou": false, "version": 3}
        """);

    [Fact]
    public void Apple_request_matches_the_views_example_every_field()
    {
        var entry = Enrich(EnrichedModels.RequestView, Request(), Apple());

        var expected = Request();
        foreach (var field in new[] { "targetId", "targetName", "qualityProfileId", "rootFolderPath", "tags", "progress", "failureCode" })
            expected[field] = null;
        expected["targetFallback"] = false;
        expected["labels"] = new JsonObject { ["status"] = "Angefragt", ["quality"] = "4K" };
        expected["view"] = new JsonObject { ["route"] = "discover/movie/tmdb:693134", ["poster"] = "/api/v1/images/tmdb/dune.jpg?st=1" };
        Assert.True(JsonNode.DeepEquals(expected, entry), entry.ToJsonString());
    }

    [Theory]
    [InlineData("pending", "Angefragt", "Requested")]
    [InlineData("approved", "Angefragt", "Requested")]
    [InlineData("sent", "Angefragt", "Requested")]
    [InlineData("available", "Verfügbar", "Available")]
    [InlineData("declined", "Abgelehnt", "Declined")]
    [InlineData("failed", "Senden hat nicht geklappt. Ein Admin schaut es sich an.", "Sending failed. An admin takes a look.")]
    public void Apple_status_label_per_status(string status, string german, string english)
    {
        var de = Enrich(EnrichedModels.RequestView, Request(status, status == "failed" ? "arr.unreachable" : null), Apple("de"));
        var en = Enrich(EnrichedModels.RequestView, Request(status, status == "failed" ? "arr.unreachable" : null), Apple("en"));

        Assert.Equal((status, german, english), (de["status"]!.GetValue<string>(), Label(de, "status"), Label(en, "status")));
        Assert.Null(de["failureCode"]);
    }

    [Fact]
    public void Without_a_policy_the_status_reads_as_is_and_arrival_fields_stay()
    {
        var entry = Enrich(EnrichedModels.RequestView, Request("failed", "arr.unreachable"), Context(adminCapability: true, userIsAdmin: true));

        Assert.Equal(("Fehlgeschlagen", "arr.unreachable", 0.4), (Label(entry, "status"), entry["failureCode"]!.GetValue<string>(), entry["progress"]!.GetValue<double>()));
    }

    public static TheoryData<bool, bool, bool> AdminCases => new()
    {
        // admin capability, user is admin, target fields kept
        { false, false, false },
        { true, false, false },
        { false, true, false },
        { true, true, true },
    };

    [Theory]
    [MemberData(nameof(AdminCases))]
    public void Request_target_fields_only_for_an_admin_in_an_admin_client(bool adminCapability, bool userIsAdmin, bool kept)
    {
        var entry = Enrich(EnrichedModels.RequestView, Request(), Context(adminCapability: adminCapability, userIsAdmin: userIsAdmin));

        var fields = (entry["targetId"]?.GetValue<string>(), entry["targetName"]?.GetValue<string>(), entry["targetFallback"]!.GetValue<bool>(),
            entry["qualityProfileId"]?.GetValue<int>(), entry["rootFolderPath"]?.GetValue<string>(), entry["tags"]?.ToJsonString());
        Assert.Equal(kept ? (Target, "UHD", true, 8, "/movies4k", "[3,5]") : (null, null, false, null, null, null), fields);
        Assert.Equal(0.4, entry["progress"]!.GetValue<double>());
    }

    private static JsonObject Entry(string standard, string uhd, double? progress = null)
    {
        var entry = Parse("""
            {"kind": "show", "catalogueId": "tmdb:1399", "title": "Game of Thrones", "year": 2011, "overview": null, "posterUrl": null, "rating": null,
             "itemId": null, "watchlist": true, "addedAt": null}
            """);
        entry["availability"] = new JsonObject
        {
            ["standard"] = new JsonObject { ["state"] = standard, ["progress"] = progress },
            ["uhd"] = new JsonObject { ["state"] = uhd, ["progress"] = null },
        };
        return entry;
    }

    [Theory]
    [InlineData("downloading", "requested", "Angefragt")]
    [InlineData("partial", "available", "Steht in deinem Regal")]
    [InlineData("requested", "requested", "Angefragt")]
    [InlineData("available", "available", "Steht in deinem Regal")]
    public void Apple_quality_state_on_discover_entries_wishes_and_recommendations(string state, string sent, string label)
    {
        var entry = Enrich(EnrichedModels.DiscoverEntry, Entry(state, "none", state == "downloading" ? 0.4 : null), Apple());
        var recommendation = Parse("""{"id": "r1", "from": {"id": "u", "name": "bob", "avatarUrl": null}, "note": null, "createdAt": "2027-01-01T11:00:00+00:00", "kind": "show", "catalogueId": "tmdb:1399", "item": null}""");
        recommendation["title"] = Entry(state, "none", 0.4);
        Enrich(EnrichedModels.RecommendationView, recommendation, Apple());

        Assert.Equal((sent, (string?)null, label), (entry["availability"]!["standard"]!["state"]!.GetValue<string>(), entry["availability"]!["standard"]!["progress"]?.ToJsonString(), Label(entry, "availability")));
        Assert.Equal((sent, label), (recommendation["title"]!["availability"]!["standard"]!["state"]!.GetValue<string>(), Label(recommendation["title"]!.AsObject(), "availability")));
        Assert.Null(recommendation["title"]!["availability"]!["standard"]!["progress"]);
    }

    [Fact]
    public void Without_a_policy_quality_states_stay_and_downloading_reads_being_added()
    {
        var entry = Enrich(EnrichedModels.DiscoverEntry, Entry("downloading", "partial", 0.4), Context());

        Assert.Equal(("downloading", 0.4, "partial", "Wird hinzugefügt"),
            (entry["availability"]!["standard"]!["state"]!.GetValue<string>(), entry["availability"]!["standard"]!["progress"]!.GetValue<double>(),
             entry["availability"]!["uhd"]!["state"]!.GetValue<string>(), Label(entry, "availability")));
    }

    [Fact]
    public void Apple_quality_state_on_title_seasons_and_details()
    {
        var title = Parse("""
            {"kind": "show", "catalogueId": "tmdb:1399", "title": "Game of Thrones", "year": 2011, "overview": null, "posterUrl": null, "itemId": null, "watchlist": false,
             "availability": {"standard": {"state": "partial", "progress": null}, "uhd": {"state": "downloading", "progress": 0.2}},
             "seasons": [{"number": 1, "name": "Season 1", "episodeCount": 10, "airDate": "2011-04-17", "standard": "available", "uhd": "downloading"},
                         {"number": 2, "name": "Season 2", "episodeCount": 1, "airDate": null, "standard": "partial", "uhd": "none"}],
             "rights": {}}
            """);
        var details = Parse("""
            {"kind": "movie", "catalogueId": "tmdb:603", "title": "The Matrix", "year": 1999, "runtimeMinutes": 136, "contentRating": "FSK 16", "ageRating": 16,
             "posterUrl": "/p", "backdropUrl": "/b", "cast": [], "crew": [], "itemId": null, "watchlist": false,
             "availability": {"standard": {"state": "downloading", "progress": 0.7}, "uhd": {"state": "none", "progress": null}}}
            """);

        Enrich(EnrichedModels.DiscoverTitleView, title, Apple());
        Enrich(EnrichedModels.DiscoverDetailsView, details, Apple());

        Assert.Equal(("available", "requested", null), (title["availability"]!["standard"]!["state"]!.GetValue<string>(),
            title["availability"]!["uhd"]!["state"]!.GetValue<string>(), title["availability"]!["uhd"]!["progress"]));
        Assert.Equal([("available", "requested", "10 Folgen"), ("available", "none", "1 Folge")],
            title["seasons"]!.AsArray().Select(s => (s!["standard"]!.GetValue<string>(), s["uhd"]!.GetValue<string>(), Label(s.AsObject(), "subtitle"))));
        Assert.Equal(("requested", "Angefragt", "1999 · 2 Std. 16 Min. · FSK 16"),
            (details["availability"]!["standard"]!["state"]!.GetValue<string>(), Label(details, "availability"), Label(details, "meta")));
    }

    [GeneratedRegex(@"\b(sonarr|radarr|arr)\b|download", RegexOptions.IgnoreCase)]
    private static partial Regex Banned();

    [Theory]
    [InlineData("de", "Angefragt|Verfügbar|Abgelehnt|Senden hat nicht geklappt. Ein Admin schaut es sich an.|4K|2011|Steht in deinem Regal|In 4K im Regal|In 4K angefragt|2 Folgen")]
    [InlineData("en", "Requested|Available|Declined|Sending failed. An admin takes a look.|4K|2011|On your shelf|On your shelf in 4K|Requested in 4K|2 episodes")]
    public void No_label_under_apple_names_arr_or_download(string language, string expected)
    {
        var labels = new List<string>();
        foreach (var status in new[] { "pending", "approved", "sent", "available", "declined", "failed" })
            labels.AddRange(Texts(Enrich(EnrichedModels.RequestView, Request(status, "arr.unreachable"), Apple(language))));
        foreach (var state in new[] { "none", "partial", "requested", "downloading", "available" })
        {
            labels.AddRange(Texts(Enrich(EnrichedModels.DiscoverEntry, Entry(state, "none", 0.1), Apple(language))));
            labels.AddRange(Texts(Enrich(EnrichedModels.DiscoverEntry, Entry("none", state, 0.1), Apple(language))));
            labels.AddRange(Texts(Enrich(EnrichedModels.DiscoverSeasonView,
                Parse($$"""{"number": 1, "episodeCount": 2, "airDate": null, "standard": "{{state}}", "uhd": "{{state}}"}"""), Apple(language))));
        }

        Assert.Equal(expected.Split('|').Order(StringComparer.Ordinal), labels.Distinct().Order(StringComparer.Ordinal));
        Assert.DoesNotContain(labels, l => Banned().IsMatch(l));
    }

    private static IEnumerable<string> Texts(JsonObject entry) =>
        entry["labels"]!.AsObject().Select(l => l.Value!.GetValue<string>());
}
