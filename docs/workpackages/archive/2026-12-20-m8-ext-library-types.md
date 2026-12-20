# M8 wave 2: addon extension points, library types and views (contract 1.3.0)

Implementation plan: [2026-12-20-m8-ext-library-types](../plans/2026-12-20-m8-ext-library-types.md)

## Goal

Library types, their views and notification kinds become extension points of the addon contract (contract 1.3.0,
ADDONS.md 1.1, 2.1, 3, 5, 9.2), so a third-party addon with a library type of its own loads, is scanned, contributes
its views and notifications, and is drawn by a primitive-only catalogue without server changes (M8 exit criterion).
The built-in video library types (movies, shows, clips, youtube) implement the contract's library type interface and
the built-in video, shelf and YouTube views implement `IViewContributor`; one host adapter serves built-ins and addons,
so the later first-party addon plans only move code into packages. First of four serial extension point plans
(roadmap split of 2026-12-20).

Decisions (session of 2026-12-20; recorded as D168 unless a parallel plan took that number first):

1. **Split and versions:** four serial plans, one contract minor each: library types and views 1.3.0 (this plan),
   metadata and catalogue 1.4.0, request backends and media managers 1.5.0, import and feed sources with user-scoped
   secrets 1.6.0. The notification transport is not part of M8 (it comes with e-mail and push; ADDONS.md 1.1 moves
   it to 1.2). First-party legacy `/api/v1` paths in `openapi.json` move to the video/youtube first-party addon plan.
   Amends D161 (7): addon notification kinds, `INotificationPublisher` for addons, addon translations, the 9.2 rows of
   library types and the item writer come with this plan.
2. **Built-ins implement the contract:** `Snugshelf.LibraryTypes.Video` references `Snugshelf.Addons.Abstractions`
   and its four types implement the contract's library type interface (kinds, parser, identity impact, settings
   validation); the host's video, shelf and YouTube view builders implement `IViewContributor`. A single host adapter
   turns every contract library type, built-in or addon, into the core's `ILibraryTypeHandler` view, and a single
   dispatch serves every view contribution. Core notification kinds and the YouTube notification details stay core
   until the YouTube addon plan. Rejected: built-ins on the core interfaces with an adapter for addons only.
3. **Names stay:** built-in contributions keep today's names, routes and stored values (`movies`, `youtube-video`,
   `library/{id}` of a YouTube library, the settings tab `youtube`); the first-party addon plans rename and migrate.
4. **Library type names and item kinds are not prefixed** (ADDONS.md 3, D165 (6)): `Library.Type` and `Item.Kind`
   keep plain names; a name already registered (built-in, or by an earlier addon in id order) refuses the later addon,
   a kind with a different descriptor too. Other contributed keys are prefixed: navigation keys
   `addon:<addonId>:<key>`, settings tab keys `addon:<addonId>:<key>` with route `addon/<addonId>/settings/<key>`,
   library tabs as sub-route `addon/<addonId>/<key>` below `library/{id}`, notification kinds `<addonId>:<name>`,
   addon section ids `<addonId>:<name>`.
5. **Per start, views at once:** library types and kinds are fixed at the end of start step 8a. A library type whose
   addon is disabled while the server runs stays registered until the next start (scanned, listed); its item and
   library views and every other view contribution of that addon follow `IAddonAvailability` immediately, and its
   libraries' `item/{id}` and `library/{id}` fall back to the core default views until the restart.
6. **`ItemKind` in `openapi.json` becomes an open string** (static description naming the first-party kinds); clients
   tolerate unknown kinds. Amends D165 "Storage and API" and answers its three open points (registration through the
   contract, per-start reaction to enable and disable, first-party kinds in the export as description text). One
   deliberate `openapi:breaking` change with its lines in `docs/api/breaking-allowed.txt`.
7. **The current WebUI learns library types:** `listLibraryTypes` (policy `api`) lists every registered type with its
   localized name and capabilities; the admin dialog offers every type, WebUI gates by type name become capability
   checks. The WebUI keeps one fixed list of types it has pages for (movies, shows, clips, youtube); libraries of
   other types are left out of the sidebar, the home carousel choice, the library tabs and WebUI item lists, and a
   direct link shows "only available in an app"; admins manage them on the library admin page.
8. **The scanner stays the only item writer:** a library type parses a path into the contract's parse result; an
   addon never writes items. A parse result is a single `standalone` level, or `series` > `series-group` >
   `series-entry`; any other chain is a scan error for that file.
9. **Notification rows and prefs of an unregistered kind** (its addon disabled or missing) stay stored, are not listed
   and do not count as unread; stored prefs keep such kinds unchanged; everything reappears when the addon is back.
10. **Wider keys:** `UserNotification.Kind` grows from 32 to 200 characters, the sidebar order key limit from 100 to
    200, and `User.NotificationPrefs` loses its 2000-character limit so prefixed addon keys fit (migration for both
    providers; `User.SidebarOrder` has no limit already).

## Starting point

`main` at 3ca565d7 (TESTPLAN ticks after the neutral core tables, D167; origin/main pipeline green). Contract 1.2.0
(`ContractInfo.Version`). Inventory of 2026-12-20:

- Library types: `ILibraryTypeHandler` (`src/Snugshelf.Core/Libraries/ILibraryTypeHandler.cs`), registered as DI
  singletons in `src/Snugshelf.LibraryTypes.Video/VideoLibrariesModule.cs` with the `ISettingsValidator`s for anime
  and clip settings; `MetadataSettingsValidator` is core. Ten consumers inject `IEnumerable<ILibraryTypeHandler>`
  (`ItemKindRegistry`, `LibraryScanner`, `ItemService`, `MetadataRefresher`, `LibraryService`, `ScanRequests`,
  `JobEndpoints`, `LibraryScanEndpoints`, `ArrLibraryFolders`, `ArrDependentRules`), plus `LibraryContentKinds.Map`.
  `IItemKinds` (`ItemKindRegistry`, descriptor without engine) is a singleton resolved in `UseSnugshelf`, before the
  addon loader (start step 8a in `Startup/StartupSequence.cs`); its OpenAPI enum `ItemKind` is built from it. The
  scanner writes `Item` rows itself and fails a library of an unknown type with `scan.type_unknown`.
- Views: internal seams `IViewRoute`, `IItemViewBuilder`, `ILibraryViewBuilder` (D163); the URL guard
  (`Views/Engine/ViewUrlGuard.cs`, `ApiOperationIndex`) accepts only named host operations; addon endpoints have no
  operation name and are excluded from the host OpenAPI; settings tabs and root navigation hard-wired.
- Notifications: `NotificationKinds.All`, `NotificationPrefsJson` (drops unknown kinds), `INotificationPublisher`,
  `INotificationDetailSource`; `UserNotification.Kind` max 32; hard-wired kind switches in the view enrichment.
- Texts and problems: server texts embedded from `Localization/Texts/<lang>/<area>.json`; addon problems pass the
  addon's `detail` (absent when the addon gives none), `title` = reason phrase.
- WebUI: type-name gates in `ui/libraries.ts`, `pages/libraries.tsx`, `livetv/clips/`, `livetv/fillers/` (open to
  every signed-in user), `browse/gridState.ts`, `browse/LibraryNav.tsx`, `cleanup/ruleForm.ts`, `library/LibraryTabs.tsx`,
  `library/LibraryBrowseTab.tsx`, `library/anime.ts`, `library/libraryHome.ts`; Discover categories in
  `discover/discover.ts` are not library types.

## Scope

1. **Contract 1.3.0** (additive; `ContractInfo.Version` and assembly version 1.3.0): namespace `LibraryTypes`
   (`ILibraryType`, `KindDescriptor` with name, role, flags, content kind and engine; `ParsedPath`, `ParsedLevel`,
   identity impact, `SettingsProblem`; `AddLibraryType<T>(name)`); namespace `ViewContributions` (`IViewContributor`,
   `AddonViewRequest` with viewer, user id, `AdminView` = admin user and admin-capable catalogue, language, format,
   route, values, query, and for item and library views the `getItem`/`getLibrary` JSON the host already loaded;
   slots `item/{id}` `after-header`, `after-actions`, `after-children`, `end`, `library/{id}` tab, `search` result
   section, `settings` tab, `root` navigation; the `home` slot of ADDONS.md 5.1 stays `AddHomeHub` (contract 1.0.0)
   and the `notifications` slot is served by notification kinds; builder methods for routes, item views of own kinds, library views of
   own types, slot sections, navigation entries, settings tabs); namespace `Notifications`
   (`AddNotificationKind<T>(name)`, details interface, `IAddonNotifications`); namespace `Texts` (`IAddonTexts`,
   `translations/<lang>.json` with ICU strings); named addon endpoints (optional operation name, operation id
   `<addonId>:<name>`; only named endpoints may appear in views); checked manifest keys `libraryTypes`, `routes`,
   `slots`, `navigation`, `settingsTabs`, `notificationKinds`, `engines`.
2. **Loader:** stage and validate the new registrations (name rules, collisions with live built-in names and earlier
   addons, kinds only on own types, valid role chains possible, engine on every playable kind and none on containers,
   every engine in `contributes.engines`, views only for own kinds and types, an `en` label per library type);
   translations parsed at load (an invalid file refuses the addon).
3. **Library type registry:** a core registry fed by one host adapter over contract library types (built-in and
   addon), frozen right after step 8a (built-in conflict ends the start with a named exit code); `IItemKinds` reads
   the frozen registry (members throw before the freeze); every `IEnumerable<ILibraryTypeHandler>` consumer and
   `LibraryContentKinds.Map` use the registry; the core kind descriptor gains the engine; type-owned settings
   validation through the type. `GET /api/v1/library-types` (`listLibraryTypes`, policy `api`).
4. **9.2 rows of library types** (ADDONS.md 9.2 rows 1, 2 and 7; type not registered at this start): libraries stay;
   non-admin viewers drop them from `ItemViewer.LibraryIds` (every list, root and view follows; `getLibrary` 404,
   items 404); admins see them with `typeAvailable: false`; manual scan, refresh and trickplay answer 409
   `library.type_unavailable`; scheduled, watcher, nightly and queued `scan`, `metadata-refresh` and `trickplay` jobs
   on them succeed without work (result counter `typeUnavailable`); armed deletion rules touching such a library go
   to DryRun with notice `cleanup.rule.library_type_unavailable` (and stay there after the addon is back, D145 (4));
   Live TV channels whose fillers come only from such libraries run without fillers with notice
   `livetv.fillers_unavailable`. Checked at each start.
5. **Views:** contract dispatch replaces `IItemViewBuilder`/`ILibraryViewBuilder`; built-in builders and the YouTube
   settings tab become built-in contributions with unchanged documents; the core default item view takes the play
   engine from the kind; addon routes, slots, navigation entries and settings tabs (core first, then by addon id and
   registration order); the URL guard accepts a named operation of the content's own addon (enabled) besides host
   operations; one availability snapshot per view request; a 5 s limit per contribution call (a slot section that
   fails or times out is left out, a route answers 500 `server.internal_error` with the addon id); a client event on
   `setAddonEnabled` marks `root` stale.
6. **Notification kinds:** a registry of core and addon kinds replaces `NotificationKinds.All` (prefs, publisher,
   list, unread count, export, enrichment, settings view); addon kinds publish through `IAddonNotifications`; the raw
   list gains an additive `text` (the localized line from the same formatter as `labels.text`); decision 9.
7. **Localized addon problems:** a missing `detail` of an addon problem comes from its `problems.<code>` translation in
   the request language, falling back to `en`; without one `detail` stays absent.
8. **Migration** `WiderAddonKeys` (both providers, decision 10), DATA_MODEL rows.
9. **WebUI** per decision 7, generic rendering of addon notification kinds (`text`, target link) and of the prefs
   list, texts de/en for the new codes, design sync for the changed screens.
10. **Fixture addon** `tests/Snugshelf.Addons.Fixtures.Library` (`org.example.books`): library type `books` with
    `book-series` (`series`), `book-volume` (`series-group`), `book` (`series-entry`, engine `page-reader`) and
    `booklet` (`standalone`, engine `page-reader`); parser, setting validation, item and library views with a tab,
    a route, slot sections in every slot, a navigation entry, a settings tab, a notification kind, translations de/en,
    a problem code, named endpoints; Humanizer.Core 2.14.1 so it loads next to `Fixtures.Old`.
11. **Docs:** ADDONS.md, VIEWS.md, ARCHITECTURE, DATA_MODEL, D168, `breaking-allowed.txt`, TESTPLAN (by-hand check
    and mixed states), the CLAUDE.md files of the touched units.

## Out of scope

- Metadata and catalogue providers (1.4.0), request backends and media managers (1.5.0), import and feed sources and
  user-scoped secrets (1.6.0), the notification transport.
- Moving code into first-party packages, renaming built-in names or stored values, the first-party 9.2 rows (video,
  YouTube), first-party legacy paths in `openapi.json`, moving core notification kinds or the YouTube details onto
  the contract: first-party addon plans.
- Addon installation and updates, settings forms, server-localized problem details for core codes, applying CSP
  sources, the WebUI rebuild and WebUI pages for addon library types.
- Backlog items (failed-request duplicates, PostgresFixture, no TVDB id, 4K versions, hide YouTube subscriptions).

## Acceptance criteria

- [x] `ContractInfo.Version` and the assembly version are 1.3.0; `BaselineTests` and the architecture tests are green;
      the abstractions assembly gained no package reference; `Snugshelf.LibraryTypes.Video` references it (layering
      rule updated).
- [x] The four built-in library types are contract `ILibraryType` implementations reached through the same adapter as
      addon types; no consumer injects `IEnumerable<ILibraryTypeHandler>`; `IItemViewBuilder` and
      `ILibraryViewBuilder` are gone; `NotificationKinds.All` is no longer the list of valid kinds (source scan test
      with a negative control); every existing test suite is green, and the documents of every built-in view are
      unchanged in all four test catalogues (golden fixtures committed before wave 2), except the deliberate additive
      `text` field of the notification list in `notifications.json` (views pass the request language, D168 (c)).
- [x] The registry is frozen before step 9: a slot-12 start-up step sees the addon's kinds; access before the freeze
      throws; a built-in descriptor conflict ends the start with the named exit code (tests).
- [x] With `Fixtures.Library` loaded: a `books` library created over the API and scanned has one `book-series`, one
      `book-volume` with two `book` entries (index 1 and 2) and one `booklet`; an invalid chain from the parser is a
      scan error for that file only; `item/{id}`, the library view and its tab, the addon route, a section in every
      slot, the navigation entry and the settings tab resolve for a primitive-only catalogue, and every `source.url`,
      `call` and `submit` URL is a documented host operation or a named endpoint of the same addon (host tests); a
      section pointing at another addon's endpoint is removed; an admin with `admin: false` gets no admin section.
- [x] `Fixtures.Library` loads next to `Fixtures.Old` with a conflicting Humanizer.Core version, both work (test).
- [x] Each refuses exactly the later addon and the server starts (tests): library type name of a built-in or an
      earlier addon, kind with a different descriptor, kind on another addon's type, playable kind without engine or
      engine missing from `contributes.engines`, container kind with an engine, kinds that cannot form a valid chain,
      route shape, navigation key or settings tab key taken, registration missing from `contributes`, invalid
      translation file, library type without an `en` label.
- [x] With `Fixtures.Library` disabled (host tests per row): for a non-admin every library-returning operation and
      the root leave its libraries out, `getLibrary` and its items answer 404; admins see `typeAvailable: false`;
      manual scan, refresh and trickplay answer 409 `library.type_unavailable`; a scheduled scan job succeeds with
      `typeUnavailable` 1; an armed rule on it is in DryRun with notice `cleanup.rule.library_type_unavailable`; a
      channel with fillers only from it runs without fillers and `livetv.fillers_unavailable` names it; its
      notifications are not listed or counted, a pref change of a core kind keeps the addon kind off, and both are
      back after enabling.
- [x] Disabled while running: its routes answer 404, its slot sections, navigation entries and settings tab are gone,
      `item/{id}` of its items is the core default with the kind's engine, and a `root`-stale client event was sent
      (test, no restart).
- [x] `listLibraryTypes` answers built-in and addon types with labels in de and en and capabilities, also for a
      non-admin (test); `ItemKind` is an open string in `docs/api/openapi.json`; `npm run api:check` green; the
      `openapi:breaking` lines are in `docs/api/breaking-allowed.txt` and
      `CI_COMMIT_BEFORE_SHA=3ca565d7 node tools/ci/openapi-breaking.mjs parent` (oasdiff 1.43.0) reports only them.
- [x] Addon notification kind: published through `IAddonNotifications`, switched off by prefs, listed with `text` in
      de and en, hidden when its item target is invisible to the user; an unregistered kind is refused by the
      publisher (tests).
- [x] An addon problem without `detail` answers its translation in de and en and `en` for another language; without
      a translation `detail` is absent (test).
- [x] Migration `WiderAddonKeys` on both providers: a notification of kind with a 100-character addon id and a
      64-character name, a sidebar key of 172 characters and prefs with twenty such kinds are stored and read back on
      Postgres and SQLite (test); migrations check green.
- [x] WebUI: the library dialog offers the `listLibraryTypes` types; gates use capabilities, the only library type
      literals left in `web/src` are the drawable-types list, YouTube code and Discover categories (unit test
      scanning `web/src` with a negative control); libraries of other types are hidden outside the admin page and a direct link shows the app
      hint; the admin marker and addon notifications render; lint, typecheck, unit tests and the affected E2E specs
      green; design synced.
- [x] Docs of scope 11 updated, D168 recorded, CLAUDE.md files within budget.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the plan branch; the touched IntegrationTests classes
      green on SQLite and on Postgres (`SNUGSHELF_TEST_PG` on the Docker host).

## Post-merge checks

- The origin/main pipeline after the developer's push is green (qualified CI, including `openapi:breaking` in its
  `release` mode against the newest tag).

## Open questions

None.
