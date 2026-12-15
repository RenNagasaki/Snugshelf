# Server-driven views

> Status: 2026-12-14, binding for every M8 plan and every client built on it (decision D159, [OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md)).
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
| `POST /clients/catalogues` (`registerCatalogue`) | Registers a catalogue (section 6). Answers `{ hash }`, 201 when new, 200 when known. Any signed-in user, API keys too. Body at most 64 KiB, at most 500 block and 50 engine entries, else 400 `request.invalid`; without the mandatory primitives 400 `catalogue.primitives_missing`; no served format major in `formats` 406 `view.format_unsupported` |
| `GET /views/root` (`getRootView`) | Root navigation of the signed-in user (section 8.1) |
| `GET /views/{*route}` (`getView`) | One view document. Query parameters belong to the route (`seed`, `q`, `kind`, filters) |
| `GET /views/{*route}/sections/{sectionId}` (`getViewSection`) | One section again (refresh after an action or a stale event), same document rules |

Every view request carries the header `Snugshelf-Catalogue: <hash>`. Without it the server answers 400
`view.catalogue_required`; with an unknown hash 409 `catalogue.unknown` (after a `db restore` that predates the
registration, or after housekeeping removed an unused entry), and the client registers again and retries once.

Answers: 200 with the document and an `ETag` (section 7.3), 304 on `If-None-Match`, 404 `view.not_found` for an
unknown route or a resource the user may not see (never 403, no hint at hidden content), 406
`view.format_unsupported` with `minClientVersion` when no format major is shared (section 7.1).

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
- `redirect`: a route the client replaces the current one with (an item merged into another, D67; a removed tab).
  When set, `sections` is empty.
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
  signed URL of the image the server chose for this entry); the inline page and a fetched
  page are interchangeable.
- Signed image URLs inside documents follow D17 and D157 (6): a document is an image list, its `ETag` covers the
  image window.

### 4.5 Forms

Settings and editors are views of `kind: "form"` or sections with a `form` block:

- `form` carries `fields` (blocks such as `textField`, `toggle`, `select`, `languagePicker`, `multiSelect`), `values`
  (current values keyed by field name), and `submit` (an action of type `submit`, section 5).
- Field props: `name`, `label`, `help`, `required`, `min`/`max`/`maxLength`, `options` (value and label, server
  texts), `secret` (write-only, shown as "set" or "not set").
- Validation is the operation's own: a 400 `problem+json` with `errors` keyed by field name carries server-localized
  messages that the client shows at the fields. Clients may check `required` and lengths before sending; the server
  check decides.
- Addon settings forms use the same blocks (ADDONS.md section 5); forms of admin settings are served only to clients
  with the admin capability (section 8.3).

### 4.6 Live updates

`staleOn` lists selectors on the existing SSE event types (ARCHITECTURE section 7 "Events"): `"<type>"` or
`"<type>:<scope id>"` (item, library, channel or request id). The client:

- marks every section whose selector matches an incoming event stale and refreshes the visible stale sections from
  their source (or `getViewSection`) with `If-None-Match`; hidden ones refresh when they become visible;
- refreshes the whole view on `resync` and on `item-merged` when the route names the old id (the server then answers
  with `redirect`);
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

### 6.3 Native engines

| Engine | Version 1 | Hand-over params |
|---|---|---|
| `device-code-sign-in` | device code flow (ARCHITECTURE section 7 "Auth"), shown before any view | none |
| `video-player` | `decidePlayback`, sessions, progress, track choice, decode fallback (D157 (10)), typeset subtitles (D134) | `itemId`, `mediaVersionId?`, `resume`, `queue?` (route of a playlist or next-up context) |
| `live-player` | `playChannel`, client stitching or live HLS (D141), timeshift | `channelId` |
| `youtube-embed` | the official embedded player in a web view (D155 (i)); needs `webEngine` | `videoId`, `libraryId` |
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
   sign-in of the self-import, the Google consent of the YouTube subscription import) are described as `handoff` to
   the WebUI page that runs them; trailer buttons are removed (a trailer is not worth a second device). YouTube
   libraries stay visible; playing a video is a `handoff` to the video's page.
4. **Icons:** an icon the client did not report is dropped and its label shown as text.
5. **Store policy `apple`** (D147, amended by D159): the server applies it to documents **and to every raw operation
   called with a catalogue hash whose policy is `apple`**. Quality state (`QualityState`, on Discover cards and
   details, person titles, watchlist wishes, recommendations, library browse lists): `downloading` is sent as
   `requested`, `partial` as `available` with the available seasons. Requests (`RequestView`): `status` keeps its
   neutral enum value and `labels.status` carries the D147 text (`pending`, `approved`, `sent` read "requested");
   `progress`, estimated completion, `failureCode` and every request target field (`targetId`, `targetName`,
   `targetFallback`, `qualityProfileId`, `rootFolderPath`, `tags`) are `null`; failed requests carry the generic text.
   No text names Sonarr, Radarr or "*arr" or uses the word "download". Without the header raw operations stay as in
   D147. Reviews and recommendations stay (section 8.2: report and block).
6. **Admin:** a client without the admin capability never receives admin views, admin sections or admin actions,
   whatever the user's role.

The resolver is pure (document, catalogue, policy) -> document and is covered by table tests in the server plan: one
case per semantic block with a client that lacks it, one per engine, the store policy on every request field.

### 6.5 Icons

Icons are named symbols (`play`, `resume`, `search`, `heart`, `heart-filled`, `check`, `plus`, `more`, `edit`,
`delete`, `share`, `bell`, `filter`, `sort`, `shuffle`, `cast`, `subtitles`, `audio`, `info`, `settings`, `back`,
`close`, `warning`, `error`, `lock`, `qr`). One meaning per symbol (D156). A client maps each to its platform symbol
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
| `detailHeader` | backdrop, poster, title, meta line, ratings, overview | `stack` of `image`, `text` |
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

## 7. Versioning and caching

### 7.1 Format majors

`format` changes only for a break of the envelope (sections 4.1 to 4.6, action semantics). The server lists its
majors in `GET /system/info` (`viewFormats`, a new field of the M8 server task) and picks the highest major in the client's `formats`. An older major
stays served for **at least 12 months** after the first release that offers the new one; afterwards
`registerCatalogue` and `getView` refuse it with 406 `view.format_unsupported` and `minClientVersion`.

### 7.2 Block versions

A block's version rises when a prop changes meaning or a required prop is added; new optional props, new style
values with a documented default and new bindable props are additive and keep the version. The server keeps
rendering every block version for as long as the format major that introduced it is served. View documents,
catalogue and section schemas are part of `docs/api/openapi.json` (exported from code) and so under `openapi:breaking`
and `docs/api/breaking-allowed.txt` (D157 (8)); a block version or format major removal is a listed break.

### 7.3 ETag and caching

The `ETag` of a document or section covers the content, the language, the catalogue hash (and so capabilities and
store policy) and the image window (D157 (6): through `ImageEtag.OkOrNotModified`, view endpoints join the table in
`src/Snugshelf.Server/Api/etags.CLAUDE.md`). Responses carry `Vary: Accept-Language, Snugshelf-Catalogue` and
`Cache-Control: private, no-cache`. After an app update a client registers a new catalogue and so gets a new hash:
cached documents of the old hash are never reused.

## 8. Covered views

Each row: route, sections and blocks, data source operations, actions. "Store" marks fields the store policy changes.
Everything is filtered through `VisibleItemsFor` and the operation's own checks; a hidden library, item or user never
appears, not even as a count or a title (D148 (5)).

### 8.1 Root and navigation

| Route | Content | Sources | Actions |
|---|---|---|---|
| `root` | `navigation`: For you, Discover, Live TV, one entry per visible library, Watchlist, Favorites, Playlists, Search, Notifications (badge with unread count), then the foot: Settings, About, Administration (admin capability only) | `listLibraries`, `getOwnUser` (`sidebarOrder`), `listNotifications` (unread count) | `navigate` |

Entry keys are **server-known** from now on: `home`, `discover`, `livetv`, `library:<id>`, `watchlist`,
`favorites`, `playlists`, `search`, `notifications`, plus `addon:<addonId>:<key>` for addon entries. `User.SidebarOrder`
keeps the same format; the server orders root by it and appends entries missing from it in default order (amends
D150 (1): the server now interprets the keys; unknown keys stay stored and are ignored). The event `sidebar-order`
marks `root` stale. Clients without a sidebar (tvOS tab bar, iPhone) show the first entries as tabs and the rest
under "More", decided by the client from the order.

### 8.2 User views

| Route | Sections and blocks | Sources | Actions |
|---|---|---|---|
| `home` | `hero` (`featured`), then one `hubRow` per hub (`continue-watching`, `watchlist`, `next-up`, `soon-deleted`, `recently-added` per library) | `getHome` (with `seed`) | `navigate` to `item/{id}`, `engine` `video-player` on resume cards, `call` `getSurprise` then `navigate` ("Surprise me") |
| `library/{id}` (tabs) | `tabs`: Start, Stoebern, Regal, Kollektionen, Genres (Stoebern only for movie and show libraries with a catalogue provider, ADDONS.md 1.1 and 9.2); the library type addon may add or replace tabs (ADDONS.md 5.2) | `getLibrary` | `navigate` |
| `library/{id}/start` | as `home` limited to the library plus `unwatched` | `getHome?libraryId=` | as `home` |
| `library/{id}/browse` | (Store: quality state) one `hubRow` per Discover list of the library's kind (now playing, on the air, airing today, current anime season) | `discover` | `navigate` to `discover/{kind}/{catalogueId}` |
| `library/{id}/shelf` | `filterBar`, `posterGrid` | `getItemFacets`, `listItems` (cursor), `listItemIds` for offline clients | `navigate`, filter changes `navigate` with `replace` |
| `library/{id}/collections` | `posterGrid` of collections (TMDB, shared, own; manual and smart) | `listLibraryCollections` | `navigate` to `collection/{id}`, `call` `createCollection` |
| `library/{id}/genres` | `hubRow` per genre with counts | `getItemFacets`, `listItems?genre=` | `navigate` |
| `collection/{id}` | `detailHeader`, `posterGrid` | `getCollection`, `listItems?collectionId=` | `call` `changeCollectionItems`, `updateCollection`, `deleteCollection` (owner) |
| `item/{id}` | by kind, decided by the library type addon (ADDONS.md 5.2). Movie: `detailHeader`, `actionBar`, `versionPicker`, `castRow`, extras `hubRow`, `reviewList`, similar titles `hubRow`. Show: `detailHeader`, `actionBar` (play or resume the episode the server picks), `seasonPicker` (opens the season of the last watched episode), `episodeList`, `castRow`, `reviewList`. Season: `episodeList`. Episode: `detailHeader`, `actionBar`, `versionPicker` | `getItem`, `getItemChildren`, `getPlayTarget`, `getItemExtras`, `listItemReviews`, `getShowPlaybackPrefs` | `engine` `video-player`, `toggle` watched/favorite (`setItemState`), watchlist (`addWish`/`removeWish` or `setItemState`), `call` `keepItem`/`unkeepItem`, `present` `item/{id}/recommend`, `engine` `trailer-embed` |
| `item/{id}/recommend` (sheet) | `form`: recipients (`multiSelect`), note | `listRecommendationRecipients` | `submit` `sendRecommendation` |
| `item/{id}/review` (sheet) | `form`: rating, text | `listItemReviews` (own) | `submit` `saveOwnItemReview`, `call` `deleteOwnItemReview` |
| `discover` | (Store: quality state) `searchField`, `hubRow` per list | `discover` | `navigate` |
| `discover/{kind}/{catalogueId}` | `detailHeader`, `actionBar` (request, watchlist, trailer), seasons with availability (Store: quality state), `castRow` | `discoverTitle`, `discoverTitleDetails`, `requestOptions` | `present` `discover/{kind}/{tmdbId}/request`, `toggle` watchlist (`addWish`/`removeWish`) |
| `discover/{kind}/{tmdbId}/request` (sheet) | `requestForm` (advanced fields only with `CanRequestAdvanced` and the admin capability; never under store policy `apple`) | `requestOptions` | `submit` `createRequest` |
| `requests` | `list` of `requestCard` (Store: `RequestView` fields), own requests | `listRequests` | `call` `cancelRequest` |
| `search` | `searchField`, result sections per kind (movies, shows, episodes, people, collections, addon kinds) | `search` | `navigate` |
| `notifications` | (Store: quality state of recommended titles) `list` of `notificationItem`, recommendations with note, "mark all read" | `listNotifications`, `listRecommendations` | `call` `markNotificationRead`, `markAllNotificationsRead`, `deleteNotification`, `dismissRecommendation`, `navigate` |
| `person/{id}` | (Store: quality state of other titles) `personHeader`, titles in libraries `posterGrid`, other titles `hubRow` | `getPerson`, `getPersonTitles` | `navigate` |
| `playlists` | `list` of playlists | `listPlaylists` | `navigate`, `call` `createPlaylist` |
| `playlist/{id}` | `actionBar` (play all, shuffle), `sortableList` of `playlistRow` | `getPlaylist` | `engine` `video-player` with `queue`, `call` `reorderPlaylist`, `removePlaylistEntry`, `renamePlaylist`, `deletePlaylist` |
| `watchlist` | (Store: quality state of wishes) `posterGrid` (library titles and Discover wishes) | `listItems?watchlist=true`, `listWishes` | `navigate` |
| `favorites` | `posterGrid` | `listItems?favorite=true` | `navigate` |
| `keeps` | `list` of own keep marks with expiry | `listMyKeeps` | `call` `unkeepItem` |
| `history` | `list` of `historyRow` | `getMyHistory` | `navigate` |
| `settings/sections` | `sortableList` of the user's shelves (Faecher; a settings page since D154 (1), no root entry) | **new**: shelves move from browser storage to the server (M8 task "Server views": `GET`/`PUT /users/me/sections` on `User`, like D150) | `call` the new operation |
| `livetv` | `channelTile` grid, "now" per channel | `listChannels`, `getChannelNow` | `engine` `live-player` |
| `livetv/guide` | `guideGrid` | `getGuide` | `engine` `live-player` |
| `livetv/channels` | own and editable channels (`User.CanCreateChannels`, owners) | `listChannels`, `getLiveTvOptions` | `navigate`, `call` `createChannel`, `deleteChannel` |
| `livetv/channels/{id}` (form) | channel editor form (name, audience, playback, logo, fillers) | `getChannel`, `listFillerPresets`, `listClips` | `submit` `updateChannel`, `call` `setChannelLogo`, `resetChannel` |
| `livetv/channels/{id}/schedule` (form) | schedule blocks editor (`sortableList` of blocks with `form` per block) | `getChannelSchedule` | `submit` `replaceChannelSchedule` |
| `library/{id}` of a YouTube library (answered by the YouTube library type, ADDONS.md 5.2; its sub-pages under `addon/snugshelf.youtube/...`) | channels `hubRow`, new videos `posterGrid`, follow form | `getYouTubeLibrary`, `listYouTubeChannels`, `listYouTubeVideos` | `engine` `youtube-embed` (or `handoff`), `call` `followYouTubeChannels`, `unfollowYouTubeChannel`, `setYouTubeVideoState` |
| `link` | `qrSignIn`: enter a device code, approve or deny | `lookupDeviceCode` | `call` `approveDeviceCode`, `denyDeviceCode` |
| `about` | server name and logo, version, source code offer (AGPL-3.0 section 13: a link to the source of the running version), third-party licenses | `getSystemInfo`, `getThirdPartyLicenses`, `getAppearance` | `openUrl` (or `handoff`) to the source |

**User-generated content (guideline 1.2).** `reviewList` entries and recommendation notes carry two actions on every
foreign entry: **report** (new operation in the M8 server task: creates an admin notice with the content and the
reporter, rate limited) and **block user** (new operation: hides that user's reviews and recommendations for the
blocker everywhere, listed and undone in settings). Both are core functions for every client. Settings show a contact
line (the admin contact set in server settings).

### 8.3 Settings views (own settings)

| Route | Sections | Sources | Actions |
|---|---|---|---|
| `settings` | `tabs`: account, sections (Faecher), playback, languages, notifications, appearance, home, sidebar, devices, API keys, self-import, blocked users, data export | `getOwnUser` | `navigate` |
| `settings/account` | name, avatar, password, sign out everywhere | `getOwnUser` | `submit` `updateOwnUser`, `changeOwnPassword`, `call` `setOwnAvatar`, `deleteOwnAvatar`, `logoutAll` |
| `settings/playback` | track and quality preferences (D133), autoplay | `getOwnUser`, `listPlaybackLanguages` | `submit` `updateOwnUser` |
| `settings/notifications` | switch per notification kind (addon kinds included) | `getOwnNotificationPrefs` | `submit` `setOwnNotificationPrefs` |
| `settings/appearance` | ambient backdrop (own) | `getOwnUser`, `getPresentationSettings` | `submit` `updateOwnUser` |
| `settings/home` | carousel mode and libraries (D152) | `getOwnUser` | `submit` `setOwnHomeCarousel` |
| `settings/sidebar` | `sortableList` of root entries | `getOwnUser` | `submit` `setOwnSidebarOrder` |
| `settings/devices` | own devices | `listOwnDevices` | `call` `revokeOwnDevice` |
| `settings/api-keys` | own API keys | `listApiKeys` | `call` `createApiKey`, `deleteApiKey` |
| `settings/self-import` | Plex self-import (D155 (h)) | `createSelfImportPin`, `checkSelfImportPin`, `listSelfImportServers` | `openUrl` to the PIN page (or `handoff` to the WebUI page), `call` |
| `settings/blocked` | blocked users | new (8.2) | `call` unblock |
| `settings/export` | data export | `exportMyData` | `openUrl` (download link) or `handoff` |

**Admin views** (`admin/*`: users, libraries, integrations, import, cleanup, Live TV administration, jobs, notices,
server settings, addons and addon settings forms) use the same format and are served only to clients with the admin
capability and only to admins. The Apple app never reports the capability (D158 (5)). Their routes are defined in the
WebUI rebuild plan; addon settings forms are defined in ADDONS.md section 5.4.

### 8.4 Examples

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
        { "type": "image", "v": 1, "props": { "url": { "$bind": "view.poster" }, "aspect": "2:3" } },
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

**Requests under store policy `apple`** (the request is `downloading` at 40 % on the server and was sent to a 4K
target; the client sees neither):

```json
{
  "format": 1, "route": "requests", "title": "Meine Wuensche", "lang": "de", "kind": "page", "redirect": null,
  "appearance": { "accent": "#c46a2b", "backdrop": null }, "toolbar": [],
  "sections": [
    { "id": "mine", "block": { "type": "list", "v": 1, "item": { "type": "requestCard", "v": 1, "props": {
        "title": { "$bind": "title" }, "status": { "$bind": "labels.status" }, "quality": { "$bind": "labels.quality" } } } },
      "data": { "model": "RequestView", "items": [ {
          "id": "0195d1", "title": "Dune: Part Two", "year": 2024, "kind": "movie", "is4K": true, "status": "sent",
          "targetId": null, "targetName": null, "targetFallback": false, "qualityProfileId": null, "rootFolderPath": null, "tags": null,
          "failureCode": null, "progress": null,
          "labels": { "status": "Angefragt", "quality": "4K" } } ],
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
translations (ADDONS.md section 5.5), with the addon's English text as the fallback.

### 9.2 Labels for typed values

Every model in a document, and every model of a raw operation called with a catalogue hash, carries the additive
`labels` object (and `view`, section 4.4) with ready texts for its typed values: `subtitle`, `meta`, `runtime`, `availability`, `status`,
`quality`, `ageRating`, `airDate`, `deleteAt` ("wird am 3. Januar geloescht"), `duration`, relative times. Typed
values stay for logic and sorting. Numbers, dates and plurals are formatted on the server with the .NET culture of
the language and ICU plural rules; the library for the plural rules is named and approved in the M8 server plan (new
dependency rule). Without a catalogue hash raw operations carry neither `labels` nor `view` (unchanged answers).

### 9.3 Errors

A problem response keeps `code` for logic and carries a server-localized `detail` in the request language; clients of
described views show `detail` as is. This amends ARCHITECTURE section 7 "Errors" ("The apps localize via the code"):
native engines may still map core codes to their own texts. Addon codes start with the addon id
(`org.example.audiobooks.chapter_missing`).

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
