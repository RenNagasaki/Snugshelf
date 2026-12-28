# CLAUDE.md: server views (`src/Snugshelf.Server/Views`)

Binding: `docs/features/VIEWS.md` (D159 to D163), `docs/features/REQUESTS.md` D147 "Native apps". Folders:
`Catalogue/` client catalogues (T3); `Resolution/` the resolver (`ViewResolver`, block catalogue v1 with fallbacks,
engines, icons, annotations) and its seam (`ResolveContext`, `IDocumentDataTransform`); `Enrichment/` model enrichment
(T7, T12); `Engine/` view engine, route table, contribution dispatch and helpers (T8, D168); `Root/` the `root` route (T8); `Routes/`
view routes per area (`Browse`, `Items`, `Other`, `EntryActions`); `Kinds/` library views of the core
(`Library` = shelf, `YouTube`, `Feeds`); `Sections/` item sections of the contract (D176). Endpoints: `Api/ViewEndpoints.cs`.

## Enriched models

`labels`, `view` and `view.actions` on enriched models, the operations, policies, filter, problem details and their
OpenAPI: `Enrichment/CLAUDE.md`, read before touching enrichment or binding entry values in a view.

## View engine (`Engine/`, T8)

Endpoints (`Api/ViewEndpoints`, policy `api`): `GET /views/root` (`getRootView`, no query), `GET /views?route=`
(`getView`), `GET /views/sections/{sectionId}?route=` (`getViewSection`). `route` is ONE URL-encoded value incl. its
own query (`library/{id}/shelf?sort=title`); any other query parameter, a missing or repeated `route` -> 400
`request.invalid`. Order: 401, query 400, no header 400 `view.catalogue_required`, unknown hash 409
`catalogue.unknown`, no shared format 406 (`minClientVersion`), then route. Unknown or malformed route, a hidden
resource, an unknown or dropped section, a merged item's old id -> 404 `view.not_found` (`ViewErrors.NotFound`, never
403, no server `redirect` for merges). Answer: `ImageEtag.OkOrNotModified(context, body, language + "\n" + hash)`,
`Vary: Accept-Language, Snugshelf-Catalogue`, `Cache-Control: private, no-cache`, 304 on `If-None-Match`.

Pipeline (`ViewPipeline`): `RouteString.Parse` (max 2048 chars, 16 segments of `[A-Za-z0-9._~:-]`, no `.`/`..`,
query via `QueryHelpers`) -> `ViewRouteTable.Match` -> `ViewRequest` (user, `ItemService.ViewerAsync` viewer,
language, `ResolveContext`, format, route values, query, `Addons`: one lazy `IAddonAvailability` snapshot per request)
-> `IViewRoute.BuildAsync` -> `IViewDecorator`s (`SettingsSwitcher`) -> `A11yDefaults` + accent
(`AppearanceService`) -> `ViewResolver.Resolve` with `IDocumentDataTransform` -> `ViewUrlGuard` -> `WebUiLinks`
(hand-off URLs not starting with `http` become `origin + path base` or `Http.BaseUrl` + path) -> `ViewJson`.

### Registering a route (wave 4: T9, T10, T11)

- A route = a singleton `IViewRoute` in DI: `services.AddSingleton<IViewRoute, MyRoute>()` (in your own
  `Add...Views` extension called from `ViewEngineServices.AddSnugshelfViewEngine` or `SnugshelfHost`, one line).
  `Pattern`: literals, `{name}`, `{name:guid}`, last `{*name}` (one or more segments). More literals win, fixed length
  beats catch-all; two routes of the same shape refuse the start. `request.Id()` reads `{id:guid}`,
  `request.QueryValue("sort")` the route's own query (unknown values: fall back to the default, never 400).
- `BuildAsync` returns the UNRESOLVED document (`request.Document(title, ViewKind.Page, sections, toolbar)`) for the
  full catalogue v1: the resolver drops what the client lacks. Return `null` when the viewer may not see the resource
  (404). Filter every data source with `request.Viewer` (never a raw `DbSet`). `request.Redirect(route)` for a removed
  tab. Override `BuildSectionAsync` only when one section is much cheaper than the whole document.
- View contributions (`item/{id}`, `library/{id}`, `addon/...`, slots, navigation, settings and library tabs; built-in
  and addon, D168): `contributions.CLAUDE.md`, read before touching `Kinds/`, `Engine/ViewDispatch` or
  `Engine/ContributionRoutes`.
- `Sections/ItemPage` (`IItemSections`, D176: `contributions.CLAUDE.md`) reads the play target only through
  `ItemService.PlayTargetAsync` (no second rule in the views); `detailHeader` carries `progress` as a literal prop. The YouTube library builder answers the sub-routes `videos`, `channel/{id}` and
  `playlist/{id}` and an empty state with the link handoff without a link (D164).
- Every URL in a document must be an operation of this server: `source.url`/`next` GET, `call`/`submit`/`toggle`
  with the operation's method. `ViewUrlGuard` removes a section with a wrong source and a button with a wrong action
  and logs an error; the kit fails on it. Build URLs only with `SourceLink`. A named addon operation
  (`<addonId>:<name>`, indexed by `ApiOperationIndex` from the addon endpoints) counts only inside a section or toolbar
  block whose `ViewAnnotation.AddonOwner` is that addon (set by the dispatch); host content never names one. The kit
  reads the OpenAPI of every loaded addon for its operation check; `SchemaCheck` validates against the host document
  only, so addon models are not schema-checked.
- Per-entry calls (T14) bind the entry's `view.actions` through `Routes/EntryActions`: `Call(model, name, then?,
  confirm?, bodyFields...)` takes operation and method from `ModelActions.ByModel`, binds `view.actions.<name>.url` and
  each body field to `view.actions.<name>.body.<field>`. Never put action or text objects into entries and never use
  `getViewSection` as the source of a list with actions: the source is the public operation (`listItemReviews`,
  `listRecommendations`, `listNotifications`, `getPlaylist`, `listMyKeeps`, `listRequests`, `listItems?collectionId=`,
  `listYouTubeVideos`, `listYouTubeSubscriptions`, `listYouTubeChannelUploads`, `getYouTubePlaylist`, `listOwnDevices`, `listApiKeys`, `listOwnBlocks`, `listChannels`), because the
  enrichment decides the actions from it. No route builds per-entry rows with literal URLs (T16): a list whose entries
  need calls is an enriched model over its public list operation (`OtherBlocks.BoundRow(titlePath, subtitlePath,
  buttons)` for simple rows); a per-entry page only some entries have binds `view.route` (absent route = no control). An entry without the action leaves the
  URL absent and the client offers no control for it (VIEWS.md 4.3). Texts per entry come as `labels.*`.
- As built (T14, T15): clip libraries have no views (no root entry, `library/{id}` and sub-routes 404, decision
  2026-12-16); `settings/account` "change password" is a `handoff` to `/account` for every client, the name read-only;
  the YouTube videos are a `posterGrid` over `listYouTubeVideos` with a watched toggle, without the engine a hand-off
  to the video's YouTube page bound to `view.webUrl`; YouTube per user (D164): without an active link one empty state
  (hand-off to `/account/youtube` or the admin hint), sub-routes `library/{id}/videos`, `channel/{channelId}`,
  `playlist/{playlistId}` (404 for a channel not subscribed or a playlist not owned), the engine carries `from`,
  `settings/youtube` (tab after `self-import`, `SettingsYouTubeViewRoute`); `playlist/{id}` entries carry `moveUp`/`moveDown` (whole order).
  Feeds (core feed view, `feed-entry/{entryId}`): `contributions.CLAUDE.md`.
  T16: `settings/devices`, `settings/api-keys`, `settings/blocked` (hint in its own section), `livetv/channels` (every
  channel of `listChannels`, edit via `view.route` and delete only where `canEdit`; the schedule is linked from the
  editor) and the YouTube subscriptions (bell `bellOn`/`bellOff`, icon `bell-ring`) bind `view.actions`; per-entry buttons carry generic labels.
  One exception: the withdraw buttons in the `discover/{kind}/{catalogueId}` action bar (data `DiscoverTitleView`, no
  `RequestView` to bind) carry the `cancelRequest` URL per own request, read over every page (`OwnRequests.AllAsync`)
  and filtered by `RequestEnricher.CanCancel`, the same rule as `RequestView.cancel`.

### Builder helpers (`Engine/Blocks/`)

- `SourceLink.For(operationId, "items/{id}/children", next?)` (prefixes `/api/v1/`), `SourceLink.Query(("libraryId",
  id), ("sort", "title"))` (invariant, escaped, nulls skipped), `SourceLink.WithQuery(path, query)`.
- `ViewModels` (DI): `List(model, items, source)` (first 60 entries), `Single(model, item, source)`; serializes with
  the host JSON options, `model` = the OpenAPI schema name of the entries (`ItemCard`, `ItemView`, ...).
- `ViewBlocks`: `Options(pairs)` (`{ value, label }` of a select, a null value = "none"), `ItemCard(style?, extra?, action?)` (title, `labels.subtitle`, `view.poster`, navigate to
  `$bind view.route`), `ListOf(type, item, props?)`, `EmptyState(title, text?, icon?, action?, actionLabel?)`,
  `Button(label, action, icon?, style?, extra?)` (a11y label = label), `SearchButton(texts, language)`,
  `Text(value, style?, maxLines?)`, `Section(id, block, title?, data?, staleOn?, empty?, heading?, focus?)`.
- `A11yDefaults` runs on every built document: actionable and icon-only blocks get `a11y.label` from a literal
  `label`/`title`/`text`, images without a label become `decorative`, every section's `staleOn` gets `user-language`.
  Give icon-only buttons a label yourself when there is no text prop. Server marks: `.AdminOnly()`,
  `.StoreHidden()`, `.WebUrl(url)` (literal, or `PropValue.Bind("view.webUrl")` inside an item template: the hand-off
  carries the binding; outside a template the resolver drops it), `.RequiresBrowser(webUiPath)`
  (`Resolution/ViewAnnotations`); a `with` copy loses them. `AddonWebPage` is the addon's own mark, set only through `IViewLinks.WithWebPage` (D177), read like `WebUrl` and not stripped. External pages: `ExternalLinks.YouTubeWatch(key)`.
- `ViewFeatures`: `CatalogueAsync` (any catalogue provider active, ADDONS.md 9.2, D169 (5)), `LiveTvAsync(viewer)` (a
  visible channel or may create one).
- Catalogue lists (D169 (6), `Routes/Browse/DiscoverRows`): `ForDiscoverAsync` (every `discover` list; the library
  condition applies only to the Stoebern tab), `ForLibraryAsync(library, content kind)` (`library` lists of the catalogue providers in the library's
  effective metadata provider list whose condition holds, filtered by content kind only when the type has one; none = no Stoebern tab, `library/{id}/browse` redirects to Start), `LibraryRowsAsync` (the tab's rows or
  the `unavailable` empty state). The tab key and sub-route `browse` (`DiscoverRows.BrowseTab`) is the same in the shelf
  view (`ShelfLibraryViewBuilder`) and for addon types with an own library view (`LibraryViewRouteBase`, T3b: content kind from
  `ILibraryTypeRegistry.ContentKindOf` (`books` has none, so no *arr mapping), switcher entry after Start, `library/{id}/browse` without lists redirects to
  `library/{id}`, stale on `addons-changed`; the `books` fixture library lists `new-books`), `BuildAsync` groups per provider and
  adds a `provider-<id>` headline section per group only with more than one group; TMDB rows keep the section id
  `<category>-<list>` and the legacy source URL (golden fixtures), other rows `<provider>-<key with - for .>` over
  `discover?provider=&list=`; with an addon list every section is also stale on `addons-changed`. Labels through
  `Localization/CatalogueLabels` (server texts for built-ins, the addon's translations otherwise). The title view leaves
  the request action out (and the request sheet shows the forbidden state) for titles `RequestableTitles` refuses: since
  D170 the active request backends decide (`DiscoverTitleView.Requestable`; without any backend every title is
  `requestable: false`, so the golden catalogue views without *arr services carry `requestable: false`).
  About: the attribution of every registered catalogue provider with an `AttributionLabelKey` (active or not, so the
  golden `about.json` without a TMDB key keeps it). Person page: the `other` section is left out on 409.
- Texts: keys in `Localization/TextKeys.<Area>.cs` + `Texts/{de,en}/<area>.json` (wording `docs/sprache.md`);
  `IServerTexts.Format(language, key, args)`.

### Root (`Root/RootViewRoute`, VIEWS.md 8.1)

Sections `navigation` (keys `home`, `discover` (only with an active catalogue provider), `livetv` (only with Live TV),
`library:<id>` per visible library with views (`LibraryPages`, no clip libraries), `watchlist`, `favorites`, `playlists`, `search`, `notifications` with `badge` =
unread count and a11y "Notifications, n unread"; ordered by `User.SidebarOrder` (`SidebarOrderRules.Read`), stored
keys first, unknown ones ignored, the rest in this default order; staleOn `sidebar-order`, `notification`,
`library-changed`, `user-language`) and `foot` (`settings`, `about`, `admin` `.AdminOnly()`). Every entry is a
`button` in a `navigation` block with props `label`, `icon`, `key`, `badge`, action `navigate`.

### OpenAPI (`ViewSchemaTransformer`)

`PropValue` = `oneOf` binding `{ "$bind": path }` / any JSON but an object with `$bind`; `ValueMap` = object of
`PropValue`; `BindingPath` = string pattern; `ViewAction` and `CallThen` `oneOf` with discriminator `type`;
`SectionData.items` free objects (`model` names the schema). The three operations document the required
`Snugshelf-Catalogue` header, the required `route` and 400/401/404/406/409/304.

### ViewTestKit (`tests/Snugshelf.IntegrationTests/Views/ViewTestKit/`)

`var kit = await ViewTestKit.CreateAsync(host.Host, host.Client, TestAuth.User(userId))` registers four catalogues
(`KitCatalogue.Primitive`, `Full`, `Apple`, `Tv`) and reads the host's OpenAPI. Per route, both providers:
`await kit.AssertRouteAsync("library/" + id + "/shelf", new KitUser(userId, Admin: false))` fetches the route for
every catalogue and runs `AssertDocument` (only reported block pairs; every source/call/submit/toggle URL, in item
templates per entry with bindings filled, matches operation id, method and path template of the OpenAPI; an absent
`view.actions.*` URL is skipped, every other empty bound URL fails; a bound `handoff` URL must be absolute `https` where
present; accessible
names on actionable and icon-only blocks, images labelled or decorative; `staleOn` types in `ClientEventTypes`;
under apple no text matching `\b(sonarr|radarr|arr)\b|download`), then builds in-process and demands that the full
catalogue resolves to exactly what was built (entries compared by count). Returns the documents by catalogue for
route-specific asserts. Also: `kit.GetAsync(route, catalogue, user, language, section)`, `kit.SendAsync(...)` for
error cases, `kit.OperationMatches(op, method, url)`, `SchemaCheck` (JSON schema check against `kit.OpenApi`).
Engine tests: `tests/Snugshelf.IntegrationTests/Views/Engine/` (`ViewScene` host with a visible and a hidden
library, `GuardTestRoute`).
