# CLAUDE.md: view contributions (`src/Snugshelf.Server/Views`, D168)

Moved verbatim from `src/Snugshelf.Server/Views/CLAUDE.md` "Registering a route" (2026-12-20, size budget). Read that
file first; behaviour: `docs/features/ADDONS.md` 5.1 and 5.2 (as built), `docs/features/VIEWS.md` 8.

- View contributions (D168 (2), contract 1.3.0): `Addons/Registries/ContractViews` holds every item view, library view,
  library tab, addon route, slot section, navigation entry and settings tab, built-in and addon; `Engine/ViewDispatch`
  is the one call path (`IViewContributor`, built-ins get their typed request through `HostViewRequests`). Built-in
  contributions derive from `ItemViewContributor` (`BuildAsync(ItemViewRequest(View, Item))`),
  `LibraryViewContributor` (`LibraryViewRequest(View, Library, SubRoute)`, `SubRoute` null for `library/{id}`; `null`
  for an unknown sub-route -> 404) and are registered as singletons, a library view plus a
  `BuiltInLibraryView(covers, type)` row; a built-in settings tab is a plain `IViewRoute` listed in `SettingsTabs`. Built-in documents pass through as the same
  objects (annotations kept). `Engine/ContributionRoutes`: `item/{id}` by the item's kind (the
  available addon's view, else `DefaultItemViewBuilder`), `library/{id}` and `library/{id}/{*sub}` by the library's type
  (own view of the type, the core grid while that view's addon is unavailable; without an own view the shelf for a registered type with a listed top-level kind, else the feed view, else
  `DefaultLibraryViewBuilder`; a library without views, `LibraryPages.Has` false, is 404 before any contribution), `addon/{addonId}/{*path}` (routes and settings tabs
  of available addons). Defaults name no video terms and decide by role (D165): Play with the kind descriptor's
  engine for a playable role with a version, children for a container role. `LibraryPages.Has` and
  `ShelfLibraryViewBuilder.Covers` are capability checks (a `listed` kind; a listed top-level kind). No view code names a
  kind (`ArchitectureTests/ItemKindNames`); item views come only from addons since D176. Test types: `IntegrationTests/Kinds/RoleBrowseTests`.
- Shelf (D176, `Kinds/Library/ShelfLibraryViewBuilder`): default library view of built-in and addon types, chosen in
  `LibraryViewRouteBase`; addon library tabs join its switcher (`WithTabs`, `SwitcherAsync`), never a second one. It stays
  while the type's addon is disabled until the restart. `TitlesOf` is the one place that decides between `kind=<k>` (one
  listed top-level kind) and `topLevel=true` (several) for query, `facetsUrl`, sources and `next`. Tests
  `Views/Library/TwoKindsShelfTests`, `Items/TopLevelFilterTests`.
- Item sections (contract 1.7.0, D176, `Sections/`): `ItemSections.OpenAsync` finds the typed request the dispatch attached
  (a request an addon made or copied opens nothing) and returns an `ItemPage`. A section returned as the same object keeps
  its annotations and `HostBuilt` mark, so it is no addon content; a `with` copy is. Extras and similar titles share
  `ItemPage.CatalogueBudget` (3 s) and run through `SharedProviderCalls` (`Metadata/Discover/TitleDetailsCache.cs`: one call per
  cache key, at most 8 abandoned ones); share only the provider's answer there, never viewer data. Tests
  `Views/Sections/`, `Server.Tests/Views/Engine/HostBuiltSectionTests`.
- Addon content: every addon call runs in `AddonFailureGuard` with 5 s (`ContractViews.InvokeAsync`); a failing or
  late addon document is 500 `server.internal_error` with the addon id in the extension `addonId` (D173,
  `AddonViewFailedException`), a failing, late or `null` slot section, tab label or navigation entry is left out. Slot sections get the id
  `<addonId>:<name>`, core first, then in load and registration order (`ViewDispatch.PlaceItemSlots`: behind
  `header`, `actions`, `children`/`seasons`/`episodes`, each falling back to the slot before, `item.end` last; search
  appends `search.results`). Navigation entries `addon:<addonId>:<key>` to `addon/<addonId>/<route>` follow the core
  entries in the default order (icons outside `ViewIcons` dropped); settings tabs `addon:<addonId>:<key>` follow the
  built-in tabs in every settings switcher (labels from the tab document's title); the built-in tab `self-import` is absent while no
  available source `plex` offers it (D181, import snapshot in `ViewAddons`), so every switcher is stale on `addons-changed`; library tabs
  `addon:<addonId>:<key>` at `library/{id}/addon/<addonId>/<key>` after a host Start tab. Addon content and views that
  may carry it are also stale on `addons-changed` (published by `setAddonEnabled`); while no addon contributes the
  key the documents stay as before (golden fixtures). `BuiltInViewKeys` gives the addon validator every registered
  route pattern, `RootViewRoute.Keys` and the built-in settings tab keys. Tests: `IntegrationTests/Addons/AddonViewTests`.
- Feeds (plan m8-ext-import-feeds T12, contract 1.6.0): `LibraryViewRouteBase` picks `Kinds/Feeds/FeedLibraryViewBuilder` (`For`) when
  the type has no library view of its own, is available and a feed source registered at this start serves it (available
  or not, so entries stay readable while the addon is off): follows `hubRow` over `listFeedFollows`, entries
  `posterGrid` over `listFeedEntries` (card -> `view.route` `feed-entry/{id}`, watched toggle over `view.actions`), an
  `emptyState` without follows, no sub-routes. `FeedEntryViewRoute` `feed-entry/{entryId}` (`IFeedFollowService`
  visibility, 404 otherwise) asks `GetPlayTargetAsync` once per build: Play `engine` action with the source's engine
  and params (a top-level `$bind` object or a repeated name counts as none), else an `unplayable` `emptyState` by reason
  (404 gone, 409 addon off, else failed); its two sections carry the `FeedEntryView` with `getViewSection` as source
  (no public single-entry operation), the header section is built without the addon call. Every feed section is stale
  on `addons-changed`. Texts `TextKeys.Feeds.cs`/`view.feeds.json`. Tests `IntegrationTests/Views/FeedViewTests`
  (golden files `Golden/Fixtures/Feeds/` through `GoldenViewTests.CompareAsync`).
