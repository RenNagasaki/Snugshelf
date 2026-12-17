# M8 wave 2: neutral item kinds with roles

Implementation plan: [2026-12-17-m8-neutral-item-kinds](../plans/2026-12-17-m8-neutral-item-kinds.md)

## Goal

The core stops naming video item kinds and video library types. Item kinds become strings that the library type
registers, each with a neutral **role** from a fixed core list, a few **flags** and a **content kind**. Every core
feature decides by role, flag, content kind or the capabilities of a library type derived from its kinds, never by a
kind name or a library type name.

This is the first plan of the M8 wave 2 series (decided 2026-12-17, ROADMAP M8 "Waves"). The extension point plan
exposes the registration to addons, and `snugshelf.video` then registers `movie`, `show`, `season`, `episode` and
`clip` through the contract. The API answers keep their values.

Decisions of 2026-12-17 (recorded as D165 by this plan):

1. **Roles instead of only container/playable.** ADDONS.md 2.2 named only the roles container and playable.
   ADDONS.md 9.1 keeps playback, Live TV, deletion rules and import in the core, and those need season and episode
   semantics: numbering, next episode, specials, multi-part episodes and guide titles. So the core keeps that logic
   and expresses it through roles:
   - `standalone`: a playable top-level title (movie, clip);
   - `series`: a container top-level title (show);
   - `series-group`: a numbered container below a series (season; number 0 = specials);
   - `series-entry`: a numbered playable below a group (episode, with an optional end number for multi-part
     episodes).

   Container = `series` and `series-group`; playable = `standalone` and `series-entry`; top level = `standalone` and
   `series`.
2. **Flags per kind:**
   - `progress`: tracks position and watched state; gets trickplay and continue watching; item state writes need it or a container role (series, series group);
   - `listed`: appears in item lists, delta sync, browse, search, home, recommendations, collections and playlists;
     libraries with such kinds have pages, deletion rules and import targets;
   - `filler-capable`: may serve as a Live TV filler; libraries with such kinds are filler libraries and get the clip
     tag pass of the scanner.

   The video kinds get these values:

   | Kind | Role | Flags | Content kind |
   |---|---|---|---|
   | movie | `standalone` | `progress`, `listed` | `movie` |
   | show | `series` | `listed` | `series` |
   | season | `series-group` | `listed` | none |
   | episode | `series-entry` | `progress`, `listed` | none |
   | clip | `standalone` | `filler-capable` | none |

   These values reproduce today's clip exclusions.
3. **Content kind** per top-level kind: `movie`, `series` or none. It is the neutral vocabulary of catalogue
   providers and media managers that the later plans use. Here it drives the TMDB movie/tv dispatch, the mapping to
   `DiscoverKind`, the metadata match (a kind without content kind gets no metadata match, today: clip) and the *arr
   unmonitor kind.
4. **Library type gates become capability checks** over the type's registered kinds, for example "has a kind with
   role `series`" or "has a `filler-capable` kind". The YouTube gates stay: they are YouTube's own code and move with
   the YouTube addon.
5. **Import keeps its own vocabulary.** `ImportSourceItem.Kind` and `SourceLibrary.Kind` get an import enum
   `ImportItemKind` (`Movie`, `Show`, `Season`, `Episode`, exactly the values import stores today), with unchanged
   stored values, API values and `IdentityHash` input. The matcher maps it to roles.
6. **Item kinds are not namespaced.** The API values stay `movie` and so on. A kind name registered twice with
   different descriptors is a startup error while only built-in handlers exist. The extension point plan turns that
   into "refuses the later addon" (ADDONS.md 3).
7. **Items of an unregistered kind are inert** (the later "addon disabled" case):
   - they have no role;
   - no item operation returns them: `getItem` answers 404, lists and children leave them out;
   - they are not played, scheduled, matched, refreshed or chosen by cleanup;
   - scan, refresh, cleanup preview and housekeeping succeed with them present.

## Starting point

- `enum ItemKind { Movie, Show, Season, Episode, Clip }` (`src/Snugshelf.Core/Entities/Item.cs:112`).
  - Storage: PascalCase text in `Item.Kind` (varchar(32), indexes `(LibraryId, Kind, SortKey, Id)` and
    `(LibraryId, Kind, AddedAt)`) and in `ImportSourceItem.Kind` (varchar(16)).
  - The API serializes it lowercase through the global camelCase enum converter (`SnugshelfHost.cs:157`).
  - `docs/api/openapi.json` lists the five values as the enum schema `ItemKind`. Four import DTOs reference it
    (`ImportViews.cs:66,133,208,252`).
- `ItemKind` appears in 84 src files (317 lines, inventory and review of 2026-12-17) and 140 test files.
  - Metadata, Streaming, Cleanup, Import, Scanning, Data and Core decide by concrete kinds, as constant patterns,
    switch arms, `case` labels and default parameters (about 45 sites), and through `Enum.Parse`.
  - None of these projects references `Snugshelf.LibraryTypes.Video`. The host does.
- `LibraryTypeNames` gates outside the video module, besides the YouTube ones:
  - `CleanupRuleService.cs:305-310`;
  - `FillerPresetService.cs:288`;
  - `ChannelRatingCalculator.cs:192,423`;
  - `LibraryScanner.cs:978`;
  - `RecentlyAddedHub.cs:47`;
  - `CollectionService.cs:206`;
  - `MetadataSettings.cs:85`;
  - `ImportSourceService.cs:516-518`;
  - `LibraryService.cs:206`;
  - `ShelfLibraryViewBuilder.cs:56,83`;
  - `DiscoverRows.cs:25`;
  - `LibraryPages.cs:12`.
- `SourceSnapshot.IdentityHash()` hashes `Kind.ToString()` (`SourceSnapshot.cs:97`); stored hashes depend on it.
- `ScheduleSourceKind` (Live TV, stored and in the API) and `CleanupScope` are their own stored vocabularies. Each
  maps to kinds in code.
- The newest migration on both providers is `ReplaceYouTubeFollowsWithAccountLinks` (2026-12-16). No migration raw
  SQL contains kind literals (grep 2026-12-17).
- Spike of 2026-12-17 (throwaway worktree): result recorded in the plan under "Spike result" before the OK.

## Scope

1. **Kind model in the core** (`src/Snugshelf.Core/Items/Kinds/`):
   - `ItemKindRole`, `ItemKindFlags`, `ContentKind` and `ItemKindDescriptor`;
   - `IItemKinds`, the registry the core asks:
     - describe a kind;
     - kinds by role, flag and content kind;
     - playable, container and top-level sets as parameter lists for EF queries;
     - the descriptors of a library type, and the library types with a role or flag;
   - `ILibraryTypeHandler.Kinds`.

   The registry is built from every handler.
2. **Type swap.** `ItemKind` becomes a value type over a lowercase string (`^[a-z0-9][a-z0-9-]{0,31}$`, checked on
   registration and API input only), still in the namespace `Snugshelf.Core.Entities`.
   - Reading from storage never validates.
   - `Item.Kind` is `required`.
   - A type-level `JsonConverter` writes the string everywhere, including stored report JSON.
   - An OpenAPI schema transformer emits the component `ItemKind` as an enum of the registered kinds in a fixed
     documented order.
   - The enum goes away only after every feature decides by role (plan task order).
3. **Persistence:** an EF value conversion to the lowercase string (unchecked read). Migration `NeutralItemKinds`
   (both providers, `tools/add-migration.sh`) rewrites `Item.Kind` to lowercase; `Down` restores PascalCase.
   `ImportSourceItem.Kind` is not migrated (decision 5).
4. **Video module registers its kinds:** `VideoKinds` and the descriptors of decision 2, `MoviesHandler`: movie,
   `ShowsHandler`: show/season/episode, `ClipsHandler`: clip, `YouTubeHandler`: none.
5. **Every core feature decides by role, flag, content kind or library type capability.** This covers:
   - scan and the clip tag pass;
   - play target and next episode (specials = group 0), progress and item state writes, the watched cascade,
     continue watching, next up, trickplay;
   - Live TV: sources, ordering, multi-part units, guide titles, fillers, filler libraries, rating calculator and
     audio pins;
   - cleanup: rule validation, scopes, numbering, *arr unmonitor, runner scope mapping;
   - search, home hubs, discover rows and local titles, similar, surprise, people, collections, playlists,
     recommendations, reviews, air-check notifications;
   - metadata match, refresh and reactivation, the age rating default;
   - import matching, rematch, sources, export and history;
   - delta sync, API DTO mapping, admin content, library pages and shelf views, the addon `IItemQuery`.

   Kind names and video type names stay only in `src/Snugshelf.LibraryTypes.Video/` and the host's video view
   builders (`src/Snugshelf.Server/Views/Kinds/Video/`). An architecture test enforces this.
6. **Stored vocabularies stay and map to roles:**
   - `ScheduleSourceKind`: Show = `series`, Season = `series-group`, Episode = `series-entry`, Movie = `standalone`
     with `listed`, Playlist = playable entries with `progress`;
   - `CleanupScope`: Show, Season, Episode and Movie as above; MediaVersion = playable with `progress`;
   - the cleanup runner maps a kind without descriptor to no scope (skipped), never to Movie.
7. **Import vocabulary** (decision 5):
   - `ImportItemKind` for `ImportSourceItem`, `SourceLibrary`, `IWatchHistorySource` items, `SourceSnapshot`
     and the three source DTOs (`SourceLibraryView`, `ImportRunUnmatchedItem`, `ImportSourceItemView`);
     `UserExportItem.Kind` stays `ItemKind?`;
   - mapping: `Movie` = `standalone` with content kind `movie`, `Show` = `series`, `Season` = `series-group`,
     `Episode` = `series-entry`;
   - the import DTO values stay `movie`, `show`, `season`, `episode`;
   - OpenAPI gets the schema `ImportItemKind` with these values instead of `$ref ItemKind`;
   - the export writes the matched item's kind or, for source-only entries, the import value, as today.
8. **Unknown kinds are inert** (decision 7).
9. **Docs:**
   - D165 in `docs/OPEN_QUESTIONS.md`;
   - ADDONS.md 2.2 (roles, flags, content kind, library type capabilities), 3 (kind namespacing) and 6.3;
   - VIEWS.md (default builders decide by role);
   - DATA_MODEL.md;
   - IMPORT.md (`ImportItemKind`);
   - `docs/release/TESTPLAN.md`;
   - the CLAUDE.md files of the touched units.

## Out of scope

- Registration of kinds by addons through the contract, `IItemKinds` reacting to enable and disable, the move of the
  video module into `snugshelf.video`, and how first-party kinds reach the OpenAPI export once video is an addon: the
  plan "Addon extension points" (D165 names these as its open points).
- The YouTube library type gates and the YouTube code: the video/youtube addon plan.
- `DiscoverKind`, `ArrKind`, catalogue ids, the *arr tables and every other neutral table: the plan "Neutral core
  tables and catalogue ids".
- Renaming the stored vocabularies `ScheduleSourceKind`, `CleanupScope` and `ImportItemKind` (API change).
- Library types other than video, and new roles beyond the four.
- WebUI behaviour changes. Only the generated `web/src/api/schema.gen.ts` follows the OpenAPI.

## Acceptance criteria

- [x] `enum ItemKind` is gone. `ItemKind` is a string value type in `Snugshelf.Core.Entities`. `IItemKinds` is built
      from `ILibraryTypeHandler.Kinds`. A kind name registered twice with different descriptors fails the start with
      both handlers named. The same descriptor twice is accepted (tests).
- [x] The migration `NeutralItemKinds` exists for both providers, created with `tools/add-migration.sh`; its model
      diff is empty apart from the data update. An upgrade test on both providers (empty DB, `OldSchemaRows`) seeds
      `Movie`..`Clip`, migrates to lowercase and `Down` restores the exact PascalCase values. `tools/check-migrations.sh`
      is green.
- [x] Equality, `Contains` over a kind list, ordering and grouping over `Item.Kind` translate to SQL on both
      providers without client evaluation (test over `ToQueryString()` and execution).
- [x] Every library type name gate of Starting point except YouTube decides by capability. No file outside
      `src/Snugshelf.LibraryTypes.Video/` and `src/Snugshelf.Server/Views/Kinds/Video/` references `VideoKinds`,
      `LibraryTypeNames.Movies|Shows|Clips` or passes a video kind literal to `ItemKind` construction or parsing (the card subtitle in `ItemEnrichers` decides by
      role, covered by a T6 case).
      This is enforced by the architecture test `ItemKindNames` (a source scan) with a negative control.
- [x] Three test library types behave like video:
      - `testfilms` with `film`;
      - `testserien` with `serie`/`staffel`/`folge`;
      - `testschnipsel` with `schnipsel`.

      The host tests on both providers assert concrete values for:
      - play target and resume, next up skipping group 0, continue watching, the watched cascade counts;
      - a cleanup rule with scope Show and Episode on `testserien` and scope Movie on `testfilms`;
      - a Live TV channel from the `serie` with a multi-part `folge` in order, and a `schnipsel` filler from a
        `testschnipsel` filler preset;
      - `listItems`, search rows, a home hub, delta sync marking the `serie`, a playlist expanding a `staffel`;
      - an import run matching a `film` and a `folge` by external id and numbering;
      - the clip tag pass on `testschnipsel`.
- [x] An item of an unregistered kind:
      - answers 404 on `getItem`;
      - is absent from `listItems`, children and search;
      - is not played, scheduled, matched or chosen by cleanup.

      Scan, refresh, cleanup preview and housekeeping succeed with it present (host test, both providers).
- [x] API values are unchanged:
      - item operations answer the same `kind` values;
      - import DTOs answer `movie`/`show`/`season`/`episode` (test with the Plex fake);
      - a `kind` query value outside the registry answers 400 `item.field_invalid` as today, and `kind=Movie`
        keeps working case-insensitively (test);
      - `docs/api/openapi.json` differs only by the new `ImportItemKind` schema (same values) and the three source
        DTO references to it; the `ItemKind` component keeps its enum and order;
      - `npm run api:check` is green and `openapi:breaking` reports nothing breaking.
- [x] Stored import identity hashes are unchanged. A golden-hash test over `SourceSnapshot.IdentityHash()` fixes the
      value computed by the code before this plan. A source item with `MatchedBy=Manual` stored before the plan is not
      "source changed" afterwards (test).
- [x] The existing test suites pass. Every changed expectation is listed in the plan under "Changed expectations" with
      its reason, and nothing else changed beyond mechanical renames.
- [x] `dotnet test --project tests/Snugshelf.IntegrationTests` (all classes, both providers, Docker context
      `docker-host`) ran green on the final plan tree, and `VERIFY_LEVEL=quick node .claude/verify.js` is green on the
      same tree.
- [x] D165, ADDONS.md 2.2 and 6.3, VIEWS.md, DATA_MODEL.md, IMPORT.md, the TESTPLAN item (with the old/new image x
      old/new database matrix) and the touched CLAUDE.md files describe the built state. The linked roadmap task is
      ticked.

## Post-merge checks

- The origin/main pipeline after the developer's push is green, including `test:server:pg18`, `e2e` and
  `openapi:breaking`. Qualified CI replaces the local full run. The migration goes live with that green `main`
  through `:edge`.

## Open questions

None. The decisions of 2026-12-17 are listed under Goal (developer: roles, import vocabulary, capability gates, spike
first; plan: flags, inert unknown kinds, no namespacing).
