using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Views.Enrichment;
using static Snugshelf.Server.Tests.Views.Enrichment.EnrichmentRig;

namespace Snugshelf.Server.Tests.Views.Enrichment;

/// <summary>
/// <c>view.actions</c> per enriched model (decision of 2026-12-16): each name only when the caller may perform it, with
/// the URL and body of its operation, and the per-entry texts (<c>labels.text</c>, <c>labels.title</c>).
/// </summary>
public sealed partial class ModelActionTests
{
    private static readonly Guid Me = Guid.Parse("0193a1aa-0000-7000-8000-0000000000a1");
    private static readonly Guid Other = Guid.Parse("0193a1aa-0000-7000-8000-0000000000b2");
    private const string EntryId = "0193a1aa-0000-7000-8000-000000000011";
    private const string ItemId = "0193a1aa-0000-7000-8000-000000000021";

    private static JsonObject? Actions(JsonObject entry) => entry["view"]?["actions"]?.AsObject();

    private static string[] Names(JsonObject entry) => Actions(entry)?.Select(a => a.Key).Order(StringComparer.Ordinal).ToArray() ?? [];

    private static string? Url(JsonObject entry, string name) => Actions(entry)?[name]?["url"]?.GetValue<string>();

    private static JsonNode? Body(JsonObject entry, string name) => Actions(entry)?[name]?["body"];

    private static JsonObject RequestEntry(Guid owner, string status) => Parse($$"""
        {"id": "{{EntryId}}", "userId": "{{owner}}", "userName": "jane", "kind": "movie", "catalogueId": "tmdb:603", "title": "The Matrix", "year": 1999,
         "posterUrl": null, "is4K": false, "seasons": null, "status": "{{status}}", "targetId": null, "targetName": null, "targetFallback": false,
         "qualityProfileId": null, "rootFolderPath": null, "tags": null, "failureCode": null, "decidedByUserId": null, "decidedAt": null,
         "declineReason": null, "createdAt": "2027-01-01T10:00:00+00:00", "sentAt": null, "availableAt": null, "progress": null,
         "visibleToYou": false, "version": 1}
        """);

    [Theory]
    [InlineData("pending", true, false, true)]
    [InlineData("failed", true, false, true)]
    [InlineData("approved", true, false, false)]
    [InlineData("sent", true, false, false)]
    [InlineData("available", true, false, false)]
    [InlineData("pending", false, false, false)]
    [InlineData("approved", false, true, true)]
    [InlineData("available", false, true, true)]
    public void Cancel_on_the_own_request_while_pending_or_failed_and_on_any_request_in_an_admin_capable_client(
        string status, bool own, bool adminCapable, bool expected)
    {
        var request = Enrich(EnrichedModels.RequestView, RequestEntry(own ? Me : Other, status),
            Context(adminCapability: adminCapable, userIsAdmin: adminCapable), Request(Me));

        Assert.Equal(expected ? ["cancel"] : [], Names(request));
        if (expected)
            Assert.Equal($"/api/v1/requests/{EntryId}", Url(request, "cancel"));
    }

    [Fact]
    public void An_admin_without_the_admin_capability_cancels_only_the_own_open_request()
    {
        var foreign = Enrich(EnrichedModels.RequestView, RequestEntry(Other, "pending"), Context(adminCapability: false, userIsAdmin: true), Request(Me));
        var unknownCaller = Enrich(EnrichedModels.RequestView, RequestEntry(Me, "pending"), Context(), EnrichmentRequest.None);
        var apple = Enrich(EnrichedModels.RequestView, RequestEntry(Me, "pending"), Apple(), Request(Me));

        Assert.Empty(Names(foreign));
        Assert.Null(foreign["view"]!["actions"]);
        Assert.Empty(Names(unknownCaller));
        Assert.Equal(["cancel"], Names(apple));
    }

    private static JsonObject Review(Guid author) => Parse($$"""
        {"id": "{{EntryId}}", "author": {"id": "{{author}}", "name": "Kim", "avatarUrl": null}, "text": "Stark.", "rating": 8,
         "createdAt": "2027-01-01T10:00:00+00:00", "updatedAt": "2027-01-01T11:00:00+00:00"}
        """);

    [Fact]
    public void Report_and_block_only_on_reviews_of_other_users()
    {
        var foreign = Enrich(EnrichedModels.ItemReviewView, Review(Other), Context(), Request(Me));
        var own = Enrich(EnrichedModels.ItemReviewView, Review(Me), Context(), Request(Me));
        var unknownCaller = Enrich(EnrichedModels.ItemReviewView, Review(Other), Context());

        Assert.Equal(["blockAuthor", "report"], Names(foreign));
        Assert.Equal(($"/api/v1/reviews/{EntryId}/report", $"/api/v1/users/me/blocks/{Other}"), (Url(foreign, "report"), Url(foreign, "blockAuthor")));
        Assert.Null(Body(foreign, "report"));
        Assert.Empty(Names(own));
        Assert.Empty(Names(unknownCaller));
    }

    private static JsonObject Recommendation(Guid from, string? itemTitle, string? discoverTitle, string? fromName = "Kim") => Parse($$"""
        {"id": "{{EntryId}}", "from": {"id": "{{from}}", "name": {{(fromName is null ? "null" : $"\"{fromName}\"")}}, "avatarUrl": null}, "note": "Schau mal",
         "createdAt": "2027-01-01T11:00:00+00:00", "kind": "movie", "catalogueId": "tmdb:438631",
         "item": {{(itemTitle is null ? "null" : $$"""{"id": "{{ItemId}}", "kind": "movie", "title": "{{itemTitle}}", "year": 2021, "poster": null}""")}},
         "title": {{(discoverTitle is null ? "null" : $$"""{"kind": "movie", "catalogueId": "tmdb:438631", "title": "{{discoverTitle}}", "year": 2021, "posterUrl": "/api/v1/discover/images/x"}""")}}}
        """);

    [Theory]
    [InlineData("de", "Kim empfiehlt dir Dune.")]
    [InlineData("en", "Kim recommends Dune to you.")]
    public void Recommendations_carry_title_and_line_and_dismiss_report_block_from_another_user(string language, string text)
    {
        var entry = Enrich(EnrichedModels.RecommendationView, Recommendation(Other, "Dune", null), Context(language: language), Request(Me));

        Assert.Equal(("Dune", text), (Label(entry, "title"), Label(entry, "text")));
        Assert.Equal(["blockSender", "dismiss", "report"], Names(entry));
        Assert.Equal(
            ($"/api/v1/recommendations/{EntryId}/dismiss", $"/api/v1/recommendations/{EntryId}/report", $"/api/v1/users/me/blocks/{Other}"),
            (Url(entry, "dismiss"), Url(entry, "report"), Url(entry, "blockSender")));
    }

    [Fact]
    public void A_recommendation_title_falls_back_to_the_discover_title_then_to_a_generic_text()
    {
        var discover = Enrich(EnrichedModels.RecommendationView, Recommendation(Other, null, "Dune: Part Two"), Context(), Request(Me));
        var none = Enrich(EnrichedModels.RecommendationView, Recommendation(Other, null, null, fromName: null), Context(language: "en"), Request(Me));
        var self = Enrich(EnrichedModels.RecommendationView, Recommendation(Me, "Dune", null), Context(), Request(Me));

        Assert.Equal(("Dune: Part Two", "Kim empfiehlt dir Dune: Part Two."), (Label(discover, "title"), Label(discover, "text")));
        Assert.Equal(("A title", "Someone recommends A title to you."), (Label(none, "title"), Label(none, "text")));
        Assert.Equal(["dismiss"], Names(self));
    }

    private static JsonObject Notification(string kind, bool read, string? title, string details = "{}") => Parse($$"""
        {"id": "{{EntryId}}", "kind": "{{kind}}", "createdAt": "2027-01-01T11:00:00+00:00", "read": {{(read ? "true" : "false")}},
         "title": {{(title is null ? "null" : $"\"{title}\"")}}, "target": {"itemId": "{{ItemId}}", "libraryId": null, "kind": null, "catalogueId": null},
         "details": {{details}}}
        """);

    [Theory]
    [InlineData("de", "request-available", """{"quality": "4k"}""", "Dune steht jetzt in 4K im Regal.")]
    [InlineData("en", "request-available", """{"quality": "standard"}""", "Dune is on the shelf now.")]
    [InlineData("de", "episode-on-shelf", """{"season": "2", "episode": "4"}""", "Dune: Staffel 2, Folge 4 steht jetzt im Regal.")]
    [InlineData("en", "episode-aired", """{"season": "1", "episode": "10"}""", "Dune: season 1, episode 10 has aired.")]
    [InlineData("de", "youtube-video", """{"channelTitle": "Kochkanal"}""", "Neues Video von Kochkanal: Dune")]
    [InlineData("en", "youtube-video", "{}", "Dune")]
    [InlineData("en", "youtube-video", """{"videoId": "AAAAAAAAAA1"}""", null)]
    [InlineData("de", "recommendation", """{"fromName": "Kim"}""", "Kim empfiehlt dir Dune.")]
    [InlineData("en", "recommendation", "{}", "Someone recommends Dune to you.")]
    [InlineData("de", "something-new", "{}", "Dune")]
    public void Notification_text_per_kind(string language, string kind, string details, string? text)
    {
        var entry = Enrich(EnrichedModels.NotificationView, Notification(kind, read: false, text is null ? null : "Dune", details), Context(language: language), Request(Me));

        Assert.Equal(text ?? "New video from a subscribed channel", Label(entry, "text"));
    }

    [Fact]
    public void Mark_read_only_on_unread_notifications_delete_on_every_one_and_a_generic_title_without_one()
    {
        var unread = Enrich(EnrichedModels.NotificationView, Notification("request-available", read: false, null), Context(), Request(Me));
        var read = Enrich(EnrichedModels.NotificationView, Notification("request-available", read: true, "Dune"), Context(), Request(Me));

        Assert.Equal(["delete", "markRead"], Names(unread));
        Assert.Equal(($"/api/v1/notifications/{EntryId}/read", $"/api/v1/notifications/{EntryId}"), (Url(unread, "markRead"), Url(unread, "delete")));
        Assert.Equal("Ein Titel steht jetzt im Regal.", Label(unread, "text"));
        Assert.Equal(["delete"], Names(read));
    }

    private const string PlaylistId = "0193a1aa-0000-7000-8000-000000000031";

    private static JsonObject Playlist(params string[] entries) => Parse($$"""
        {"id": "{{PlaylistId}}", "name": "Abend", "version": 3, "updatedAt": "2027-01-01T10:00:00+00:00",
         "entries": [{{string.Join(", ", entries.Select(e => $$$"""{"entryId": "{{{e}}}", "item": {"id": "{{{ItemId}}}", "kind": "movie", "title": "Dune"}}"""))}}]}
        """);

    private static string[] Ids(JsonNode? body) => body!["entryIds"]!.AsArray().Select(i => i!.GetValue<string>()).ToArray();

    [Fact]
    public void Playlist_entries_offer_remove_and_moves_that_swap_with_the_neighbour_and_stop_at_the_ends()
    {
        string[] ids = ["e1", "e2", "e3"];
        var playlist = Enrich(EnrichedModels.PlaylistView, Playlist(ids), Context(), Request(Me));
        var entries = playlist["entries"]!.AsArray().Select(e => e!.AsObject()).ToList();

        Assert.Equal(["moveDown", "remove"], Names(entries[0]));
        Assert.Equal(["moveDown", "moveUp", "remove"], Names(entries[1]));
        Assert.Equal(["moveUp", "remove"], Names(entries[2]));
        Assert.Equal($"/api/v1/playlists/{PlaylistId}/items/e2", Url(entries[1], "remove"));
        Assert.Equal(($"/api/v1/playlists/{PlaylistId}/order", $"/api/v1/playlists/{PlaylistId}/order"), (Url(entries[1], "moveUp"), Url(entries[1], "moveDown")));
        Assert.Equal(["e2", "e1", "e3"], Ids(Body(entries[1], "moveUp")));
        Assert.Equal(["e1", "e3", "e2"], Ids(Body(entries[1], "moveDown")));
        Assert.Empty(Names(entries[1]["item"]!.AsObject()));
        Assert.Null(playlist["view"]!["actions"]);
    }

    [Fact]
    public void A_single_entry_only_removes_and_an_entry_outside_a_known_playlist_offers_nothing()
    {
        var single = Enrich(EnrichedModels.PlaylistView, Playlist("e1"), Context(), Request(Me))["entries"]![0]!.AsObject();
        var loose = Enrich(EnrichedModels.PlaylistEntryView, Parse("""{"entryId": "e1", "item": null}"""), Context(), Request(Me));
        var fromSource = Enrich(EnrichedModels.PlaylistEntryView, Parse("""{"entryId": "e1", "item": null}"""), Context(),
            Request(Me, "getPlaylist", ("id", PlaylistId)));

        Assert.Equal(["remove"], Names(single));
        Assert.Empty(Names(loose));
        Assert.Equal(["remove"], Names(fromSource));
        Assert.Equal($"/api/v1/playlists/{PlaylistId}/items/e1", Url(fromSource, "remove"));
    }

    private static JsonObject Keep(bool locked) => Parse($$"""
        {"id": "{{EntryId}}", "itemId": "{{ItemId}}", "title": "Dune", "userId": null, "userName": null, "locked": {{(locked ? "true" : "false")}},
         "reason": null, "expiresAt": null, "createdAt": "2027-01-01T10:00:00+00:00"}
        """);

    [Fact]
    public void Unkeep_removes_the_own_mark_and_the_admin_lock_only_in_an_admin_capable_client()
    {
        var own = Enrich(EnrichedModels.KeepMarkView, Keep(locked: false), Context(), Request(Me));
        var lockedUser = Enrich(EnrichedModels.KeepMarkView, Keep(locked: true), Context(adminCapability: true), Request(Me));
        var lockedAdmin = Enrich(EnrichedModels.KeepMarkView, Keep(locked: true), Context(adminCapability: true, userIsAdmin: true), Request(Me));

        Assert.Equal($"/api/v1/items/{ItemId}/keep", Url(own, "unkeep"));
        Assert.Empty(Names(lockedUser));
        Assert.Equal($"/api/v1/items/{ItemId}/keep?locked=true", Url(lockedAdmin, "unkeep"));
    }

    private const string CollectionId = "0193a1aa-0000-7000-8000-000000000041";

    private static JsonObject Card() => Parse($$"""{"id": "{{ItemId}}", "kind": "movie", "title": "Dune", "year": 2021}""");

    private static JsonObject CollectionPage(string kind, bool canEdit) => Parse($$"""
        {"collection": {"id": "{{CollectionId}}", "name": "Lieblinge", "kind": "{{kind}}", "shared": false, "libraryId": null,
          "canEdit": {{(canEdit ? "true" : "false")}}, "itemCount": 1, "preview": [{"id": "{{ItemId}}", "kind": "movie", "title": "Dune"}]},
         "items": [{"id": "{{ItemId}}", "kind": "movie", "title": "Dune"}], "nextCursor": null}
        """);

    [Fact]
    public void Cards_of_an_editable_manual_collection_offer_remove_from_collection_with_their_id()
    {
        var page = Enrich("CollectionPage", CollectionPage("manual", canEdit: true), Context(), Request(Me));
        var card = page["items"]![0]!.AsObject();
        var listed = Enrich(EnrichedModels.ItemCard, Card(), Context(), Request(Me) with { EditableCollectionId = Guid.Parse(CollectionId) });

        Assert.Equal(["removeFromCollection"], Names(card));
        Assert.Equal($"/api/v1/collections/{CollectionId}/items", Url(card, "removeFromCollection"));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["remove"] = new JsonArray(ItemId) }, Body(card, "removeFromCollection")));
        Assert.Equal(Url(card, "removeFromCollection"), Url(listed, "removeFromCollection"));
        Assert.Empty(Names(page["collection"]!["preview"]![0]!.AsObject()));
    }

    [Theory]
    [InlineData("manual", false)]
    [InlineData("smart", true)]
    [InlineData("tmdb", false)]
    public void Cards_of_other_collections_and_plain_lists_offer_nothing(string kind, bool canEdit)
    {
        var page = Enrich("CollectionPage", CollectionPage(kind, canEdit), Context(), Request(Me));
        var plain = Enrich(EnrichedModels.ItemCard, Card(), Context(), Request(Me));

        Assert.Empty(Names(page["items"]![0]!.AsObject()));
        Assert.Empty(Names(plain));
    }

    private const string LibraryId = "0193a1aa-0000-7000-8000-000000000051";

    private static JsonObject Video() => Parse("""
        {"videoId": "vid-A_1", "title": "Pasta", "channelId": "UCaaaaaaaaaaaaaaaaaaaaaa", "channelTitle": "Kochkanal",
         "publishedAt": "2027-01-01T09:00:00+00:00", "thumbUrl": "https://i.ytimg.com/vi/vid/hqdefault.jpg",
         "watched": false, "positionSeconds": null}
        """);

    [Theory]
    [InlineData("de", "Kochkanal · vor 3 Stunden")]
    [InlineData("en", "Kochkanal · 3 hours ago")]
    public void YouTube_videos_carry_subtitle_poster_web_url_and_both_sides_of_the_watched_toggle(string language, string subtitle)
    {
        var video = Enrich(EnrichedModels.YouTubeVideoView, Video(), Context(language: language),
            Request(Me, "listYouTubeVideos", ("libraryId", LibraryId)));
        var plain = Enrich(EnrichedModels.YouTubeVideoView, Video(), Context(language: language), Request(Me));

        Assert.Equal(subtitle, Label(video, "subtitle"));
        Assert.Equal("https://i.ytimg.com/vi/vid/hqdefault.jpg", video["view"]!["poster"]!.GetValue<string>());
        Assert.Equal(["unwatched", "watched"], Names(video));
        var url = $"/api/v1/youtube/libraries/{LibraryId}/videos/vid-A_1/state";
        Assert.Equal((url, url), (Url(video, "watched"), Url(video, "unwatched")));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["watched"] = true }, Body(video, "watched")));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["watched"] = false }, Body(video, "unwatched")));
        Assert.Empty(Names(plain));
        Assert.Equal(("https://www.youtube.com/watch?v=vid-A_1", "https://www.youtube.com/watch?v=vid-A_1"),
            (video["view"]!["webUrl"]!.GetValue<string>(), plain["view"]!["webUrl"]!.GetValue<string>()));
    }

    [Fact]
    public void A_YouTube_video_without_an_id_has_no_web_url()
    {
        var video = Video();
        video.Remove("videoId");

        var enriched = Enrich(EnrichedModels.YouTubeVideoView, video, Context(), Request(Me, "listYouTubeVideos", ("libraryId", LibraryId)));

        Assert.Null(enriched["view"]!["webUrl"]);
        Assert.Empty(Names(enriched));
    }

    private const string DeviceId = "0193a1aa-0000-7000-8000-000000000061";

    private static JsonObject Device(bool revoked, bool current) => Parse($$"""
        {"id": "{{DeviceId}}", "name": "Wohnzimmer", "platform": "tvos", "appVersion": "1.0", "createdAt": "2026-12-01T10:00:00+00:00",
         "lastSeenAt": "2027-01-01T09:00:00+00:00", "revokedAt": {{(revoked ? "\"2027-01-01T11:00:00+00:00\"" : "null")}},
         "current": {{(current ? "true" : "false")}}, "apiKeyId": null}
        """);

    [Theory]
    [InlineData("de", "tvos · Dieses Gerät · Zuletzt gesehen vor 3 Stunden", "tvos · Widerrufen vor 1 Stunde")]
    [InlineData("en", "tvos · This device · Last seen 3 hours ago", "tvos · Revoked 1 hour ago")]
    public void Devices_carry_their_state_and_revoke_only_while_not_revoked(string language, string active, string revoked)
    {
        var device = Enrich(EnrichedModels.DeviceView, Device(revoked: false, current: true), Context(language: language), Request(Me, "listOwnDevices"));
        var gone = Enrich(EnrichedModels.DeviceView, Device(revoked: true, current: false), Context(language: language), Request(Me, "listOwnDevices"));

        Assert.Equal((active, revoked), (Label(device, "subtitle"), Label(gone, "subtitle")));
        Assert.Equal(["revoke"], Names(device));
        Assert.Equal($"/api/v1/users/me/devices/{DeviceId}", Url(device, "revoke"));
        Assert.Null(Body(device, "revoke"));
        Assert.Empty(Names(gone));
    }

    [Fact]
    public void An_api_key_caller_or_an_unknown_caller_gets_no_device_or_key_action()
    {
        var apiKeyCaller = Request(Me, "listOwnDevices") with { ApiKeyCaller = true };

        Assert.Empty(Names(Enrich(EnrichedModels.DeviceView, Device(revoked: false, current: false), Context(), apiKeyCaller)));
        Assert.Empty(Names(Enrich(EnrichedModels.DeviceView, Device(revoked: false, current: false), Context())));
        Assert.Empty(Names(Enrich(EnrichedModels.ApiKeyView, ApiKey(valid: true), Context(), apiKeyCaller)));
        Assert.Empty(Names(Enrich(EnrichedModels.ApiKeyView, ApiKey(valid: true), Context())));
    }

    private static JsonObject ApiKey(bool valid) => Parse($$"""
        {"id": "{{EntryId}}", "name": "Skripte", "deviceId": "{{DeviceId}}", "createdAt": "2026-12-01T10:00:00+00:00",
         "lastUsedAt": "2026-12-30T12:00:00+00:00", "valid": {{(valid ? "true" : "false")}}}
        """);

    [Theory]
    [InlineData("de", true, "Gültig · Zuletzt benutzt vor 2 Tagen")]
    [InlineData("en", false, "No longer valid · Last used 2 days ago")]
    public void Api_keys_carry_state_and_last_use_and_delete_also_when_no_longer_valid(string language, bool valid, string subtitle)
    {
        var key = Enrich(EnrichedModels.ApiKeyView, ApiKey(valid), Context(language: language), Request(Me, "listApiKeys"));

        Assert.Equal(subtitle, Label(key, "subtitle"));
        Assert.Equal(["delete"], Names(key));
        Assert.Equal($"/api/v1/users/me/api-keys/{EntryId}", Url(key, "delete"));
    }

    [Fact]
    public void Blocked_users_carry_unblock_the_avatar_and_since_when()
    {
        var entry = Parse($$"""
            {"user": {"id": "{{Other}}", "name": "Kim", "avatarUrl": "/api/v1/users/{{Other}}/avatar?v=1&st=x"}, "createdAt": "2026-12-31T12:00:00+00:00"}
            """);
        var blocked = Enrich(EnrichedModels.BlockedUserView, entry.DeepClone().AsObject(), Context(language: "en"), Request(Me, "listOwnBlocks"));
        var unknownCaller = Enrich(EnrichedModels.BlockedUserView, entry, Context(language: "en"));

        Assert.Equal(["unblock"], Names(blocked));
        Assert.Equal($"/api/v1/users/me/blocks/{Other}", Url(blocked, "unblock"));
        Assert.Equal(($"/api/v1/users/{Other}/avatar?v=1&st=x", "1 day ago"), (blocked["view"]!["poster"]!.GetValue<string>(), Label(blocked, "relative")));
        Assert.Empty(Names(unknownCaller));
    }

    private const string ChannelId = "0193a1aa-0000-7000-8000-000000000071";

    private static JsonObject Channel(bool canEdit) => Parse($$"""
        {"id": "{{ChannelId}}", "number": 7, "name": "Kino", "logoUrl": null, "ageRating": 12, "now": null, "next": null,
         "canEdit": {{(canEdit ? "true" : "false")}}}
        """);

    [Fact]
    public void Channels_the_caller_may_edit_open_the_editor_and_offer_delete_other_channels_neither()
    {
        var editable = Enrich(EnrichedModels.ChannelSummary, Channel(canEdit: true), Context(), Request(Me, "listChannels"));
        var foreign = Enrich(EnrichedModels.ChannelSummary, Channel(canEdit: false), Context(), Request(Me, "listChannels"));
        var unknownCaller = Enrich(EnrichedModels.ChannelSummary, Channel(canEdit: true), Context());

        Assert.Equal(("7 Kino", "ab 12"), (Label(editable, "title"), Label(editable, "ageRating")));
        Assert.Equal($"livetv/channels/{ChannelId}", editable["view"]!["route"]!.GetValue<string>());
        Assert.Equal(["delete"], Names(editable));
        Assert.Equal($"/api/v1/channels/{ChannelId}", Url(editable, "delete"));
        Assert.Null(foreign["view"]!["route"]);
        Assert.Empty(Names(foreign));
        Assert.Equal("7 Kino", Label(foreign, "title"));
        Assert.Empty(Names(unknownCaller));
    }

    [Fact]
    public void Subscriptions_offer_both_bell_sides_and_their_uploads_route_in_a_known_library()
    {
        var channel = Parse("""{"channelId": "UC/a b", "title": "Kochkanal", "thumbUrl": "https://yt3.ggpht.com/k=s240", "bell": true}""");
        var known = Enrich(EnrichedModels.YouTubeSubscriptionView, channel.DeepClone().AsObject(), Context(),
            Request(Me, "listYouTubeSubscriptions", ("libraryId", LibraryId)));
        var unknownLibrary = Enrich(EnrichedModels.YouTubeSubscriptionView, channel, Context(), Request(Me));

        Assert.Equal(["bellOff", "bellOn"], Names(known));
        var url = $"/api/v1/youtube/libraries/{LibraryId}/channels/UC%2Fa%20b/bell";
        Assert.Equal((url, url), (Url(known, "bellOn"), Url(known, "bellOff")));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["on"] = true }, Body(known, "bellOn")));
        Assert.True(JsonNode.DeepEquals(new JsonObject { ["on"] = false }, Body(known, "bellOff")));
        Assert.Equal(($"library/{LibraryId}/channel/UC/a b", "https://yt3.ggpht.com/k=s240"),
            (known["view"]!["route"]!.GetValue<string>(), known["view"]!["poster"]!.GetValue<string>()));
        Assert.Empty(Names(unknownLibrary));
        Assert.Null(unknownLibrary["view"]!["route"]);
    }

    [Fact]
    public void Own_playlists_route_to_their_entries()
    {
        var playlist = Parse("""{"playlistId": "PLabc", "title": "Später", "thumbUrl": "https://i.ytimg.com/vi/x/hqdefault.jpg", "itemCount": 4}""");

        var enriched = Enrich(EnrichedModels.YouTubePlaylistSummary, playlist, Context(), Request(Me, "listYouTubePlaylists", ("libraryId", LibraryId)));

        Assert.Equal($"library/{LibraryId}/playlist/PLabc", enriched["view"]!["route"]!.GetValue<string>());
        Assert.Empty(Names(enriched));
    }

    [Fact]
    public void The_document_transform_decides_actions_by_the_section_source_request()
    {
        var data = new SectionData
        {
            Model = EnrichedModels.ItemReviewView,
            Items = new JsonArray(Review(Other), Review(Me)),
            Source = new DataSource { Operation = "listItemReviews", Url = $"/api/v1/items/{ItemId}/reviews" },
        };

        var result = TransformWith(Request(Me, "listItemReviews")).Apply(data, Context());
        var withoutCaller = Transform.Apply(data, Context());

        Assert.Equal(["blockAuthor", "report"], Names(result.Items![0]!.AsObject()));
        Assert.Empty(Names(result.Items[1]!.AsObject()));
        Assert.Empty(Names(withoutCaller.Items![0]!.AsObject()));
        Assert.Null(data.Items[0]!["view"]);
    }

    [Fact]
    public void Every_action_name_is_a_valid_binding_segment_and_names_its_operation()
    {
        var names = ModelActions.ByModel.SelectMany(m => m.Value.Keys).Distinct().ToList();

        Assert.All(names, n => Assert.Matches(BindingSegment(), n));
        Assert.Equal(18, names.Count);
        Assert.All(ModelActions.ByModel.Keys, m => Assert.Contains(m, EnrichedModels.All));
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]*$")]
    private static partial Regex BindingSegment();
}
