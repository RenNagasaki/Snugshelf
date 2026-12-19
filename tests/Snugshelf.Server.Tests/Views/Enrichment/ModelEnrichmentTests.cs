using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Enrichment;
using static Snugshelf.Server.Tests.Views.Enrichment.EnrichmentRig;

namespace Snugshelf.Server.Tests.Views.Enrichment;

/// <summary><c>labels</c> and <c>view</c> of the enriched models (VIEWS.md 4.4, 9.2) and the document data step.</summary>
public sealed class ModelEnrichmentTests
{
    private const string Id = "0193a1aa-0000-7000-8000-000000000001";

    private static JsonObject Card(string kind, long? runtimeSeconds, long positionTicks = 0, int? season = null, int? episode = null, string? deleteAt = null) => Parse($$"""
        {"id": "{{Id}}", "libraryId": "0193c3aa-0000-7000-8000-000000000001", "kind": "{{kind}}", "title": "Arrival", "year": 2016,
         "indexNumber": {{(episode?.ToString() ?? "null")}}, "parentIndexNumber": {{(season?.ToString() ?? "null")}}, "showId": null, "showTitle": null,
         "poster": {"id": "p1", "kind": "poster", "url": "/api/v1/images/p1?st=9", "blurHash": null},
         "userState": {"watched": false, "playCount": 0, "favorite": false, "rating": null, "lastPlayedAt": null, "positionTicks": {{positionTicks}}, "unwatchedCount": null, "watchlist": false},
         "runtimeSeconds": {{(runtimeSeconds?.ToString() ?? "null")}}, "deleteAt": {{(deleteAt is null ? "null" : $"\"{deleteAt}\"")}}}
        """);

    [Theory]
    [InlineData("de", "2016 · 1 Std. 56 Min.", "1 Std. 56 Min.")]
    [InlineData("en", "2016 · 1 hr 56 min", "1 hr 56 min")]
    public void Movie_card_labels_and_view(string language, string subtitle, string runtime)
    {
        var card = Enrich(EnrichedModels.ItemCard, Card("movie", 116 * 60, deleteAt: "2027-01-03T08:00:00+00:00"), Context(language: language));

        Assert.Equal((subtitle, runtime, runtime), (Label(card, "subtitle"), Label(card, "runtime"), Label(card, "duration")));
        Assert.Equal(language == "de" ? "Wird am 3. Januar gelöscht" : "Will be deleted on January 3", Label(card, "deleteAt"));
        Assert.Null(Label(card, "remaining"));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["route"] = "item/" + Id, ["poster"] = "/api/v1/images/p1?st=9" }, card["view"]), card["view"]!.ToJsonString());
    }

    [Theory]
    [InlineData("de", "S2 E4 · noch 31 Min.", "noch 31 Min.")]
    [InlineData("en", "S2 E4 · 31 min left", "31 min left")]
    public void Episode_card_in_progress_carries_code_remaining_time_and_progress(string language, string subtitle, string remaining)
    {
        // 54 min episode, position 23 min: 31 min left, progress 23/54.
        var card = Enrich(EnrichedModels.ItemCard, Card("episode", 54 * 60, TimeSpan.FromMinutes(23).Ticks, season: 2, episode: 4), Context(language: language));

        Assert.Equal((subtitle, remaining), (Label(card, "subtitle"), Label(card, "remaining")));
        Assert.Equal(0.426, card["view"]!["progress"]!.GetValue<double>());
    }

    [Fact]
    public void Episode_card_without_position_has_only_the_code_and_no_progress()
    {
        var card = Enrich(EnrichedModels.ItemCard, Card("episode", null, season: 2, episode: 4), Context());

        Assert.Equal("S2 E4", Label(card, "subtitle"));
        Assert.Equal(["subtitle"], card["labels"]!.AsObject().Select(l => l.Key));
        Assert.False(card["view"]!.AsObject().ContainsKey("progress"));
    }

    [Theory]
    [InlineData("de", "2016 · 1 Std. 56 Min. · FSK 12", "10. November 2016")]
    [InlineData("en", "2016 · 1 hr 56 min · FSK 12", "November 10, 2016")]
    public void Item_view_meta_line_images_and_credits(string language, string meta, string airDate)
    {
        var item = Parse($$"""
            {"id": "{{Id}}", "kind": "movie", "title": "Arrival", "year": 2016, "releaseDate": "2016-11-10", "contentRating": "FSK 12",
             "ageRating": 12, "effectiveAgeRating": 12, "runtimeSeconds": 6960, "summary": "...",
             "images": [{"id": "b", "kind": "backdrop", "url": "/api/v1/images/b?st=1", "blurHash": null}, {"id": "p", "kind": "poster", "url": "/api/v1/images/p?st=1", "blurHash": null}],
             "credits": [{"name": "Amy Adams", "kind": "actor", "role": "Louise Banks", "personId": "0193p1aa-0000-7000-8000-000000000001", "photoUrl": "/api/v1/images/a?st=1"}],
             "userState": {"watched": false, "positionTicks": 0}, "cleanup": null}
            """);

        Enrich(EnrichedModels.ItemView, item, Context(language: language));

        Assert.Equal((meta, "FSK 12", airDate), (Label(item, "meta"), Label(item, "ageRating"), Label(item, "airDate")));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["route"] = "item/" + Id, ["poster"] = "/api/v1/images/p?st=1", ["backdrop"] = "/api/v1/images/b?st=1" }, item["view"]));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["route"] = "person/0193p1aa-0000-7000-8000-000000000001", ["poster"] = "/api/v1/images/a?st=1" }, item["credits"]![0]!["view"]));
    }

    public static TheoryData<string, string, string?> Routes => new()
    {
        { EnrichedModels.ItemCard, """{"id": "i1", "kind": "movie"}""", "item/i1" },
        { EnrichedModels.ItemView, """{"id": "i1", "kind": "movie"}""", "item/i1" },
        { EnrichedModels.ItemCreditView, """{"personId": "p1"}""", "person/p1" },
        { EnrichedModels.DiscoverCreditView, """{"personId": "p1"}""", "person/p1" },
        { EnrichedModels.PersonView, """{"id": "p1"}""", "person/p1" },
        { EnrichedModels.PersonHit, """{"id": "p1", "itemCount": 3}""", "person/p1" },
        { EnrichedModels.CollectionView, """{"id": "c1", "itemCount": 2}""", "collection/c1" },
        { EnrichedModels.PlaylistSummary, """{"id": "l1", "entryCount": 2}""", "playlist/l1" },
        { EnrichedModels.PlaylistView, """{"id": "l1", "entries": []}""", "playlist/l1" },
        { EnrichedModels.PlaylistEntryView, """{"entryId": "e1", "item": {"id": "i1", "kind": "movie"}}""", "item/i1" },
        { EnrichedModels.DiscoverEntry, """{"kind": "movie", "catalogueId": "tmdb:603"}""", "discover/movie/tmdb:603" },
        { EnrichedModels.DiscoverTitleView, """{"kind": "show", "catalogueId": "tmdb:1399", "seasons": []}""", "discover/show/tmdb:1399" },
        { EnrichedModels.DiscoverDetailsView, """{"kind": "movie", "catalogueId": "tmdb:603"}""", "discover/movie/tmdb:603" },
        { EnrichedModels.RequestView, """{"kind": "show", "catalogueId": "tmdb:1399", "status": "pending", "is4K": false}""", "discover/show/tmdb:1399" },
        { EnrichedModels.RecommendationView, """{"kind": "movie", "catalogueId": "tmdb:603", "item": {"id": "i1", "kind": "movie"}, "title": null}""", "item/i1" },
        { EnrichedModels.RecommendationView, """{"kind": "movie", "catalogueId": "tmdb:603", "item": null, "title": {"kind": "movie", "catalogueId": "tmdb:603"}}""", "discover/movie/tmdb:603" },
        { EnrichedModels.NotificationView, """{"createdAt": "2027-01-01T11:00:00Z", "target": {"itemId": "i1", "libraryId": null, "kind": null, "catalogueId": null}}""", "item/i1" },
        { EnrichedModels.NotificationView, """{"createdAt": "2027-01-01T11:00:00Z", "target": {"itemId": null, "libraryId": null, "kind": "show", "catalogueId": "tmdb:1399"}}""", "discover/show/tmdb:1399" },
        { EnrichedModels.HistoryEntry, """{"playedAt": "2027-01-01T11:00:00Z", "item": {"id": "i1", "kind": "movie"}}""", "item/i1" },
        { EnrichedModels.KeepMarkView, """{"itemId": "i1", "expiresAt": null}""", "item/i1" },
        { EnrichedModels.ItemReviewView, """{"updatedAt": "2027-01-01T11:00:00Z"}""", null },
        { EnrichedModels.ChannelSummary, """{"logoUrl": null, "ageRating": null}""", null },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public void View_route_per_model(string model, string json, string? route)
    {
        var entry = Enrich(model, Parse(json), Context());

        Assert.Equal(route, entry["view"]!["route"]?.GetValue<string>());
        Assert.IsType<JsonObject>(entry["labels"]);
    }

    [Fact]
    public void Every_enriched_model_has_one_enricher()
    {
        Assert.Equal(EnrichedModels.All.Order(StringComparer.Ordinal), Enrichers.Select(e => e.Model).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("de", "vor 1 Stunde", "1 Folge", "in 2 Tagen")]
    [InlineData("en", "1 hour ago", "1 episode", "in 2 days")]
    public void Relative_times_and_counts(string language, string hourAgo, string oneEpisode, string inTwoDays)
    {
        var context = Context(language: language);
        var notification = Enrich(EnrichedModels.NotificationView, Parse("""{"createdAt": "2027-01-01T11:00:00Z", "target": null}"""), context);
        var season = Enrich(EnrichedModels.DiscoverSeasonView, Parse("""{"number": 1, "episodeCount": 1, "standard": "none", "uhd": "none"}"""), context);
        var keep = Enrich(EnrichedModels.KeepMarkView, Parse("""{"itemId": "i1", "expiresAt": "2027-01-03T12:00:00Z"}"""), context);

        Assert.Equal((hourAgo, oneEpisode, inTwoDays), (Label(notification, "relative"), Label(season, "subtitle"), Label(keep, "expiresAt")));
    }

    [Theory]
    [InlineData("de", "20:15 – 21:45", "1 Std. 30 Min.", "noch 1 Std.")]
    [InlineData("en", "8:15 PM – 9:45 PM", "1 hr 30 min", "1 hr left")]
    public void Live_tv_now_with_program_time_in_the_server_zone(string language, string time, string duration, string remaining)
    {
        var now = Parse("""
            {"serverTime": "2027-01-01T19:45:00Z", "offsetMs": 1800000,
             "program": {"id": 1, "itemId": null, "title": "Film", "role": "content", "startsAt": "2027-01-01T19:15:00Z", "endsAt": "2027-01-01T20:45:00Z", "inPointMs": 0, "outPointMs": 0},
             "next": null}
            """);

        Enrich(EnrichedModels.NowView, now, Context(language: language));

        Assert.Equal((time, duration), (Label(now["program"]!.AsObject(), "time")!.Replace('\u202F', ' '), Label(now["program"]!.AsObject(), "duration")));
        Assert.Equal((remaining, 0.333), (Label(now, "remaining"), now["view"]!["progress"]!.GetValue<double>()));
    }

    [Fact]
    public void Wrappers_enrich_their_entries_and_stay_unlabelled()
    {
        var home = Parse("""{"hubs": [{"key": "continue-watching", "libraryId": null, "mode": null, "title": null, "items": [{"id": "i1", "kind": "show", "year": 2011}]}]}""");

        Pipeline.ApplyNode(home, "HomeView", Context());

        Assert.False(home.ContainsKey("labels") || home["hubs"]![0]!.AsObject().ContainsKey("view"));
        Assert.Equal(("2011", "item/i1"), (Label(home["hubs"]![0]!["items"]![0]!.AsObject(), "subtitle"), home["hubs"]![0]!["items"]![0]!["view"]!["route"]!.GetValue<string>()));
    }

    [Fact]
    public void An_unknown_model_stays_unchanged()
    {
        var entry = Parse("""{"id": "u1", "name": "jane"}""");

        Pipeline.Apply(entry, "UserView", Context());

        Assert.Equal("""{"id":"u1","name":"jane"}""", entry.ToJsonString());
    }

    [Fact]
    public void Document_transform_enriches_clones_and_leaves_the_input_unchanged()
    {
        var items = new JsonArray(Parse("""{"id": "i1", "kind": "show", "year": 2011}"""), Parse("""{"id": "i2", "kind": "movie", "year": 2016}"""));
        var data = new SectionData
        {
            Model = EnrichedModels.ItemCard,
            Items = items,
            Source = new DataSource { Operation = "listItems", Url = "/api/v1/items?libraryId=x" },
        };
        var before = items.ToJsonString();

        var result = Transform.Apply(data, Context());
        var single = Transform.Apply(new SectionData { Model = EnrichedModels.ItemView, Item = Parse("""{"id": "i3", "kind": "movie"}""") }, Context());

        Assert.Equal(before, data.Items!.ToJsonString());
        Assert.NotSame(data.Items, result.Items);
        Assert.Same(data.Source, result.Source);
        Assert.Equal(["item/i1", "item/i2"], result.Items!.Select(i => i!["view"]!["route"]!.GetValue<string>()));
        Assert.Equal(("item/i3", (JsonArray?)null), (single.Item!["view"]!["route"]!.GetValue<string>(), single.Items));
    }
}
