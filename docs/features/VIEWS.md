# Server-driven views

> Status: 2026-12-14, binding for every M8 plan and every client built on it (decision D159, [OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md)).
> Amended 2026-12-16 by D163 (M8 wave 1 server views, as built: view paths, merged items, raw 409 scope, admin field
> rule, `surprise`, per-entry actions, home shelves, report and block). Amended 2026-12-20 by D168 (contract 1.3.0:
> addon routes, slot sections, navigation entries, settings and library tabs, one dispatch for built-in and addon
> views, notification `text` and switches).
> Companion: [ADDONS.md](ADDONS.md) (how addons contribute views). Background: D158 (Apple first, server-driven views),
> D147 (store rules for requests), D157 (delta sync, ETags, image signing, `oasdiff`).

The server describes every non-admin screen of a client as a declarative **view document** over `/api/v1`. A client
draws it with **blocks** built into it and hands over to **native engines** for sign-in, playback and reading. The
client reports what it can draw (its **catalogue**); the server never sends a block, block version, action or engine
the client did not report, and replaces it with a **fallback** before sending. The Apple app (iOS, iPadOS, macOS,
tvOS), the later Android app and the rebuilt WebUI draw the same documents; an addon describes its views once.

## 1. Principles

1. **Data, not code (App Store guideline 2.5.2).** Guideline 2.5.2 says an app "may not download, install, or execute
   code which introduces or changes features or functionality of the app". A view document is data: it selects and
   arranges blocks, bindings and actions that the reviewed app binary already contains, the same way a server picks
   which titles a list shows. It carries no script, no expression language, no template evaluated on the client, no
   web content and no URL of code. A new kind of behaviour (a new block or engine) needs an app update.
2. **API-first stays.** Every section points to data of a public `/api/v1` operation, every action calls a public
   operation. View endpoints are additive; no operation exists only for a view, and the WebUI gets nothing that a
   native app could not call.
3. **Server decides presentation logic.** Order, grouping, empty states, labels and what a role or store policy may
   see are decided on the server (extends ARCHITECTURE section 7 "No server rendering of UI logic": the view document
   is the delivered UI logic). Clients decide only platform conventions: layout metrics, focus movement, gestures,
   animations, typography.
4. **Capabilities select presentation, never rights.** What a client reports (admin capability, store policy, input
   model, web engine) only changes what the server describes. Every data source and every action keeps its own role
   check; a client that claims the admin capability gets nothing a non-admin may not call, and an admin in a client
   without the admin capability gets the user views (for requests: own requests only, no `scope=all`, no request
   targets, profiles, root folders or tags).
5. **One text source.** Texts are localized by the server (section 9); clients translate only their native engines.

## 2. Terms

| Term | Meaning |
|---|---|
| view | one screen, addressed by a route; delivered as a view document |
| route | stable path of a view, for example `item/0193...` or `library/0193.../shelf`; opaque to clients except `root` and deep links |
| section | a part of a view with its own data, refresh and staleness (a hub row, the detail header, the episode list) |
| block | a drawable node. **Semantic** blocks carry meaning and native look per platform (`hubRow`, `detailHeader`); **primitive** blocks are the small layer every client must support (`stack`, `text`) |
| binding | a block property that takes its value from the section data by a dot path (`$bind`) |
| model | the typed data a section binds to, always a schema of a public operation (`ItemCard`, `RequestView`) |
| action | what a block does on activation, from a closed set (section 5) |
| native engine | a client-built flow that is not described: sign-in by device code, video player, Live TV player, embedded web players, later audio player and readers |
| catalogue | what a client can draw and run: formats, blocks with versions, engines with versions and features, capabilities |
| capability | a fact about the client that changes presentation: platform family, input model, web engine, admin capability, store policy, languages |
| store policy | a set of presentation rules a store imposes; `apple` today (D147, guideline 5.2.3) |
| fallback | the replacement the server chooses for a block, action or engine the client does not support |

## 3. Endpoints

All under `/api/v1`, policy `api` (rate limit `api`), `problem+json` errors, signed image URLs as everywhere (D17).

| Operation | Purpose |
|---|---|
| `POST /clients/catalogues` (`registerCatalogue`) | Registers a catalogue (section 6). Answers `{ hash }`, 201 when new, 200 when known. Any signed-in user, API keys too; a `Snugshelf-Catalogue` header is ignored. Body at most 64 KiB (raw bytes), at most 500 block and 50 engine entries, else 400 `request.invalid`; no served format major in `formats` 406 `view.format_unsupported`; without the mandatory primitives 400 `catalogue.primitives_missing` (checked in this order, section 6.2) |
| `GET /views/root` (`getRootView`) | Root navigation of the signed-in user (section 8.1); no query parameters |
| `GET /views?route=<route>` (`getView`) | One view document. `route` is the whole route string of a `navigate` action including its own query (`surprise?seed=1`, `library/<id>/shelf?sort=title`), URL-encoded as ONE query value; the route's own parameters (`seed`, `q`, `kind`, filters) live inside it |
| `GET /views/sections/{sectionId}?route=<route>` (`getViewSection`) | One section again (refresh after an action or a stale event), same document rules and the same `route` value |

Amended by D163: the earlier catch-all paths `GET /views/{*route}` and `GET /views/{*route}/sections/{sectionId}` are
replaced by the route as a query value (a catch-all must be the last segment, collides with routes such as
`settings/sections` and is not describable in OpenAPI). A missing or repeated `route`, or any other query parameter on
`getView` and `getViewSection`, answers 400 `request.invalid`. Route strings are at most 2,048 characters and 16
segments of `[A-Za-z0-9._~:-]`, no `.` or `..` segment; the route's own query is parsed like any URL query.

Every view request carries the header `Snugshelf-Catalogue: <hash>`. Without it the server answers 400
`view.catalogue_required`; with an unknown hash 409 `catalogue.unknown` (after a `db restore` that predates the
registration, or after housekeeping removed an unused entry), and the client registers again and retries once. The
409 applies to view endpoints and to the enriched raw operations of section 4.4 only; every other operation (auth,
images, streams, `/events`, `registerCatalogue`) ignores the header, so a stale hash never locks a client out (D163).

Answers: 200 with the document and an `ETag` (section 7.3), 304 on `If-None-Match`, 404 `view.not_found` for an
unknown or malformed route, an unknown section or a resource the user may not see (never 403, no hint at hidden
content), 406 `view.format_unsupported` with `minClientVersion` when no format major is shared (section 7.1). The
checks run in the order 401, query 400, missing header 400, unknown hash 409, format 406, then the route.

**As built (D163):** endpoints in `Api/ViewEndpoints`, engine in `src/Snugshelf.Server/Views/Engine/`. A request runs
through `ViewPipeline`: route parse -> route table match (`IViewRoute` per route pattern) -> build of the unresolved
document with the user's viewer (`ItemService.ViewerAsync`) and request language -> accessibility defaults and the
accent -> resolver with model enrichment (sections 6.4, 4.4) -> runtime URL guard (every `source.url`, `source.next`,
`call`, `submit` and `toggle` URL must be an operation of the host's endpoint table with that `operationId` and method;
a section with a wrong source or a button with a wrong action is removed and an error logged) -> WebUI hand-off URLs
made absolute from the request origin and path base (or `Http:BaseUrl`) -> one serialization -> `ETag`.

## 4. Document format

### 4.1 Shape

```json
{
  "format": 1,
  "route": "home",
  "title": "Fuer dich",
  "lang": "de",
  "kind": "page",
  "redirect": null,
  "appearance": { "accent": "#c46a2b", "backdrop": null },
  "sections": [ { "id": "featured", "...": "see 4.2" } ],
  "toolbar": [ { "type": "button", "v": 1, "props": { "icon": "search", "label": "Suche" }, "action": { "type": "navigate", "route": "search" } } ]
}
```

- `format`: the format major the server chose (section 7.1).
- `kind`: `page` (scrolling page), `tabs` (a page whose first section is a `tabs` block switching sub-routes, used by
  library tabs), `form` (a settings form with one submit), `sheet` (presented modally on top of the current view).
- `redirect`: a route the client replaces the current one with (a removed tab, for example `library/{id}/browse`
  without a catalogue provider; the pick of the `surprise` route, 8.2).
  When set, `sections` is empty. Merged items get no server `redirect` (D163, amends this field): the server keeps no
  old-id mapping (D67: it exists only in the `item-merged` event), so the old id answers 404 `view.not_found` and the
  client follows `item-merged` to the target (section 4.6).
- `appearance`: values the client applies to this view: `accent` (D116), `backdrop` (image of the view's backdrop,
  D151, `null` when off or none). Server logo and avatars come as `image` props.
- `toolbar`: blocks of the view's bar (search, filter, more menu).
- A document is at most 512 KiB, at most 40 sections, at most 60 inline entries per section (section 4.4); the server
  shortens inline pages to stay inside, the rest comes through the section source.

### 4.2 Sections

```json
{
  "id": "continue-watching",
  "title": "Weiterschauen",
  "block": { "type": "hubRow", "v": 1, "props": { "style": "landscape" }, "item": { "type": "itemCard", "v": 1, "props": { "progress": { "$bind": "view.progress" } } } },
  "data": {
    "model": "ItemCard",
    "items": [ { "id": "0193...", "title": "...", "labels": { "subtitle": "S2 E4" } } ],
    "source": { "operation": "getHome", "url": "/api/v1/home?seed=48213", "next": null, "etag": "\"a1\"" }
  },
  "staleOn": ["item-state", "progress", "item"],
  "empty": { "type": "text", "v": 1, "props": { "text": "Nichts angefangen", "style": "secondary" } },
  "a11y": { "heading": 2 }
}
```

- `block`: the block tree of the section. List blocks (`hubRow`, `posterGrid`, `list`, `episodeList`) take an `item`
  template that is drawn once per entry of `data.items`, bound to that entry.
- `data`: absent for static sections. `model` names the schema of the entries (a component schema of
  `docs/api/openapi.json`). `items` is the first page (inline) or, for single-object sections, `item`.
- `staleOn`: event selectors (section 4.6).
- `empty`: the block shown when the section has no entries; without it an empty section is not sent.
- `a11y.heading`: heading level of the section title (1 is the view title).

### 4.3 Blocks and bindings

A block is `{ "type", "v", "props", "children"?, "item"?, "action"?, "a11y"? }`.

- `type` and `v` (integer version) name a catalogue entry. The server sends only pairs the client reported.
- `props` are literals or bindings `{ "$bind": "<path>" }`. A path is a dot path into the bound entry
  (`userState.watched`, `labels.runtime`, `view.poster`), at most 8 segments, letters, digits and `_` only; a missing
  value counts as absent. A binding is allowed only on props the block's catalogue entry declares as bindable. There
  are no conditions, operators, string templates or formatting on the client: anything computed comes as a field or a
  label from the server.
- `a11y`: `label` (accessible name, server text), `role` override for primitives, `hint`. Every block with an action
  and every icon-only block has a `label` (icon rule of D153 and D156: the label is also the tooltip where the
  platform has one).
- Unknown props are ignored by clients (additive props never need a new version, section 7.2).
- Inside an `item` template, action fields (`route`, `params` values, `url` and `body` values) may be bindings too, with
  the same path rules; elsewhere actions are literal.
- **Absent bound URL (D163):** when the bound `url` of an entry's action (`call`, `toggle.on`/`off`, `handoff`) or the
  bound `route` of its `navigate` is absent for an entry, the client does not offer that control for this entry (no
  disabled button, no error); the other entries keep theirs. This is how per-entry actions (4.4), per-entry web pages
  (`view.webUrl`) and per-entry pages only some entries have (the channel editor through `view.route`) are switched off.
- **Per-entry actions (D163):** because there are no string templates, an entry's call target comes as data: an item
  template binds `view.actions.<name>.url` and `view.actions.<name>.body.<field>` of the entry (section 4.4), never a
  URL assembled on the client and never an extra entry object beside the model.

### 4.4 Data and sources (hybrid)

A data section carries its first page inline and a **source** for everything after it:

- `source.operation` and `source.url`: a public operation and its URL with every parameter set (filters, sort,
  `libraryId`, `seed`). The client fetches more pages from `next` (cursor URL from the operation's paging), refreshes
  with `If-None-Match: etag`, and uses `updatedSince` and `Snugshelf-Sync-Point` where the operation offers them
  (D157). Requests to sources carry the same `Snugshelf-Catalogue` header, so labels and the store policy apply to
  them too (sections 6.4 and 9.2).
- A section whose data has no public operation of its own uses `getViewSection` as its source; such a section must
  still name in `ADDONS.md`/this document which public operations its content comes from, so a native client could
  rebuild it from them.
- `model` entries are exactly the schema of the source operation plus two additive objects that the server adds to
  every model of a document and of a raw operation called with a catalogue hash: `labels` (texts, section 9.2) and
  `view` (`route` of the entry's own view, `progress` 0..1 where a position exists, `poster` and `backdrop`: the
  signed URL of the image the server chose for this entry, `webUrl`: the absolute `https` URL of the entry's page
  outside the server, today the watch page of a `YouTubeVideoView`, the hand-off target when the client lacks the
  engine, `actions`: the per-entry calls below); the inline page and a fetched page are interchangeable.
- **Enriched models (as built, D163):** `ItemCard`, `ItemView`, `ItemCreditView`, `DiscoverCreditView`,
  `DiscoverEntry`, `DiscoverTitleView`, `DiscoverSeasonView`, `DiscoverDetailsView`, `RequestView`, `PersonView`,
  `PersonHit`, `NotificationView`, `RecommendationView`, `ItemReviewView`, `PlaylistSummary`, `PlaylistView`,
  `PlaylistEntryView`, `CollectionView`, `HistoryEntry`, `KeepMarkView`, `ChannelSummary`, `ChannelView`, `NowView`,
  `GuideChannel`, `ProgramView`, `YouTubeVideoView`, `YouTubeSubscriptionView`, `YouTubePlaylistSummary`, `DeviceView`, `ApiKeyView`,
  `BlockedUserView`, `FeedFollowView`, `FeedEntryView` (contract 1.6.0, D171). Wrappers (`HomeView`, `ItemCardPage`, `SearchResult`, `RequestPage`, `NotificationPage`, ...) are
  walked, never labelled. `view.route` is one of `item/{id}`, `person/{id}`, `collection/{id}`, `playlist/{id}`,
  `discover/{kind}/{catalogueId}`, on a `ChannelSummary` the caller may edit, `livetv/channels/{id}` (the channel editor), and
  on YouTube subscriptions and playlists `addon/snugshelf.youtube/library/{libraryId}/channel/{channelId}` and
  `addon/snugshelf.youtube/library/{libraryId}/playlist/{playlistId}` (D178),
  on a `FeedEntryView` `feed-entry/{id}` (D171);
  `view.progress` is rounded to 3 decimals; null fields are left out. The OpenAPI document shows `labels` (object of strings) and `view` (schema `ModelView`) as optional on
  every enriched schema; nothing in them is required.
- **Enriched raw operations:** the GET operations that answer these models (for example `getHome`, `listItems`,
  `getItem`, `getItemChildren`, `getSimilarItems`, `search`, `discover`, `listRequests`, `getRequest`,
  `listNotifications`, `listRecommendations`, `listItemReviews`, `getPlaylist`, `getCollection`, `listMyKeeps`,
  `listChannels`, `getGuide`, `listYouTubeVideos`, `listYouTubeSubscriptions`, `listYouTubeChannelUploads`,
  `listYouTubePlaylists`, `getYouTubePlaylist`, `getNextYouTubeVideo`, `listOwnDevices`, `listApiKeys`,
  `listOwnBlocks`, `listFeedFollows`, `listFeedEntries`) and the writes that return one (`createRequest`, `saveOwnItemReview`,
  `changeCollectionItems`, `setYouTubeChannelBell`, `followFeed`, ...). With a known hash their answer is enriched and carries its
  own `ETag` (section 7.3); without the header it stays byte for byte the answer of before.

**Per-entry actions (`view.actions`, D163):** an object, name -> `ModelAction { url, body? }`. `url` is a full
`/api/v1/...` URL of one public operation, `body` the JSON values that operation needs for this entry. A name is
present only when the caller may perform it at that moment (the operation's own rules decide); `actions` is left out
when empty. Names use the binding path rules of 4.3.

| Model | Name: operation | Present when |
|---|---|---|
| `RequestView` | `cancel`: `cancelRequest` | own request `pending` or `failed`; any request for an admin in a client with the admin capability |
| `ItemReviewView` | `report`: `reportItemReview`; `blockAuthor`: `blockUser` | the author is not the caller |
| `RecommendationView` | `dismiss`: `dismissRecommendation`; `report`: `reportRecommendation`; `blockSender`: `blockUser` | `dismiss` always; the other two when the sender is not the caller |
| `NotificationView` | `markRead`: `markNotificationRead`; `delete`: `deleteNotification` | `markRead` while unread; `delete` always |
| `PlaylistEntryView` | `remove`: `removePlaylistEntry`; `moveUp`, `moveDown`: `reorderPlaylist` (body `entryIds`, the whole order with the neighbour swapped) | the playlist is known from the source (`getPlaylist`); moves not at its ends; the order is always the whole playlist the caller sees, also when a document carries only the first 60 entries inline |
| `KeepMarkView` | `unkeep`: `unkeepItem` | an unlocked mark; a locked one only for an admin in a client with the admin capability |
| `ItemCard` | `removeFromCollection`: `changeCollectionItems` (body `{ "remove": [<itemId>] }`) | cards of a manual collection the caller may edit (`getCollection`, `listItems?collectionId=`), never preview cards |
| `YouTubeVideoView` | `watched`, `unwatched`: `setYouTubeVideoState` (body `{ "watched": true }` or `false`) | the library is known from the source; both always, a toggle needs both sides |
| `YouTubeSubscriptionView` | `bellOn`, `bellOff`: `setYouTubeChannelBell` (body `{ "on": true }` or `false`) | the library is known from the source (`listYouTubeSubscriptions` lists only subscribed channels); both always, a toggle needs both sides |
| `ChannelSummary` | `delete`: `deleteChannel` | `canEdit` (owner or admin); the same channels carry `view.route` to their editor |
| `DeviceView` | `revoke`: `revokeOwnDevice` | the device is not revoked and the caller is not signed in with an API key (the operation answers 403 then) |
| `ApiKeyView` | `delete`: `deleteApiKey` | every listed key, also one no longer valid; never for a caller signed in with an API key |
| `BlockedUserView` | `unblock`: `unblockUser` | always (the list holds only the caller's own blocks) |
| `FeedEntryView` | `watched`, `unwatched`: `setFeedEntryState` (body `{ "watched": true }` or `false`) | signed-in caller; both always, a toggle needs both sides (D171) |

What decides beyond the entry comes from the request: the caller, the operation and its route and query values. In a
document the server reads them from the section's `source`, so a section whose source is `getViewSection` has no such
context: views use the public operation as the source of every section with per-entry actions.
- Signed image URLs inside documents follow D17 and D157 (6): a document is an image list, its `ETag` covers the
  image window.

### 4.5 Forms

Settings and editors are views of `kind: "form"` or sections with a `form` block:

- `form` carries `fields` (blocks such as `textField`, `toggle`, `select`, `languagePicker`, `multiSelect`), `values`
  (current values keyed by field name), and `submit` (an action of type `submit`, section 5). JSON shape (as built,
  D163): the fields are the form block's `children`, the values its prop `values`, the submit its `action`. A field
  `name` is a dot path into `values` and into the submitted body.
- Field props: `name`, `label`, `help`, `required`, `min`/`max`/`maxLength`, `options` (value and label, server
  texts), `secret` (write-only, shown as "set" or "not set").
- Validation is the operation's own: a 400 `problem+json` with `errors` keyed by field name carries server-localized
  messages that the client shows at the fields. Clients may check `required` and lengths before sending; the server
  check decides.
- As built (D173): `errors` is an object from the JSON body path the form field `name` uses (dot path, for example
  `blocks.0.entries.0.count` in the schedule form) to the field's text in the request language. It names every failing
  field where the validator collects them (else the first); the first field's text is also the problem's `detail`; a
  field without a text is left out; an `errors` extension a problem already carries is never overwritten (the
  catalogue's `errors.blocks` of `registerCatalogue` and the list of `{sourceItemId, code}` of `matchImportSourceItems`
  keep their shapes and their own OpenAPI schemas). Live TV answers keep the extension `field` (bracket form, for
  example `blocks[0].entries[0].count`) beside `errors`. Library settings fields are `settings.<key as validated>` (an
  addon type's key as sent, a built-in type's key as its handler reads it, for example `settings.EpisodeOrdering`); the
  item setting is `episodeOrdering`. An addon's `SettingsProblem.Field` gets the addon's translation of
  `<addonId>.<code>`, else the addon's literal `Detail` (ADDONS.md 5.4); a built-in contract validator's field gets the
  `item.setting_invalid` default. Binding and JSON type errors (a body that does not parse or a value of the wrong
  type) answer the localized `request.invalid` default without `errors`; `errors` covers semantic validation only.
- Addon settings forms use the same blocks (ADDONS.md section 5); forms of admin settings are served only to clients
  with the admin capability (section 8.3).

### 4.6 Live updates

`staleOn` lists selectors on the existing SSE event types (ARCHITECTURE section 7 "Events"): `"<type>"` or
`"<type>:<scope id>"` (item, library, channel or request id). The client:

- marks every section whose selector matches an incoming event stale and refreshes the visible stale sections from
  their source (or `getViewSection`) with `If-None-Match`; hidden ones refresh when they become visible;
- refreshes the whole view on `resync`; on `item-merged` whose old id the current route names it replaces the view
  with the same route for the target id (D163: the server has no old-id mapping, the old id answers 404);
- on `server-updated` re-fetches `GET /system/info`, registers its catalogue again when the server's
  `viewFormats` changed, and reloads root and the current view;
- never polls: views without a matching event refresh only on navigation or an action's `then`.

Event visibility is unchanged (`IEventVisibility`); a view never subscribes to events the user could not receive.

### 4.7 Accessibility and appearance

- **Names and roles:** every actionable or icon-only block carries `a11y.label` (server text); primitives may set
  `a11y.role`; section titles carry `a11y.heading` (the view title is level 1). Images carry `a11y.label` or are
  marked decorative.
- **Focus (tvOS, Android TV, keyboard):** a section is one focus group in document order; within a section the block
  order is the focus order; `hubRow`, `posterGrid` and `guideGrid` move focus natively per platform. A section may set
  `focus: "initial"` for the element focused on arrival (for example the play button of a detail page). Clients never
  reorder focus themselves.
- **WCAG:** the rebuilt WebUI meets WCAG 2.2 AA (ARCHITECTURE section 8) with the same documents; the server's part
  is complete names, headings, labels and the contrast-checked accent of the appearance settings (D116).
- **Icons:** icon rule of D153/D156, symbols as catalogue entries (section 6.5) with the label as text fallback.
- **Appearance:** `appearance.accent` (D116) and `appearance.backdrop` (D151) per view; server logo and avatars as
  `image` props from the existing image operations; light or dark theme stays a client and user setting.

## 5. Actions

The closed set; anything else is not an action. Every action can carry `confirm` (`title`, `message`,
`confirmLabel`, `destructive`), shown by the client before it runs.

| Type | Fields | Behaviour |
|---|---|---|
| `navigate` | `route`, `replace?` | Push (or replace) a view |
| `present` | `route` | Show a view of `kind: "sheet"` modally |
| `back` | | Pop the current view or close the sheet |
| `call` | `operation`, `method`, `url`, `body?`, `then?` | Call one public `/api/v1` operation (`url` must start with `/api/v1/`, `operation` must be its `operationId`). `then`: `refresh` (section ids of this view), `navigate`/`replace` (route), `back`, `toast` (server text) |
| `toggle` | `bind`, `on`, `off` | A two-state control bound to a boolean (`userState.watched`). The client shows the new state at once (optimistic), runs `on` or `off` (both `call` actions) and reverts with the problem text on failure |
| `submit` | `operation`, `method`, `url`, `then?` | Send the enclosing form's values as the JSON body; field errors as in 4.5 |
| `engine` | `engine`, `params` | Hand over to a native engine (section 6.3), for example `video-player` with `{ itemId, mediaVersionId?, resume }` |
| `openUrl` | `url` | Open an external `https` link in the platform browser. Never sent to a client without a web engine (section 6.4) |
| `handoff` | `url`, `label` | Show a QR code and the short URL so the user continues on another device (section 6.4) |
| `refresh` | `sections?` | Reload the named sections or the whole view |

`call` and `submit` follow the operation's normal rules (auth, rate limits, idempotency, 202 jobs). A view never
contains a credential; `url` carries no token.

JSON shape (as built, D163): every action is an object with the discriminator `type`; `then` is an object with its
own `type`: `{ "type": "refresh", "sections": [...] }`, `{ "type": "navigate", "route": ... }`,
`{ "type": "replace", "route": ... }`, `{ "type": "back" }`, `{ "type": "toast", "text": ... }`. `toggle.on` and
`toggle.off` are written with `"type": "call"`. `method` is an upper-case HTTP verb.

## 6. Catalogue and capabilities

### 6.1 Catalogue document

```json
{
  "client": { "name": "snugshelf-apple", "version": "1.0.0", "platform": "tvos" },
  "formats": [1],
  "blocks": [
    { "type": "stack", "v": [1] },
    { "type": "hubRow", "v": [1] },
    { "type": "itemCard", "v": [1] }
  ],
  "engines": [
    { "type": "device-code-sign-in", "v": 1 },
    { "type": "video-player", "v": 1, "features": ["hls", "direct", "remux", "libass", "decode-fallback", "trickplay"] },
    { "type": "live-player", "v": 1, "features": ["client-stitching", "live-hls", "timeshift"] }
  ],
  "icons": ["play", "search", "heart", "check", "plus", "more"],
  "capabilities": {
    "input": ["focus"],
    "webEngine": false,
    "admin": false,
    "storePolicy": "apple",
    "languages": ["de", "en"]
  }
}
```

- `blocks[].v` lists every version of that block the client can draw.
- `platform`: `ios`, `ipados`, `macos`, `tvos`, `android`, `androidtv`, `web`.
- `input`: any of `focus` (remote, keyboard focus), `touch`, `pointer`.
- `webEngine`: the client can show web content (embedded players, browser). tvOS: `false`.
- `admin`: the client has admin views (WebUI: `true`; the Apple app: always `false`).
- `storePolicy`: `null` or `apple`.
- `icons`: symbol names the client can draw (section 6.5).

### 6.2 Registration and storage

The server normalizes a catalogue (entries sorted, versions sorted, duplicates removed), stores it under the SHA-256
of the normalized JSON in the core table `ClientCatalogue` (hash, document, `CreatedAt`, `LastUsedAt`; no user
reference, so no purge, merge, export or user deletion part) and answers the hash. A client registers at start, after
an app update and after 409 `catalogue.unknown`; it keeps the hash per server. `LastUsedAt` is written at most once a
day per hash; housekeeping deletes entries unused for 180 days. The table is in the database backup; a restore that
lacks a newer registration leads to the 409 above.

**As built (D163):** required are `client` (`name`, `version`, each 1 to 100 characters, `platform`), `formats`
(positive integers), `blocks` (each with at least one positive version) and `capabilities` with `input`; `engines`,
`icons`, engine `features` and `languages` may be left out (empty), `webEngine` and `admin` default to `false`,
`storePolicy` to `null`. Block, engine, feature, icon and language names are 1 to 100 ASCII letters, digits and
`. _ : -`, starting with a letter or digit. Refusals in this order: the raw body over 64 KiB, more than 500 blocks or
50 engines, malformed JSON, a missing member, an unknown platform or input, a bad name -> 400 `request.invalid`; no
served format major -> 406 `view.format_unsupported` with `minClientVersion`; missing primitives -> 400
`catalogue.primitives_missing` with the missing names under `errors.blocks`. The normalized form sorts entries by
type, versions ascending, features, icons and languages sorted and distinct; the hash is the lowercase hex SHA-256 of
its canonical UTF-8 JSON. A cached hash whose row is gone (housekeeping, restore) is evicted on its next use and
answers 409.

### 6.3 Native engines

| Engine | Version 1 | Hand-over params |
|---|---|---|
| `device-code-sign-in` | device code flow (ARCHITECTURE section 7 "Auth"), shown before any view | none |
| `video-player` | `decidePlayback`, sessions, progress, track choice, decode fallback (D157 (10)), typeset subtitles (D134) | `itemId`, `mediaVersionId?`, `resume`, `queue?` (route of a playlist or next-up context) |
| `live-player` | `playChannel`, client stitching or live HLS (D141), timeshift | `channelId` |
| `youtube-embed` | the official embedded player in a web view (D155 (i), D164); needs `webEngine` | `videoId`, `libraryId`, `from?` (the list the video was opened from: `feed`, `channel:<channelId>` or `playlist:<playlistId>`; the engine asks `getNextYouTubeVideo` with it after the end) |
| `trailer-embed` | embedded trailer player (D149 (5)); needs `webEngine` | `videoKey`, `site` |
| `audio-player`, `page-reader`, `epub-reader` | reserved for later library types; a new engine needs an app update | |

Engine features let the server choose (for example no `libass` feature: typeset subtitles are burned in by the
transcoder as today for clients without it).

### 6.4 Fallbacks

The server resolves every document for the client's catalogue before sending:

1. **Blocks:** for each block it takes the highest version the client reported that the server can render. If the
   client knows none, the block is replaced by its declared fallback (section 6.6), recursively, until every block is
   known. Every fallback chain ends in mandatory primitives, so resolution always succeeds.
2. **Engines:** an `engine` action whose engine (or a required feature) the client lacks is replaced by `handoff`
   when the target has a web URL (YouTube video, trailer), otherwise the action and its button are removed.
3. **No web engine** (`webEngine: false`, tvOS): `openUrl` becomes `handoff`; flows that need a browser (the Plex PIN
   sign-in of the self-import, the Google consent of the YouTube account link) are described as `handoff` to
   the WebUI page that runs them; trailer buttons are removed (a trailer is not worth a second device). YouTube
   libraries stay visible; playing a video is a `handoff` to the video's page (bound to the entry's `view.webUrl`).
4. **Icons:** an icon the client did not report is dropped and its label shown as text.
5. **Store policy `apple`** (D147, amended by D159): the server applies it to documents **and to every raw operation
   called with a catalogue hash whose policy is `apple`**. Quality state (`QualityState`, on Discover cards and
   details, person titles, watchlist wishes, recommendations, library browse lists): `downloading` is sent as
   `requested`, `partial` as `available` with the available seasons. Requests (`RequestView`): `status` keeps its
   neutral enum value and `labels.status` carries the D147 text (`pending`, `approved`, `sent` read "requested");
   `progress`, `failureCode` and every request target field (`targetId`, `targetName`, `qualityProfileId`,
   `rootFolderPath`, `tags`) are `null` and `targetFallback` is `false` (a boolean, D163); `RequestView` has no
   estimated completion field (D163), so there is nothing to clear. Failed requests carry the generic text.
   No text names Sonarr, Radarr or "*arr" or uses the word "download". Without the header raw operations stay as in
   D147. Reviews and recommendations stay (section 8.2: report and block).
6. **Admin:** a client without the admin capability never receives admin views, admin sections or admin actions,
   whatever the user's role. **Admin field rule (D163):** unless the user is an admin AND the catalogue reports
   `admin: true`, `RequestView.targetId`, `targetName`, `qualityProfileId`, `rootFolderPath` and `tags` are `null` and
   `targetFallback` is `false`, under any store policy, in documents and in raw operations called with the header,
   so an inline page and a fetched page stay interchangeable (4.4). In the request sheet the advanced fields are
   marked admin-only, so a non-admin with the right to request advanced options sees none in views.

**Raw operations with the header (D163):** the store policy, the admin field rule, `labels` and `view` apply to the
enriched raw operations of 4.4; an unknown hash answers 409 `catalogue.unknown` only there (section 3).

The resolver is pure (document, catalogue, policy) -> document and is covered by table tests in the server plan: one
case per semantic block with a client that lacks it, one per engine, the store policy on every request field.

**As built (D163):** the resolver lives in the host (`src/Snugshelf.Server/Views/Resolution/`, `ViewResolver`), not in
the addon contract; only the document model is public in `Snugshelf.Addons.Abstractions.Views` (ADDONS.md 2.1). Route
builders return the unresolved document for the full catalogue v1 and mark nodes with server-internal annotations that
are never serialized: `WebUrl` (an engine target with a web page, for the hand-off), `RequiresBrowser` (a flow that
needs the WebUI page), `AdminOnly` and `StoreHidden` (removed under `apple`). Rules at every block position (section
block, item template, children, `empty`, toolbar, form fields), in this order:

- highest shared version, else the fallback of 6.6, resolved again until every node is a reported pair; a block type
  the server does not know is kept only when the client reported exactly its version;
- a binding on a prop the catalogue entry does not declare bindable is removed (unknown props pass); a binding in an
  action outside an item template removes the action;
- an engine the client lacks (or a required feature: `trailer-embed` and `youtube-embed` need `webEngine`) becomes a
  `handoff` when the node is marked `WebUrl`, else the action is removed; inside an item template `WebUrl` may be a
  binding (`view.webUrl`), which the `handoff` carries as its bound `url` (4.3); a bound `WebUrl` outside a template
  removes the action;
- an addon sets the web page of its own `engine` action with `IViewLinks.WithWebPage` (contract 1.8.0, D177): the separate
  mark `AddonWebPage` is used like `WebUrl` and is not stripped from addon content, while marks copied from a host-built
  section still are. A literal must be an absolute `https` URL; a bound value comes from the addon's own entries and is not
  checked. `trailer-embed` without a web engine is removed even when marked;
- `webEngine: false`: `openUrl` becomes `handoff` (same URL, the a11y label as label), `RequiresBrowser` nodes become a
  `handoff` to their WebUI URL, trailer buttons are removed, YouTube play becomes a `handoff` to the video page;
- icons outside `catalogue.icons`: an `icon` primitive becomes `text` with its label, an `icon` prop is dropped and
  the label stays;
- `AdminOnly` nodes, sections and actions are removed unless the admin capability holds; `StoreHidden` nodes are
  removed under `apple`;
- a `button` whose action was removed is removed with it; other blocks keep themselves without the action;
  containers left without children are dropped; a section left with no block content and no data, or with a data
  section without entries and without `empty`, is dropped;
- then model enrichment and the policies (4.4, items 5 and 6) on every `data`, on deep copies;
- limits: at most 40 sections; more than 60 inline entries are cut to 60 with `source.next` set to `null` and
  `source.url` kept (the client refetches from the first page, so no entry is unreachable); above 512 KiB inline
  pages are cut the same way from the last section backwards, only in sections with a source, never whole sections.

### 6.5 Icons

Icons are named symbols (`play`, `resume`, `search`, `heart`, `heart-filled`, `check`, `plus`, `more`, `edit`,
`delete`, `share`, `bell`, `bell-ring`, `bell-off`, `filter`, `sort`, `shuffle`, `cast`, `subtitles`, `audio`, `info`,
`settings`, `back`, `close`, `warning`, `error`, `lock`, `qr`). `bell-ring`/`bell-off` are the two states of a
per-channel notification switch (D164). One meaning per symbol (D156). A client maps each to its platform symbol
set; the WebUI uses its current icon set. New symbols are additive.

### 6.6 Block catalogue, version 1

**Mandatory primitives** (every client, every format version; `registerCatalogue` refuses a catalogue without them
with 400 `catalogue.primitives_missing`):

| Primitive | Props (bindable in italics) |
|---|---|
| `stack` | `axis` (`vertical`/`horizontal`), `spacing`, `align`; children |
| `scroll` | `axis`; children |
| `text` | *`text`*, `style` (`title`, `headline`, `body`, `secondary`, `caption`), `maxLines` |
| `image` | *`url`*, `aspect`, `fit`, *`placeholder`* (text) |
| `icon` | `name`, `label` |
| `button` | *`label`*, `icon`, `style` (`primary`, `secondary`, `plain`, `destructive`); action |
| `list` | `item` template; data |
| `grid` | `minItemWidth`, `item` template; data |
| `spacer`, `divider` | |
| `badge` | *`text`*, `tone` |
| `progress` | *`value`* (0..1), `label` |
| `textField`, `toggle`, `select`, `multiSelect` | form fields (4.5) |
| `form` | fields, values, submit |
| `handoff` | `url`, `label`, `qr` (bool) |

**Semantic blocks** and their fallback:

| Block | Purpose | Fallback |
|---|---|---|
| `navigation` | root tabs or sidebar entries (8.1) | `list` of `button` |
| `tabs` | sub-route switcher (library tabs, settings groups) | `stack` horizontal of `button` |
| `hero` | carousel of featured titles (D121, D152) | `hubRow` |
| `hubRow` | horizontal row of cards | `list` |
| `itemCard` | poster card with title, subtitle, progress, watched mark, delete date | `stack` of `image`, `text`, `progress`, `badge` |
| `posterGrid` | grid of cards with paging and letter index | `grid` |
| `filterBar` | filter, sort and facet chips bound to a source (`getItemFacets`) | `stack` of `select` |
| `detailHeader` | backdrop, poster, title, meta line, ratings, overview, progress and caption of the play target | `stack` of `image`, `text`, `progress`, `text` |
| `actionBar` | play or resume, trailer, watched, favorite, watchlist, more | `stack` horizontal of `button` |
| `versionPicker` | media versions and tracks of an item | `select` |
| `seasonPicker` | season switcher of a show | `tabs` |
| `episodeList` | episodes with still, number, runtime, progress | `list` of `itemCard` |
| `castRow` | people with photo and role | `hubRow` |
| `reviewList` | reviews with author, rating, text, report and block actions | `list` of `text` |
| `ratingControl` | own rating 0..100 | `select` |
| `searchField` | query input with suggestions, drives `navigate` with `q` | `textField` |
| `personHeader` | person photo, name, known-for, biography | `detailHeader` |
| `requestCard` | request title, quality, status (store policy applied) | `itemCard` |
| `requestForm` | request seasons and quality (advanced fields only with the right) | `form` |
| `notificationItem` | notification with icon, text, time, read state | `stack` of `icon`, `text` |
| `guideGrid` | channels by time with now and next | `list` of `channelTile` |
| `channelTile` | channel logo, name, current program, progress | `stack` of `image`, `text`, `progress` |
| `playlistRow` | playlist entry with reorder handle | `list` |
| `historyRow` | play event with time and item | `stack` of `text` |
| `languagePicker` | language list with "original" and "none" | `select` |
| `sortableList` | reorder (sidebar order, sections, playlists) with move up/down | `list` of `button` |
| `settingsGroup` | titled group of form fields with help text | `stack` of form fields |
| `emptyState` | icon, title, text and one action | `stack` of `icon`, `text`, `button` |
| `qrSignIn` | device code approval code entry (`/link`) | `form` |

**Prop shapes of version 1 (as built, D163, `Views/Resolution/BlockCatalogueV1`):** every block is served in version 1
only. Bindable props of the semantic blocks (all others are literal): `itemCard` `title`, `subtitle`, `image`,
`progress`, `watched`, `badge`; `detailHeader` `title`, `subtitle`, `meta`, `overview`, `poster`, `backdrop`, `progress` (0..1), `caption` (text; both
optional and additive under 7.2: the video item views set them as literals from `getPlayTarget`, `progress` =
`positionTicks / (runtimeSeconds * 10^7)` clamped to 0..1 and absent without resume, `caption` on a show "Staffel 2 -
Folge 3", on a season "Folge 3" with the separator of `docs/sprache.md`, absent without the numbers);
`personHeader` `name`, `photo`, `knownFor`, `biography`; `requestCard` `title`, `status`, `quality`, `poster`,
`progress`; `channelTile` `logo`, `name`, `program`, `progress`; `historyRow` `title`, `subtitle`, `time`;
`notificationItem` `text`, `time`. Literal props the covered views use: `emptyState` `title`, `text`, `icon`,
`actionLabel` and one action; `notificationItem` `iconLabel`; `filterBar` `sort`, `sortLabel`, `sortOptions` (value
and label), `filters`, `facetsUrl`; `tabs` `selected` and `tabs` (key, label, route). The `reviewList` item template
holds the report and block actions of each entry (bound to `view.actions`, 4.4). `navigation`, `hero`, `hubRow`,
`posterGrid`, `actionBar`, `playlistRow`, `sortableList` and `settingsGroup` are containers (children or an item
template). Each fallback produces the tree of the table above, for example `detailHeader` -> `stack` of `image`
(poster, bound), `text` title, `text` meta, `text` overview, `progress` (value = `progress`), `text` caption (style
`caption`), each only when set; `seasonPicker` -> `tabs`; `personHeader` ->
`detailHeader`; `requestCard` -> `itemCard`.

## 7. Versioning and caching

### 7.1 Format majors

`format` changes only for a break of the envelope (sections 4.1 to 4.6, action semantics). The server lists its
majors in `GET /system/info` (`viewFormats`, `[1]` today) and picks the highest major in the client's `formats`. An older major
stays served for **at least 12 months** after the first release that offers the new one; afterwards
`registerCatalogue` and `getView` refuse it with 406 `view.format_unsupported` and `minClientVersion`. Format 1 has
no retirement date (D163). As built, the served majors and `minClientVersion` per platform come from the injectable
`IViewFormats` (default: served `[1]`, `minClientVersion` `null` for every platform while no major was retired).

### 7.2 Block versions

A block's version rises when a prop changes meaning or a required prop is added; new optional props, new style
values with a documented default and new bindable props are additive and keep the version. The server keeps
rendering every block version for as long as the format major that introduced it is served. The same holds for
engines: a new optional hand-over param is additive and keeps the engine version (an engine ignores params it does
not know, for example `from` of `youtube-embed`). View documents,
catalogue and section schemas are part of `docs/api/openapi.json` (exported from code) and so under `openapi:breaking`
and `docs/api/breaking-allowed.txt` (D157 (8)); a block version or format major removal is a listed break.

### 7.3 ETag and caching

The `ETag` of a document or section covers the content, the language, the catalogue hash (and so capabilities and
store policy) and the image window (D157 (6): through `ImageEtag.OkOrNotModified`, view endpoints join the table in
`src/Snugshelf.Server/Api/etags.CLAUDE.md`). Responses carry `Vary: Accept-Language, Snugshelf-Catalogue` and
`Cache-Control: private, no-cache`. After an app update a client registers a new catalogue and so gets a new hash:
cached documents of the old hash are never reused.

As built (D163): the `ETag` is computed over the final serialized bytes plus the request language plus the catalogue
hash (`ImageEtag.OkOrNotModified(context, body, language + "\n" + hash)`); the signed image URLs in the body carry the
image window. Enriched raw operations called with a known hash answer the same way: the server strips
`If-None-Match` before the operation runs (its own 304 would skip the enrichment) and answers 304 itself from the
enriched `ETag`, with `Vary: Accept-Language, Snugshelf-Catalogue`; a changed language or catalogue gives 200 with the
new labels. Without the header the operation's own `ETag` rules apply.

## 8. Covered views

Each row: route, sections and blocks, data source operations, actions. "Store" marks fields the store policy changes.
Everything is filtered through `VisibleItemsFor` and the operation's own checks; a hidden library, item or user never
appears, not even as a count or a title (D148 (5)).

### 8.1 Root and navigation

| Route | Content | Sources | Actions |
|---|---|---|---|
| `root` | `navigation`: For you, Discover, Live TV, one entry per visible library (clip libraries left out, 8.2; for non-admins also libraries of a type not registered at this start, ADDONS.md 9.2), Watchlist, Favorites, Playlists, Search, Notifications (badge with unread count), then the foot: Settings, About, Administration (admin capability only); then the navigation entries of available addons (`addon:<addonId>:<key>` to `addon/<addonId>/<route>`, ADDONS.md 5.1; an entry whose call fails, is late or answers `null` is left out, an icon outside 6.5 is dropped) | `listLibraries`, `getOwnUser` (`sidebarOrder`), `listNotifications` (unread count) | `navigate` |

Entry keys are **server-known** from now on: `home`, `discover`, `livetv`, `library:<id>`, `watchlist`,
`favorites`, `playlists`, `search`, `notifications`, plus `addon:<addonId>:<key>` for addon entries. `User.SidebarOrder`
keeps the same format; the server orders root by it and appends entries missing from it in default order (amends
D150 (1): the server now interprets the keys; unknown keys stay stored and are ignored). The event `sidebar-order`
marks `root` stale; while a loaded addon contributes navigation entries the section is also stale on `addons-changed`
(D168 (5)). The sidebar order accepts keys up to 200 characters (D168 (10)). Clients without a sidebar (tvOS tab bar, iPhone) show the first entries as tabs and the rest
under "More", decided by the client from the order.

### 8.2 User views

| Route | Sections and blocks | Sources | Actions |
|---|---|---|---|
| `home` | sections in the order and with the switches of the user's home shelves (keys `featured`, `continue-watching`, `recommendations`, `recently-added`, `surprise`, `next-up`, `watchlist`, `soon-deleted`; D163): `hero` (`featured`), one `hubRow` per hub (`recently-added` once per library), recommendations as a `hubRow`, `surprise` as a compact section: the hint "A random title from your shelves" and the "Surprise me" button; hubs of keys the shelves do not know follow in server order | `getHome` (with `seed`), `listRecommendations`, `getOwnHomeShelves` | `navigate` to `item/{id}`, `engine` `video-player` on resume cards, `navigate` to `surprise?seed=<seed>` ("Surprise me") |
| `library/{id}` (tabs) | `tabs`: Start, Stoebern, Regal, Kollektionen, Genres (Stoebern per the rule of D169 (6), amending "only for movie and show libraries": the tab exists for every library with at least one `library` list of an active catalogue provider that is in the library's effective metadata provider list and whose library condition holds; the content kind filters only when the library type has one; ADDONS.md 1.1 and 9.2; `library/{id}/browse` without such a list redirects to `library/{id}/start`, for an addon type with a library view of its own to `library/{id}`; the switcher of such a type carries the tab after Start); the library type addon may add or replace tabs (ADDONS.md 5.2; as built, D168: an addon type's `AddLibraryView` answers `library/{id}` and its `AddLibraryTab` tabs answer `library/{id}/addon/<addonId>/<key>`, each starting with a `tabs` switcher, Start first). **Default (D176):** this tabbed shelf view is a core view and answers every registered type with a listed top-level kind that has no library view of its own, built in or addon (movies and shows come from `snugshelf.video`); library tabs of an addon follow its own tabs in the same switcher. It stays while the type's addon is disabled until the restart, only the addon's tabs drop out; a type not registered at this start, or whose own library view belongs to an unavailable addon, gets the core default `posterGrid` over `listItems` without sub-routes (ADDONS.md 9.2: libraries of an unregistered type only for admins). **Clip libraries are not browsable** (D163, decision 2026-12-16, as the WebUI; since D165 the rule is "a library type that registers kinds but none with the flag `listed`"): they hold Live TV filler only, so they have no root entry, `library/{id}` and every sub-route of one answer 404 `view.not_found`, and no view lists them (the home hubs and the carousel choice leave them out; the channel editor reaches clips through `listClips`) | `getLibrary` | `navigate` |
| `library/{id}/start` | as `home` limited to the library plus `unwatched` | `getHome?libraryId=` | as `home` |
| `library/{id}/browse` | (Store: quality state) one `hubRow` per `library` list of the Stoebern rule above (D169 (6)): the lists of the catalogue providers in the library's effective metadata provider list, in the order of that list, whose library condition holds (an absent setting counts as false; TMDB's anime lists need `Anime` = true, its other library lists `Anime` = false), filtered by content kind only when the library type has one; a "Group: List" title prefix only when one provider spans several groups; TMDB rows keep their section ids `<category>-<list>` and the legacy source URL, other rows `<provider>-<key>` over `discover?provider=&list=`; stale on `addons-changed` when an addon list is in it | `discover` | `navigate` to `discover/{kind}/{catalogueId}` |
| `library/{id}/shelf` | `filterBar`, `posterGrid` of every listed top-level kind of the type (D176) | `getItemFacets`, `listItems` (cursor), both with `kind=<k>` for a type with exactly one listed top-level kind, else with `topLevel=true` (also in `facetsUrl` and `next`); `listItemIds` for offline clients (has no `topLevel`) | `navigate`, filter changes `navigate` with `replace` |
| `library/{id}/collections` | `posterGrid` of collections (TMDB, shared, own; manual and smart) | `listLibraryCollections` | `navigate` to `collection/{id}`, `call` `createCollection` |
| `library/{id}/genres` | `hubRow` per genre with counts | `getItemFacets`, `listItems?genre=`, with `kind` or `topLevel` like the shelf | `navigate` |
| `collection/{id}` | `detailHeader`, `posterGrid` | `getCollection`, `listItems?collectionId=` | `call` `changeCollectionItems` (per card through `view.actions.removeFromCollection`, manual collections the caller may edit), `updateCollection`, `deleteCollection` (owner) |
| `item/{id}` | by kind, decided by the library type addon (ADDONS.md 5.2; the views of movie, show, season, episode and clip come from `snugshelf.video`, built from the host's item sections, D176); a kind without its own view (or whose addon is unavailable, D168 (5)) gets the core default, which decides by role only (D165): a play button with the engine of the kind's descriptor for a playable role (`standalone`, `series-entry`) with a version, a children list for a container role (`series`, `series-group`). Slot sections of available addons follow the sections `header`, `actions`, the children list and the end (ADDONS.md 5.1). Every kind's play button comes from `getPlayTarget` (Play, or Resume plus From start when `resume`; no button without a playable file), and `detailHeader` carries the target's `progress` (Feedback J). Movie: `detailHeader`, `actionBar`, `versionPicker`, `castRow`, extras `hubRow`, `reviewList`, similar titles `hubRow` (title "Steht gleich daneben" / "Similar titles", last, left out when empty or TMDB fails). Gallery, trailer and similar titles share 3 seconds per document; when the catalogue provider does not answer in time the page comes without them and a later request shows them (ADDONS.md 5.1). Show: `detailHeader` (with `caption` season and episode of the target), `actionBar` (play or resume the episode the server picks), `seasonPicker` (`selected` = `openSeasonId` of `getPlayTarget`: season of the last watched episode, else the target's season, else the first season that is not season 0), `episodeList`, `castRow`, `reviewList`. Season: `detailHeader` (caption episode of the target), `actionBar`, `episodeList`. Episode: `detailHeader`, `actionBar`, `versionPicker` | `getItem`, `getItemChildren`, `getPlayTarget`, `getItemExtras`, `listItemReviews`, `getShowPlaybackPrefs`, `getSimilarItems` | `engine` `video-player`, `toggle` watched/favorite (`setItemState`), watchlist (`addWish`/`removeWish` or `setItemState`), `call` `keepItem`/`unkeepItem`, `present` `item/{id}/recommend`, `engine` `trailer-embed` |
| `item/{id}/recommend` (sheet) | `form`: recipients (`multiSelect`), note | `listRecommendationRecipients` | `submit` `sendRecommendation` |
| `item/{id}/review` (sheet) | `form`: rating, text | `listItemReviews` (own) | `submit` `saveOwnItemReview`, `call` `deleteOwnItemReview` |
| `discover` | (Store: quality state) `searchField`, `hubRow` per list. As built (D169 (6)): every `discover` list of every active catalogue provider (`listDiscoverLists`), library conditions do not apply here; grouped per provider (load order, first-party addons first), a `provider-<id>` headline section per group only with more than one provider; `addons-changed` in `staleOn` when an addon list is in the document (every list since D179, TMDB's included); absent without an active catalogue provider (no root entry; the route and `discover/{kind}/{catalogueId}` answer 404 `view.not_found`, ADDONS.md 9.2) | `discover` (legacy `category`/`list`/`kind` for TMDB rows, `provider`/`list` otherwise) | `navigate` |
| `discover/{kind}/{catalogueId}` | `detailHeader`, `actionBar` (request, watchlist, trailer; the request action only for titles with `requestable`, D169 (5), D170: a title an active request backend serves by its catalogue provider and content kind, none without an active backend; the request sheet shows the forbidden state otherwise), seasons with availability (Store: quality state), `castRow` | `discoverTitle`, `discoverTitleDetails`, `requestOptions` | `present` `discover/{kind}/{catalogueId}/request`, `toggle` watchlist (`addWish`/`removeWish`), `call` `cancelRequest` per own pending or failed request of the title (withdraw, confirm, then refresh) |
| `discover/{kind}/{catalogueId}/request` (sheet) | `requestForm` (advanced fields: request target, quality profile, root folder, tags, only for an admin with `CanRequestAdvanced` in a client with the admin capability, D163 decision 2026-12-16; never under store policy `apple`) | `requestOptions` | `submit` `createRequest` |
| `requests` | `list` of `requestCard` (Store: `RequestView` fields), own requests only, never `scope=all` | `listRequests` | `call` `cancelRequest` through `view.actions.cancel` (confirm, then refresh) |
| `surprise` (and `surprise?libraryId=`, D163) | no sections: a document with `redirect: item/<id>` of the pick, or an `emptyState` when nothing fits; the closed action set cannot navigate to a call result, so "Surprise me" navigates here | `getSurprise` | none |
| `search` | `searchField`, result sections per kind (movies, shows, episodes, people, collections), then the `search.results` sections of available addons (ADDONS.md 5.1) | `search` | `navigate` |
| `notifications` | (Store: quality state of recommended titles) `list` of `notificationItem` (text `labels.text`), recommendations with note (title `labels.title`), "mark all read" | `listNotifications`, `listRecommendations` | `call` `markNotificationRead`, `deleteNotification`, `dismissRecommendation`, `reportRecommendation`, `blockUser` through `view.actions`, `markAllNotificationsRead`, `navigate` |
| `person/{id}` | (Store: quality state of other titles) `personHeader`, titles in libraries `posterGrid`, other titles `hubRow` | `getPerson`, `getPersonTitles` | `navigate` |
| `playlists` | `list` of playlists | `listPlaylists` | `navigate`, `call` `createPlaylist` |
| `playlist/{id}` | `actionBar` (play all, shuffle), `sortableList` of `playlistRow` | `getPlaylist` | `engine` `video-player` with `queue`, `call` `reorderPlaylist` and `removePlaylistEntry` through `view.actions`, `renamePlaylist`, `deletePlaylist` |
| `watchlist` | (Store: quality state of wishes) `posterGrid` (library titles and Discover wishes) | `listItems?watchlist=true`, `listWishes` | `navigate` |
| `favorites` | `posterGrid` | `listItems?favorite=true` | `navigate` |
| `keeps` | `list` of own keep marks with expiry | `listMyKeeps` | `call` `unkeepItem` through `view.actions.unkeep` |
| `history` | `list` of `historyRow` | `getMyHistory` | `navigate` |
| `settings/sections` | `sortableList` of the user's home shelves (Faecher; a settings page since D154 (1), no root entry) with on/off and move up/down | `getOwnHomeShelves` (`GET /users/me/home-shelves`, D163) | `call` `setOwnHomeShelves` (`PUT /users/me/home-shelves`, the whole list) |
| `livetv` | `channelTile` grid, "now" per channel | `listChannels`, `getChannelNow` | `engine` `live-player` |
| `livetv/guide` | `guideGrid` | `getGuide` | `engine` `live-player` |
| `livetv/channels` | the channels of `listChannels` (`labels.title` = number and name); "Edit" and "Delete" only on channels the caller may edit (owners, admins); the new channel form for `User.CanCreateChannels`; 404 for a user who may do neither | `listChannels`, `getLiveTvOptions` | `navigate` to `view.route` (the editor, which links the schedule), `call` `deleteChannel` through `view.actions.delete`, `submit` `createChannel` |
| `livetv/channels/{id}` (form) | channel editor form (name, number, description, audience, playback, profiles, time zone, languages, logo placement; a new logo is uploaded in the WebUI); 404 for a user who may not edit the channel | `getChannel`, `getLiveTvOptions`, `listLiveTvEditorUsers` | `submit` `updateChannel`, `call` `resetChannel`, `deleteChannelLogo`, `navigate` to the schedule |
| `livetv/channels/{id}/schedule` (form) | schedule blocks editor (`sortableList` of blocks with `form` per block) | `getChannelSchedule` | `submit` `replaceChannelSchedule` |
| `library/{id}` of a YouTube library (answered by the addon `snugshelf.youtube`, ADDONS.md 5.2, D178; without the addon the plain core grid for admins), live from the caller's linked account (D164) | without an active link one `emptyState`: a `handoff` to the WebUI page `/account/youtube` to link or relink, or the admin hint without an OAuth client; with a link: subscriptions `hubRow` (each with its bell toggle, opens `channel/{channelId}`), new videos `posterGrid`, own playlists `hubRow` (each opens `playlist/{playlistId}`); a quota stop or an unreachable YouTube shows its text as the empty state of each list; all lists share 4 seconds, a list without an answer in time says so | `getYouTubeLibrary`, `listYouTubeSubscriptions`, `listYouTubeVideos`, `listYouTubePlaylists` | `engine` `youtube-embed` with `from` = `feed` (or a `handoff` to the video's page, bound to `view.webUrl`), `toggle` bell per channel (`setYouTubeChannelBell` through `view.actions.bellOn`/`bellOff`, icon `bell-ring`), `toggle` watched per video (`setYouTubeVideoState` through `view.actions.watched`/`unwatched`, D163), `navigate` to `view.route` |
| `addon/snugshelf.youtube/library/{libraryId}/videos` (D178; `library/{id}/videos` before) | the new videos from the cursor `before` | `listYouTubeVideos` | as above |
| `addon/snugshelf.youtube/library/{libraryId}/channel/{channelId}` (D178) | uploads of a subscribed channel `posterGrid`, paged by `page`; 404 for a channel the caller is not subscribed to | `listYouTubeChannelUploads` | `engine` `youtube-embed` with `from` = `channel:<channelId>`, watched toggle |
| `addon/snugshelf.youtube/library/{libraryId}/playlist/{playlistId}` (D178) | entries of an own playlist as a `list` in playlist order; 404 for a playlist the account does not own | `getYouTubePlaylist` | `engine` `youtube-embed` with `from` = `playlist:<playlistId>`, watched toggle |
| `library/{id}` of a feed library (core feed view, contract 1.6.0, D171): a library whose type has no items and no library view of its own, is available and is served by a feed source registered at this start (available or not, so entries stay readable while its addon is off) | the caller's follows `hubRow`, new entries `posterGrid` (newest first, unavailable entries left out) with a watched toggle, each card navigating to `feed-entry/{entryId}`; one `emptyState` without follows; no sub-routes; every section stale on `addons-changed`. Following and unfollowing are API only in 1.6.0 (`followFeed`, `unfollowFeed`; a view form is in the backlog) | `listFeedFollows`, `listFeedEntries` | `navigate` to `view.route`, `toggle` watched (`setFeedEntryState` through `view.actions.watched`/`unwatched`) |
| `feed-entry/{entryId}` (D171) | one feed entry: `detailHeader` (title, source, thumbnail, published), the watched toggle and a Play action; the play target is asked once while the page builds; without one (gone, addon not available, failed call) the page shows the entry with an explanatory `emptyState` instead of the action; 404 unless the caller follows the entry's source in a library the caller sees | `getViewSection` (no public single-entry operation), `getFeedEntryPlayTarget` | `engine` with the engine and parameters the source returned (a top-level `$bind` object or a repeated parameter name counts as no play target), `toggle` watched |
| `link` | `qrSignIn`: enter a device code, approve or deny | none | `submit` `lookupDeviceCode`, `approveDeviceCode`, `denyDeviceCode` |
| `about` | server name and logo, version, source code offer (AGPL-3.0 section 13: a link to the source of the running version), third-party licenses | `getSystemInfo`, `getThirdPartyLicenses`, `getAppearance` | `openUrl` (or `handoff`) to the source |

**User-generated content (guideline 1.2).** `reviewList` entries and recommendation notes carry two actions on every
foreign entry: **report** (new operation in the M8 server task: creates an admin notice with the content and the
reporter, rate limited) and **block user** (new operation: hides that user's reviews and recommendations for the
blocker everywhere, listed and undone in settings). Both are core functions for every client. Settings show a contact
line (the admin contact set in server settings).

| Operation | Rule (as built, D163) |
|---|---|
| `POST /reviews/{id}/report` (`reportItemReview`), `POST /recommendations/{id}/report` (`reportRecommendation`) | only an entry the caller sees and does not own (own: 400 `social.report_own`, unseen: 404); raises the admin notice `content.reported` (scope `review:<id>` or `recommendation:<id>`, reporter's name and id, content cut to 500 characters; a repeated report counts the same notice up; the notice keeps the text when the entry is deleted later); 204; rate-limit policy `report` (10 per user and hour) |
| `PUT /users/me/blocks/{userId}` (`blockUser`), `DELETE /users/me/blocks/{userId}` (`unblockUser`), `GET /users/me/blocks` (`listOwnBlocks`) | block idempotent 204, self 400 `social.block_self`, unknown or invisible user 404 `social.block_unknown_user`; unblock 204; the list carries user id, display name, avatar URL and `createdAt` (image `ETag`); event `user-blocks` to the own user only |
| `GET /server/contact` (`getServerContact`) | any signed-in user: `{ contact }` (the admin contact, `null` when unset); admins edit it as `adminContact` in the server settings |

Hiding is per blocker: the blocked user's reviews (and their share of review counts and averages), recommendations and
recommendation notifications (also those created before the block, with the unread count) are absent for the blocker
in `listItemReviews`, `listRecommendations`, `listNotifications`, home and every view. A blocked user can still send a
recommendation: it is stored but creates no notification for the blocker and stays hidden until an unblock, which
shows old entries again unless they were dismissed. Views put the report and block actions on foreign entries only,
through `view.actions` (4.4), each with a confirm and then a refresh; sections with reviews or recommendations carry
`staleOn` `user-blocks`.

### 8.3 Settings views (own settings)

| Route | Sections | Sources | Actions |
|---|---|---|---|
| `settings` | `tabs`: account, sections (Faecher), playback, languages, notifications, appearance, home, sidebar, devices, API keys, self-import (only while an available source offers it, D181), blocked users, data export, then the settings tabs of available addons (YouTube since D178; key `addon:<addonId>:<key>`, route `addon/<addonId>/settings/<key>`, labelled with the tab document's title, D168); entries to `keeps` and `history`; the contact line (left out when no contact is set) | `getOwnUser`, `getServerContact` | `navigate` |
| `settings/account` | name (read-only, D163 decision 2026-12-16: no operation changes the own name), avatar, password, sign out everywhere | `getOwnUser` | `call` `deleteOwnAvatar`, `logoutAll`; a new picture (an upload) opens the WebUI account page (`openUrl`, a `handoff` without a web engine); "change password" is a `handoff` to the WebUI account page for every catalogue (D163: `changeOwnPassword` answers new tokens a generic client cannot adopt) |
| `settings/languages` (D163) | own language (`de`, `en` or the server default) and the theme music language option | `getOwnUser` | `submit` `setOwnLanguage`, `setOwnThemeLanguage` |
| `settings/playback` | track and quality preferences (D133), autoplay | `getOwnUser`, `listPlaybackLanguages` | `submit` `updateOwnUser` |
| `settings/notifications` | switch per notification kind (addon kinds of available addons included; label from the answer's `switches`, an addon kind from its `notificationKinds.<name>` translation, else the kind, D168) | `getOwnNotificationPrefs` | `submit` `setOwnNotificationPrefs` |
| `settings/appearance` | ambient backdrop (own) | `getOwnUser`, `getPresentationSettings` | `submit` `updateOwnUser` |
| `settings/home` | carousel mode and libraries (D152) | `getOwnUser` | `submit` `setOwnHomeCarousel` |
| `settings/sidebar` | `sortableList` of the root entries, move up/down per entry | `getOwnUser` (`sidebarOrder`), `listLibraries` | `call` `setOwnSidebarOrder` (the whole new order) |
| `settings/devices` | own devices (`labels.subtitle`: platform, this device, last use or revocation), the way to `link` | `listOwnDevices` | `call` `revokeOwnDevice` through `view.actions.revoke` (confirm, then refresh) |
| `settings/api-keys` | own API keys (`labels.subtitle`: state and last use) | `listApiKeys` | `call` `deleteApiKey` through `view.actions.delete` (confirm, then refresh); "Create API key" opens the WebUI devices page (`openUrl`, a `handoff` without a web engine), because only the answer of `createApiKey` shows the key |
| `settings/self-import` | Plex self-import (D155 (h)); while the type `plex` is not available the tab is absent and the route opened directly shows only a text (D181) | `createSelfImportPin`, `checkSelfImportPin`, `listSelfImportServers` | `openUrl` to the PIN page (or `handoff` to the WebUI page), `call` |
| `addon/snugshelf.youtube/settings/youtube` (D164; settings tab of the addon since D178, `settings/youtube` before) | the caller's YouTube account link: state (with the channel title), the reason of `needs-relink`; without an OAuth client the admin hint | `getYouTubeAccount` | link and relink are a `handoff` to the WebUI page `/account/youtube` (the Google consent needs a browser), `call` `unlinkYouTubeAccount` (destructive confirm, then refresh), `openUrl` to the Google permissions page |
| `settings/blocked` | a hint, the blocked users, `staleOn` `user-blocks` | `listOwnBlocks` | `call` `unblockUser` through `view.actions.unblock` |
| `settings/export` | data export | none | `handoff` to the WebUI account page (D163: the export is an authenticated download, a view never puts a token into a URL) |

**Admin views** (`admin/*`: users, libraries, integrations, import, cleanup, Live TV administration, jobs, notices,
server settings, addons and addon settings forms) use the same format and are served only to clients with the admin
capability and only to admins. The Apple app never reports the capability (D158 (5)). Their routes are defined in the
WebUI rebuild plan; addon settings forms are defined in ADDONS.md section 5.4.

### 8.4 Examples

The JSON examples below are copied verbatim into `tests/Snugshelf.IntegrationTests/Views/Engine/views-8.4-examples.json`
(all six, validated against the exported document schema) and, for Home, Library Regal tab, Movie detail and
Requests, into `tests/Snugshelf.Addons.Abstractions.Tests/Views/ViewExamples.cs` (model round trips); no .NET test
reads `docs/`. A change to an example changes those copies in the same commit.

**Home** (store policy none, abbreviated item fields):

```json
{
  "format": 1, "route": "home", "title": "Fuer dich", "lang": "de", "kind": "page", "redirect": null,
  "appearance": { "accent": "#c46a2b", "backdrop": null },
  "toolbar": [ { "type": "button", "v": 1, "props": { "icon": "search", "label": "Suche" }, "action": { "type": "navigate", "route": "search" } } ],
  "sections": [
    { "id": "featured", "title": null,
      "block": { "type": "hero", "v": 1, "props": { "mode": "random" },
                 "item": { "type": "itemCard", "v": 1, "props": { "style": "backdrop" }, "action": { "type": "navigate", "route": { "$bind": "view.route" } } } },
      "data": { "model": "ItemCard", "items": [ { "id": "0193a1", "view": { "route": "item/0193a1" }, "title": "Arrival", "year": 2016, "kind": "movie",
                "poster": { "url": "/api/v1/images/0193f0?st=..." }, "userState": { "watched": false },
                "labels": { "subtitle": "2016 - 1 Std. 56 Min.", "availability": "Verfuegbar" } } ],
                "source": { "operation": "getHome", "url": "/api/v1/home?seed=48213", "next": null, "etag": "\"h1\"" } },
      "staleOn": ["item", "home-carousel"] },
    { "id": "continue-watching", "title": "Weiterschauen", "a11y": { "heading": 2 },
      "block": { "type": "hubRow", "v": 1, "props": { "style": "landscape" },
                 "item": { "type": "itemCard", "v": 1, "props": { "progress": { "$bind": "view.progress" } },
                           "action": { "type": "engine", "engine": "video-player", "params": { "itemId": { "$bind": "id" }, "resume": true } } } },
      "data": { "model": "ItemCard", "items": [ { "id": "0193b2", "title": "Episode 4", "showTitle": "Severance", "view": { "route": "item/0193b2", "progress": 0.42 },
                "labels": { "subtitle": "S2 E4 - noch 31 Min." } } ],
                "source": { "operation": "getHome", "url": "/api/v1/home?seed=48213", "next": null, "etag": "\"h1\"" } },
      "staleOn": ["item-state", "progress"] }
  ]
}
```

**Library Regal tab:**

```json
{
  "format": 1, "route": "library/0193c3/shelf", "title": "Filme", "lang": "de", "kind": "tabs", "redirect": null,
  "appearance": { "accent": "#c46a2b", "backdrop": null }, "toolbar": [],
  "sections": [
    { "id": "tabs", "block": { "type": "tabs", "v": 1, "props": { "selected": "shelf", "tabs": [
        { "key": "start", "label": "Start", "route": "library/0193c3/start" },
        { "key": "browse", "label": "Stoebern", "route": "library/0193c3/browse" },
        { "key": "shelf", "label": "Regal", "route": "library/0193c3/shelf" },
        { "key": "collections", "label": "Kollektionen", "route": "library/0193c3/collections" },
        { "key": "genres", "label": "Genres", "route": "library/0193c3/genres" } ] } } },
    { "id": "filters",
      "block": { "type": "filterBar", "v": 1, "props": { "sort": "title", "sortOptions": [ { "value": "title", "label": "Titel" }, { "value": "addedAt", "label": "Hinzugefuegt" } ],
                 "facetsUrl": "/api/v1/items/facets?libraryId=0193c3&kind=movie" } } },
    { "id": "grid",
      "block": { "type": "posterGrid", "v": 1, "props": { "letterIndex": true },
                 "item": { "type": "itemCard", "v": 1, "props": { "watched": { "$bind": "userState.watched" } }, "action": { "type": "navigate", "route": { "$bind": "view.route" } } } },
      "data": { "model": "ItemCard", "items": [ { "id": "0193a1", "view": { "route": "item/0193a1" }, "title": "Arrival", "labels": { "subtitle": "2016" } } ],
                "source": { "operation": "listItems", "url": "/api/v1/items?libraryId=0193c3&kind=movie&sort=title", "next": "/api/v1/items?libraryId=0193c3&kind=movie&sort=title&cursor=eyJ0IjoiQiJ9", "etag": "\"g1\"" } },
      "staleOn": ["library-changed:0193c3", "item-state"] }
  ]
}
```

**Movie detail:**

```json
{
  "format": 1, "route": "item/0193a1", "title": "Arrival", "lang": "de", "kind": "page", "redirect": null,
  "appearance": { "accent": "#c46a2b", "backdrop": { "url": "/api/v1/images/0193f1?st=..." } }, "toolbar": [],
  "sections": [
    { "id": "header", "block": { "type": "detailHeader", "v": 1, "props": {
        "title": { "$bind": "title" }, "meta": { "$bind": "labels.meta" }, "overview": { "$bind": "summary" }, "poster": { "$bind": "view.poster" } } },
      "data": { "model": "ItemView", "item": { "id": "0193a1", "title": "Arrival", "summary": "...", "view": { "poster": "/api/v1/images/0193f0?st=..." },
                "labels": { "meta": "2016 - 1 Std. 56 Min. - FSK 12" } },
                "source": { "operation": "getItem", "url": "/api/v1/items/0193a1", "next": null, "etag": "\"d1\"" } },
      "staleOn": ["item:0193a1"] },
    { "id": "actions", "block": { "type": "actionBar", "v": 1, "children": [
        { "type": "button", "v": 1, "props": { "label": "Abspielen", "icon": "play", "style": "primary" },
          "action": { "type": "engine", "engine": "video-player", "params": { "itemId": "0193a1", "resume": false } } },
        { "type": "button", "v": 1, "props": { "label": "Gesehen", "icon": "check" },
          "action": { "type": "toggle", "bind": "userState.watched",
                      "on": { "type": "call", "operation": "setItemState", "method": "PUT", "url": "/api/v1/items/0193a1/state", "body": { "watched": true } },
                      "off": { "type": "call", "operation": "setItemState", "method": "PUT", "url": "/api/v1/items/0193a1/state", "body": { "watched": false } } } },
        { "type": "button", "v": 1, "props": { "label": "Trailer", "icon": "play" },
          "action": { "type": "engine", "engine": "trailer-embed", "params": { "videoKey": "tFMo3UJ4B4g", "site": "youtube" } } } ] },
      "staleOn": ["item-state:0193a1"] },
    { "id": "cast", "title": "Besetzung", "block": { "type": "castRow", "v": 1 },
      "data": { "model": "ItemCreditView", "items": [ { "personId": "0193p1", "name": "Amy Adams", "role": "Louise Banks", "view": { "route": "person/0193p1" } } ],
                "source": { "operation": "getItem", "url": "/api/v1/items/0193a1", "next": null, "etag": "\"d1\"" } } }
  ]
}
```

**A view of a third-party library type** (an audiobook addon `org.example.audiobooks`, contract in ADDONS.md; the
book uses only catalogue blocks and the reserved `audio-player` engine):

```json
{
  "format": 1, "route": "item/0194b7", "title": "Der Report der Magd", "lang": "de", "kind": "page", "redirect": null,
  "appearance": { "accent": "#c46a2b", "backdrop": null }, "toolbar": [],
  "sections": [
    { "id": "header", "block": { "type": "detailHeader", "v": 1, "props": { "title": { "$bind": "title" }, "meta": { "$bind": "labels.meta" }, "poster": { "$bind": "view.poster" } } },
      "data": { "model": "ItemView", "item": { "id": "0194b7", "title": "Der Report der Magd", "view": { "poster": "/api/v1/images/0194c0?st=..." },
                "labels": { "meta": "Margaret Atwood - gelesen von Eva Mattes - 11 Std. 2 Min." } },
                "source": { "operation": "getItem", "url": "/api/v1/items/0194b7", "next": null, "etag": "\"b1\"" } } },
    { "id": "actions", "block": { "type": "actionBar", "v": 1, "children": [
        { "type": "button", "v": 1, "props": { "label": "Weiterhoeren", "icon": "resume", "style": "primary" },
          "action": { "type": "engine", "engine": "audio-player", "params": { "itemId": "0194b7", "resume": true } } } ] } },
    { "id": "chapters", "title": "Kapitel", "block": { "type": "list", "v": 1,
        "item": { "type": "stack", "v": 1, "props": { "axis": "horizontal" }, "children": [
          { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } },
          { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.duration" }, "style": "secondary" } } ] } },
      "data": { "model": "ItemCard", "items": [ { "id": "0194b8", "title": "Kapitel 1", "labels": { "duration": "24 Min." } } ],
                "source": { "operation": "getItemChildren", "url": "/api/v1/items/0194b7/children", "next": null, "etag": "\"b2\"" } } }
  ]
}
```

**The same view for a client that lacks `detailHeader` v1 and the `audio-player` engine** (an older app): the server
replaced `detailHeader` by its fallback chain (`stack` of `image` and `text`) and removed the play button, because an
audiobook has no web URL for a hand-off; the section without children is dropped:

```json
{
  "format": 1, "route": "item/0194b7", "title": "Der Report der Magd", "lang": "de", "kind": "page", "redirect": null,
  "appearance": { "accent": "#c46a2b", "backdrop": null }, "toolbar": [],
  "sections": [
    { "id": "header", "block": { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
        { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "2:3" }, "a11y": { "decorative": true } },
        { "type": "text", "v": 1, "props": { "text": { "$bind": "title" }, "style": "title" } },
        { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.meta" }, "style": "secondary" } } ] },
      "data": { "model": "ItemView", "item": { "id": "0194b7", "title": "Der Report der Magd", "view": { "poster": "/api/v1/images/0194c0?st=..." },
                "labels": { "meta": "Margaret Atwood - gelesen von Eva Mattes - 11 Std. 2 Min." } },
                "source": { "operation": "getItem", "url": "/api/v1/items/0194b7", "next": null, "etag": "\"b1\"" } } },
    { "id": "chapters", "title": "Kapitel", "block": { "type": "list", "v": 1,
        "item": { "type": "stack", "v": 1, "props": { "axis": "horizontal" }, "children": [
          { "type": "text", "v": 1, "props": { "text": { "$bind": "title" } } },
          { "type": "text", "v": 1, "props": { "text": { "$bind": "labels.duration" }, "style": "secondary" } } ] } },
      "data": { "model": "ItemCard", "items": [ { "id": "0194b8", "title": "Kapitel 1", "labels": { "duration": "24 Min." } } ],
                "source": { "operation": "getItemChildren", "url": "/api/v1/items/0194b7/children", "next": null, "etag": "\"b2\"" } } }
  ]
}
```

**Requests under store policy `apple`** (as built, D163: each entry is a `stack` of the `requestCard` and the
"withdraw" button bound to `view.actions.cancel`. The first request is `downloading` at 40 % on the server and was sent
to a 4K target; the client sees neither, and as a sent request it cannot be withdrawn, so its button is not offered
(4.3). The second is still pending and carries its `cancel` URL):

```json
{
  "format": 1, "route": "requests", "title": "Meine Anfragen", "lang": "de", "kind": "page", "redirect": null,
  "appearance": { "accent": "#c46a2b", "backdrop": null }, "toolbar": [],
  "sections": [
    { "id": "mine", "block": { "type": "list", "v": 1, "item": { "type": "stack", "v": 1, "props": { "axis": "vertical" }, "children": [
        { "type": "requestCard", "v": 1, "props": {
            "title": { "$bind": "title" }, "status": { "$bind": "labels.status" }, "quality": { "$bind": "labels.quality" }, "poster": { "$bind": "view.poster" } },
          "action": { "type": "navigate", "route": { "$bind": "view.route" } } },
        { "type": "button", "v": 1, "props": { "label": "Anfrage zurueckziehen", "style": "destructive" },
          "action": { "type": "call", "operation": "cancelRequest", "method": "DELETE", "url": { "$bind": "view.actions.cancel.url" },
                      "then": { "type": "refresh", "sections": ["mine"] },
                      "confirm": { "title": "Anfrage zurueckziehen", "message": "Diese Anfrage zurueckziehen?", "confirmLabel": "Ja, zurueckziehen", "destructive": true } } } ] } },
      "data": { "model": "RequestView", "items": [
          { "id": "0195d1", "kind": "movie", "catalogueId": "tmdb:693134", "title": "Dune: Part Two", "year": 2024, "is4K": true, "status": "sent",
            "targetId": null, "targetName": null, "targetFallback": false, "qualityProfileId": null, "rootFolderPath": null, "tags": null,
            "failureCode": null, "progress": null,
            "view": { "route": "discover/movie/tmdb:693134" },
            "labels": { "status": "Angefragt", "quality": "4K" } },
          { "id": "0195d2", "kind": "movie", "catalogueId": "tmdb:945961", "title": "Alien: Romulus", "year": 2024, "is4K": false, "status": "pending",
            "targetId": null, "targetName": null, "targetFallback": false, "qualityProfileId": null, "rootFolderPath": null, "tags": null,
            "failureCode": null, "progress": null,
            "view": { "route": "discover/movie/tmdb:945961", "actions": { "cancel": { "url": "/api/v1/requests/0195d2" } } },
            "labels": { "status": "Angefragt", "quality": "Standard" } } ],
          "source": { "operation": "listRequests", "url": "/api/v1/requests?page=1", "next": null, "etag": "\"r1\"" } },
      "staleOn": ["request-changed"] }
  ]
}
```

## 9. Localization

### 9.1 Language

The server resolves one language per request: the user's language setting (`User.Locale`, `de`, `en` or unset, D162), else the first supported language of
`Accept-Language`, else the server's default language (DE and EN today). Documents carry `lang`. All texts in
documents (titles, labels, button texts, help, empty states, accessible names, problem `detail`) come in that
language. Wording follows [sprache.md](../sprache.md); addon texts follow it too and come from the addon's
translations (ADDONS.md section 5.5), with the addon's English text as the fallback. A catalogue's
`capabilities.languages` does not influence the request language (it names the languages of the client's native
engines). As built (D163): `IRequestLanguage` in `src/Snugshelf.Server/Localization/` resolves it once per request;
the server default is the `effectiveLanguage` that `GET /users/me` reports for a user without a language (D162).
Server texts are ICU MessageFormat strings in `Localization/Texts/<lang>/<area>.json` (flat keys, one file per area, a
key in two files of one language is an error), formatted through the NuGet package `MessageFormat` 8.0.0
(CLDR plural rules); a key a language lacks falls back to the English text.

### 9.2 Labels for typed values

Every model in a document, and every model of a raw operation called with a catalogue hash, carries the additive
`labels` object (and `view`, section 4.4) with ready texts for its typed values: `subtitle`, `meta`, `runtime`, `availability`, `status`,
`quality`, `ageRating`, `airDate`, `deleteAt` ("wird am 3. Januar geloescht"), `duration`, relative times. Typed
values stay for logic and sorting. Numbers, dates and plurals are formatted on the server with the .NET culture of
the language and ICU plural rules; the library for the plural rules is the NuGet package `MessageFormat` 8.0.0 (MIT,
approved 2026-12-16, D163). Without a catalogue hash raw operations carry neither `labels` nor `view` (unchanged answers).

Labels per enriched model (as built, D163; separator: a middle dot between spaces, like the WebUI; written as `-` below; empty labels are left out):

| Model | `labels` |
|---|---|
| `ItemCard` | `subtitle` by role, never by kind name (D165): `series-entry` `S2 E4 - remaining` (episode), `standalone` with a content kind `year - remaining or runtime` (movie), `series` `year` (show), `standalone` `filler-capable` `remaining or duration` (clip), `runtime`, `duration`, `remaining`, `deleteAt` |
| `ItemView` | `subtitle` (episode code), `meta` (year - runtime - age rating), `runtime`, `remaining`, `ageRating`, `airDate`, `deleteAt` |
| `DiscoverEntry`, `DiscoverTitleView`, `DiscoverSeasonView`, `DiscoverDetailsView` | `subtitle`, `availability`; titles and details also `meta`, details `runtime` and `ageRating`, seasons `airDate` |
| `RequestView` | `status` (D147 text, store policy applied), `quality` |
| `PersonHit`, `PlaylistSummary`, `PlaylistView`, `CollectionView` | `subtitle` (a count with its plural) |
| `NotificationView` | `text` (the localized notification line per kind), `relative`; since D168 the raw `listNotifications` also carries an additive `text` (the same line in the request language, also without a catalogue hash), addon kinds from their `IAddonNotificationDetails` |
| `RecommendationView` | `title` (title of the library item, else of the Discover title), `text` ("<sender> recommends <title>"), `relative` |
| `ItemReviewView`, `HistoryEntry` | `relative` |
| `KeepMarkView` | `expiresAt` (relative) |
| `ChannelSummary`, `ChannelView` | `ageRating` |
| `NowView` | `remaining` |
| `ProgramView` | `duration`, `time` (start and end in the server time zone) |
| `YouTubeVideoView` | `subtitle` (channel - relative), `relative` |
| `FeedEntryView` | `subtitle` (source title - relative), `relative` (published) |

### 9.3 Errors

A problem response keeps `code` for logic and carries a server-localized `detail` in the request language; clients of
described views show `detail` as is. This amends ARCHITECTURE section 7 "Errors" ("The apps localize via the code"):
native engines may still map core codes to their own texts. Addon codes start with the addon id
(`org.example.audiobooks.chapter_missing`).

As built (D173, extending D163 and D168): every core problem code, the framework and middleware codes included, has
a server-localized `detail`. `title` stays the English developer text and is never for display; `code` is for logic.
`src/Snugshelf.Server/Http/LocalizedProblemDetails.cs` wraps the host's problem customization and fills `detail` in
this order:

1. An addon code (its prefix is the id of a registered addon, in any state) keeps the addon's own `detail`; without
   one it gets the addon's `problems.<code>` translation in the request language, else `en`; without a translation
   `detail` stays absent (ADDONS.md 5.5).
2. The problem site's text: a site key `problems.<code>.<variant>` with ICU arguments, used where the site says more
   than the default (a limit, an allowed value, a name the user typed).
3. The default text `problems.<code>`.
4. For the status fallback `http.<status>` (a framework problem without a code of its own) the generic `problems.http`
   with `{status}`.
5. A core code without any text throws `InvalidOperationException` outside production and answers `problems.http` in
   production; it never falls back to `title`.

A core `detail` a site set is always replaced. Keys: `problems.<code>` and `problems.<code>.<variant>` (lower snake
case, a complete literal at the site), in `Localization/Texts/<lang>/problems*.json`, one file per owner area; a
language without the key uses the English text. Arguments are user-helpful values only (names and titles, limits,
allowed values, counts, `Retry-After` seconds), never internal ids, exception messages or external service answers;
server paths appear only in admin texts. The language is the request language of 9.1; when reading it fails or is
cancelled the server uses `Accept-Language`, then `en`, and problems written by middleware (rate limit, shutdown,
admin networks, IPTV key, media session) read `Accept-Language` only. A problem about an addon names it in the
extension `addonId` (for example 500 `server.internal_error` of an addon endpoint or document, 409 `addon.failed`,
409 `addon.store_limit`, 404 `addon.not_found`), and 400 `feed.input_invalid` passes the source's addon-prefixed code
in the extension `addonCode`; neither is ever part of `detail`. Field errors of form targets: section 4.5. OpenAPI
documents `code`, `errors`, `addonId` and `addonCode` on `ProblemDetails`.

### 9.4 WebUI after its rebuild

The rebuilt WebUI draws documents like any client and reports `platform: web`, `input: ["pointer", "touch",
"focus"]`, `webEngine: true`, `admin: true` (admins only see admin views because of their role), `storePolicy: null`.
Its locale files then only hold texts of its native parts (sign-in, player, engine chrome); everything else comes from
the server. Until the rebuild the current WebUI stays as it is.

## 10. Security and limits

- View and section endpoints check the session like every operation; documents are built with the user's viewer
  (`ItemService.ViewerAsync`, `VisibleItemsFor`) and never contain data the sources would not return to that user.
- No document contains a credential, a session token outside signed media URLs, or an admin-only field for a non-admin.
- Size limits of section 4.1; the server cuts inline pages, never sections. View requests count against the `api`
  rate limit like any call; a client loads one document per navigation and refreshes sections, so a view costs one
  request plus one per scrolled page.
- Routes are validated against the route table of the server and of enabled addons; an unknown or malformed route is
  404 `view.not_found`.
- Every URL in a document is checked at runtime against the operations of the running host (section 3, "As built");
  hand-off URLs to WebUI pages are absolute, built from the request origin and path base like the device-code
  verification URL.
- Third-party addon views are drawn by the app as data (principle 1). The app's publisher remains responsible for
  what it shows (guideline 4.7); the store policy and the user-content actions (8.2) apply to addon content the same
  way, and an addon cannot switch them off.

### 10.1 App Store

- **Guideline 2.5.2** (no downloaded code that introduces or changes features): view documents are data drawn with
  blocks and engines compiled into the reviewed app (principle 1); no script, expression, template or web content is
  ever delivered, and a new block or engine ships only with an app update.
- **Guideline 4.7:** the app's publisher is responsible for third-party addon views the app draws; store policy and
  the user-content actions apply to addon content and an addon cannot switch them off (section 10).
- **Guideline 5.2.3** (D147): store policy `apple` (section 6.4).
- **Guideline 1.2** (user-generated content): report and block on reviews and recommendation notes, a contact line in
  settings (section 8.2).

## 11. Required tests (for the M8 plans)

- Resolver table: every semantic block missing -> its fallback chain, every engine missing -> hand-off or removal,
  `webEngine: false`, unknown icon, store policy `apple` on every request field and on raw `listRequests`/`getRequest`
  with and without the header.
- Admin capability: a non-admin with `admin: true` gets no admin views or sections; an admin with `admin: false` gets
  user requests only.
- Visibility: a hidden library appears in no root entry, section, count or title; an item of a library the user lost
  access to answers 404.
- ETag: language, catalogue hash and image window each change the `ETag`; 304 otherwise.
- Catalogue: registration idempotent, refusal without primitives, 409 after a restore that lacks the hash, housekeeping
  after 180 days.
- Format: a client with only an expired major gets 406 with `minClientVersion`.
- Every covered view: a host-level test per route that the document resolves for a primitive-only catalogue and that
  every `source.url` and `call` URL is a documented operation.
- Addon content (D168, as built in `IntegrationTests/Addons/AddonViewTests`): every contribution of the books fixture
  resolves for a primitive-only catalogue with every URL a host operation or a named endpoint of the same addon; a
  foreign addon endpoint is removed; slot order; navigation by `SidebarOrder`; runtime disable (404 route, core default
  item view with the kind's engine, `addons-changed`); a late slot section is left out; a throwing route answers 500
  with the addon id. Built-in documents are pinned by golden fixtures in all four catalogues
  (`Views/Golden/GoldenViewTests`, `SNUGSHELF_UPDATE_FIXTURES=1` rewrites them).
- Core feed view (D171, as built in `IntegrationTests/Views/FeedViewTests`): the `casts` library of `Fixtures.Full`
  answers the feed view and the entry page carries the Play `engine` action with engine `audio-player`; without a play
  target the entry page shows its empty state; a YouTube library keeps its own view; golden files in all four
  catalogues (`Views/Golden/Fixtures/Feeds/`).
