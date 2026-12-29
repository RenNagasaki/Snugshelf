# CLAUDE.md: model enrichment (`src/Snugshelf.Server/Views/Enrichment`)

Binding: `docs/features/VIEWS.md` 4.4 and 9.2, D147 "Native apps". Folder overview and the view engine:
`../CLAUDE.md`.

## Enriched models

A request with a known `Snugshelf-Catalogue` hash gets two optional properties on every enriched model:
`labels` (object, key -> display text in the request language, empty keys left out) and `view` (`ModelView`:
`route`, `progress` 0..1 rounded to 3 decimals, `poster`, `backdrop`, `webUrl` (absolute external page, hand-off target
without the engine), `actions`; null fields left out). Without the header the
answer is byte for byte the answer of before (no `labels`, no `view`, no `Vary`, the operation's own ETag).
Label separator `" · "` (same as the WebUI). Routes: `item/{id}`, `person/{id}`, `collection/{id}`,
`playlist/{id}`, `discover/{movie|show}/{catalogueId}`, `livetv/channels/{id}` (editor, only `canEdit`), `feed-entry/{id}` (`ModelRoutes`).

| Schema | labels | view |
|---|---|---|
| `ItemCard` | `subtitle` by role in `ItemEnrichers` (D165, never by kind name): `series-entry` `S2 E4 · remaining`, `standalone` with content kind `year · remaining or runtime`, `series` `year`, `standalone` `filler-capable` `remaining or duration`, `runtime`, `duration`, `remaining`, `deleteAt` | route item, progress, poster; `removeFromCollection` |
| `ItemView` | `subtitle` (episode code, `series-entry` only), `meta` (year · runtime · age rating), `runtime`, `remaining`, `ageRating`, `airDate`, `deleteAt` (`cleanup.deleteAt`) | route item, progress, poster, backdrop (from `images`) |
| `ItemCreditView`, `DiscoverCreditView` | none | route person, poster `photoUrl` |
| `DiscoverEntry` | `subtitle` (year), `availability` | route discover, poster |
| `DiscoverTitleView` | `subtitle`, `meta` (year · season count), `availability` | route discover, poster |
| `DiscoverSeasonView` | `subtitle` (episode count), `airDate`, `availability` | empty |
| `DiscoverDetailsView` | `subtitle`, `meta` (year · runtime · age rating), `runtime`, `ageRating`, `availability` | route discover, poster, backdrop |
| `RequestView` | `status`, `quality` | route discover, poster; `cancel` |
| `PersonView` | none | route person, poster photo |
| `PersonHit` | `subtitle` (title count) | route person, poster photo |
| `NotificationView` | `text` (the bell line per kind, `labels.text.*`), `relative` (createdAt) | route of the target (item, else discover); `markRead`, `delete` |
| `RecommendationView` | `title` (item title, else Discover title, else "A title"), `text` ("from recommends title"), `relative` | route item, else discover; poster; `dismiss`, `report`, `blockSender` |
| `ItemReviewView` | `relative` (updatedAt or createdAt) | `report`, `blockAuthor` |
| `PlaylistSummary`, `PlaylistView` | `subtitle` (title count) | route playlist |
| `PlaylistEntryView` | none | route item, progress, poster of the item; `remove`, `moveUp`, `moveDown` |
| `CollectionView` | `subtitle` (title count) | route collection, poster of the first preview |
| `HistoryEntry` | `relative` (playedAt) | route item, poster |
| `KeepMarkView` | `expiresAt` (relative) | route item; `unkeep` |
| `ChannelSummary` | `title` (number and name), `ageRating` | poster = logo (no progress: keeps the ETag stable); with `canEdit` route editor, `delete` |
| `ChannelView` | `ageRating` | poster = logo |
| `NowView` | `remaining` | progress (from the answer's `serverTime`) |
| `GuideChannel` | none | poster = logo |
| `ProgramView` | `duration`, `time` (`20:15 – 21:45` in the server time zone) | empty |
| `YouTubeVideoView` | `subtitle` (channel · relative), `relative` (publishedAt) | poster = thumbnail, `webUrl` = YouTube watch page; `watched`, `unwatched` |
| `YouTubeSubscriptionView` | none | `route` = `addon/snugshelf.youtube/library/{libraryId}/channel/{channelId}`, poster = channel picture, `bellOn`/`bellOff` |
| `YouTubePlaylistSummary` | none | `route` = `addon/snugshelf.youtube/library/{libraryId}/playlist/{playlistId}`, poster = playlist picture |
| `DeviceView` | `subtitle` (platform · this device · last seen or revoked, relative) | `revoke` |
| `ApiKeyView` | `subtitle` (valid or not · last used, relative) | `delete` |
| `BlockedUserView` | `relative` (createdAt) | poster = avatar; `unblock` |
| `FeedFollowView` | none | poster = source thumbnail |
| `FeedEntryView` | `subtitle` (source title · relative), `relative` (publishedAt) | `route` = `feed-entry/{id}`, poster = thumbnail; `watched`, `unwatched` |

Wrappers are walked, never labelled (`ModelContainers`): `HomeView`, `HomeHubView`, `ItemCardPage`, `SearchResult`,
`DiscoverView`, `RequestPage`, `NotificationPage`, `ItemReviewList`, `HistoryPage`, `CollectionPage`, `YouTubeFeedPage`,
`FeedFollowList`, `FeedEntryPage`.
Adding a schema: constant in `EnrichedModels` (+ `All`), an `IModelEnricher` registered in
`ModelEnrichmentServices`, the operations in `EnrichedOperations`; the unit test "every enriched model has one
enricher" and the OpenAPI integration test fail otherwise.

### Per-entry actions (`view.actions`, decision 2026-12-16)

`view.actions` = object, name -> `ModelAction { url, body? }` (`url` a full `/api/v1/...` URL, `body` the JSON the
operation needs). A name appears only when the caller may perform it now (the operation's own rules); `actions` is
left out when empty. Views bind `view.actions.<name>.url` and `.body.<field>`, never extra entry objects. Name ->
operation per model: `ModelActions.ByModel` (tests check every URL against the OpenAPI by it).

| Model | Name: operation | Present when |
|---|---|---|
| `RequestView` | `cancel`: `cancelRequest` | own request `pending`/`failed`, or any request when `AdminCapable` |
| `ItemReviewView` | `report`: `reportItemReview`, `blockAuthor`: `blockUser` | author is not the caller |
| `RecommendationView` | `dismiss`: `dismissRecommendation`; `report`: `reportRecommendation`, `blockSender`: `blockUser` | always; sender is not the caller |
| `NotificationView` | `markRead`: `markNotificationRead`; `delete`: `deleteNotification` | unread; always |
| `PlaylistEntryView` | `remove`: `removePlaylistEntry`; `moveUp`/`moveDown`: `reorderPlaylist` (body `entryIds` = whole order with the neighbour swapped) | playlist known (playlists are always own); moves not at the ends, body = the whole visible order |
| `KeepMarkView` | `unkeep`: `unkeepItem` | unlocked mark; a locked one (`?locked=true`) only when `AdminCapable` |
| `ItemCard` | `removeFromCollection`: `changeCollectionItems` (body `{ "remove": [id] }`) | the cards of a manual collection the caller may edit (`CollectionPage.items`, `listItems?collectionId=`), never preview cards |
| `YouTubeVideoView` | `watched`/`unwatched`: `setYouTubeVideoState` (body `{ "watched": true/false }`) | library known; both always (a toggle needs both sides) |
| `YouTubeSubscriptionView` | `bellOn`/`bellOff`: `setYouTubeChannelBell` (body `{ "on": true/false }`) | library known; both always (a toggle needs both sides) |
| `ChannelSummary` | `delete`: `deleteChannel` | `canEdit` (owner or admin, as the operation checks) |
| `DeviceView` | `revoke`: `revokeOwnDevice` | not revoked and `!ApiKeyCaller` (policy `interactive`) |
| `ApiKeyView` | `delete`: `deleteApiKey` | every listed key and `!ApiKeyCaller` |
| `BlockedUserView` | `unblock`: `unblockUser` | always (own blocks only) |
| `FeedEntryView` | `watched`/`unwatched`: `setFeedEntryState` (body `{ "watched": true/false }`) | signed-in caller; both always |

What decides beyond the entry is an `EnrichmentRequest` (caller id, `ApiKeyCaller`, operation, route + query values, parents):
`IEnrichmentRequests.ForHttpAsync` on the raw path (route values of the request), `ForSource(data.source)` in
documents (caller from `IHttpContextAccessor`, values by matching the source URL against its operation's GET route).
Parents: `getPlaylist` source -> `PlaylistId`, in documents also the whole order through `IPlaylistOrderLookup`
(the section carries at most 60 entries inline, not the `PlaylistView`); `PlaylistView` gives its entries id and order; `CollectionPage` with a
manual `canEdit` collection, or `listItems?collectionId=` (lookup `ICollectionEditCheck`, synchronous in the
document step) -> `EditableCollectionId`; `libraryId` value for YouTube videos and channels. A section whose source is
`getViewSection` has no parent, so playlist entries there get no `remove`: use the public operation as the source.

## Operations (`EnrichedOperations`, operation id -> body model)

GET: `getHome`, `listItems`, `getItem`, `getItemChildren`, `getSurprise`, `getSimilarItems`, `search`, `getPerson`, `getPersonTitles`,
`listLibraryPeople`, `discover`, `discoverTitle`, `discoverTitleDetails`, `listWishes`, `listRequests`, `getRequest`,
`listNotifications`, `listRecommendations`, `listItemReviews`, `listPlaylists`, `getPlaylist`,
`listLibraryCollections`, `getCollection`, `getMyHistory`, `listMyKeeps`, `listChannels`, `getChannel`,
`getChannelNow`, `getGuide`, `listYouTubeVideos`, `getYouTubeVideo`, `listYouTubeSubscriptions`, `listYouTubeChannelUploads`, `listYouTubePlaylists`, `getYouTubePlaylist`, `getNextYouTubeVideo`, `listOwnDevices`, `listApiKeys`,
`listOwnBlocks`, `listFeedFollows`, `listFeedEntries`. Writes: `updateItem`, `addWish`, `createRequest`, `approveRequest`, `declineRequest`,
`retryRequest`, `saveOwnItemReview`, `createPlaylist`, `renamePlaylist`, `addPlaylistItems`, `reorderPlaylist`,
`createCollection`, `updateCollection`, `changeCollectionItems`, `keepItem`, `createChannel`, `updateChannel`,
`setYouTubeVideoState`, `followFeed`.

## Policies (`ModelPolicies`, after the enricher)

- Store policy `apple` (D147): `RequestView.progress`, `failureCode` null; quality states `downloading` -> `requested`,
  `partial` -> `available`, `progress` null on `DiscoverEntry`, `DiscoverTitleView`, `DiscoverDetailsView` and the
  `standard`/`uhd` of `DiscoverSeasonView`; status labels never name the arr or a download.
- Admin field rule: unless `ResolveContext.AdminCapable` (admin user AND catalogue `admin: true`) or under apple,
  `RequestView.targetId`, `targetName`, `qualityProfileId`, `rootFolderPath`, `tags` are null and `targetFallback` false.

## Filter (`ModelEnrichmentFilter`, `api.AddModelEnrichment()` on the `/api/v1` group)

- No header: untouched. Unknown hash: 409 `catalogue.unknown` (localized) on enriched operations only; every other
  operation (auth, images, `/events`, ...) ignores the header.
- Known hash: `If-None-Match` is stripped before the handler (its own 304 would skip the enrichment), the result is
  buffered, enriched only when 200/201 JSON, written with the host JSON options. GET answers carry
  `ImageEtag.OkOrNotModified(context, body, language + "\n" + hash)` (ETag over final bytes, language, hash;
  `Cache-Control: private, no-cache`) and `Vary: Accept-Language, Snugshelf-Catalogue`; writes keep status and `Location`.
- Filter factories come from a group convention because `WithName` runs after the group's filters are built; the
  operation id is read lazily from the endpoint metadata.
- `IDocumentDataTransform` (`DocumentDataTransform`) runs the same pipeline on resolver data (deep copy, never mutates).

## Problem details

`Http/LocalizedProblemDetails.cs` wraps the host's `CustomizeProblemDetails` via `PostConfigure` (never a second
assignment) and sets `detail` (and `errors`) for every problem in the request language (D173; order, keys and
language fallback in `docs/features/VIEWS.md` 9.3, the mechanism in `src/Snugshelf.Server/CLAUDE.md`).

## OpenAPI (`EnrichmentOpenApi`)

`labels` and `view` (`$ref ModelView`, nothing required; `ModelView.actions` = object of `$ref ModelAction`, `url`
required, `body` optional) on every schema in `EnrichedModels.All`; every enriched
operation gets the optional `Snugshelf-Catalogue` header and a 409 `ProblemDetails`. Regenerate
`docs/api/openapi.json` (Debug build) and `web/src/api/schema.gen.ts` (`npm run api:generate`) after changes.

## Tests

Unit: `tests/Snugshelf.Server.Tests/Views/Enrichment/` (labels de/en, policies, banned words, transform purity,
problem localization, `ModelActionTests` per action name present/absent). Integration, both providers:
`tests/Snugshelf.IntegrationTests/Views/Enrichment/` (raw requests apple/admin, snapshot without header,
ETag/304/Vary, 409 scope, quality state on Discover, person titles, wishes, recommendations, item labels, OpenAPI;
`RawActionEnrichmentTests`: actions raw and in documents, URLs called for real, ETag when an action appears).
