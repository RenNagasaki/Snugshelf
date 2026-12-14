# Spec: server-driven views and addon architecture

Implementation plan: [2026-12-14-server-driven-views-addons](../plans/2026-12-14-server-driven-views-addons.md)

## Goal

Fix the contract that M8 and every later client builds on, as binding documents before any code: the declarative
view description of D158 (6) over `/api/v1`, the building block and engine catalogue a client reports, fallbacks,
versioning and the covered views, together with the addon architecture that lets first-party and third-party addons
(including library types of their own) contribute backend functions, views, settings forms and translations without
an app update. The result is a new decision row (next free number, expected D159), two feature documents
(`docs/features/VIEWS.md`, `docs/features/ADDONS.md`), the changed architecture principles and a refined M8 milestone
whose remaining tasks can each be planned on their own.

## Starting point

- D158 (2026-12-14): one SwiftUI app for iOS, iPadOS, macOS and tvOS draws server-driven views with built-in native
  blocks; the client reports its catalogue of blocks and engines with versions; the server sends a fallback for
  anything unknown; sign-in (device code), player and readers are native engines; no executable code is ever loaded
  (App Store guideline 2.5.2); tvOS has no WebKit; the WebUI is later rebuilt on the same description; no admin area
  in the Apple app. Android follows later on the same description.
- D147: Apple apps never show download state and never name Sonarr/Radarr; today the app is meant to map the states
  itself, the raw API keeps delivering them.
- D157: `updatedSince`, `Snugshelf-Sync-Point`, 410 `sync.reset_required`, `GET /items/ids`, ETags on every JSON `GET`
  with signed image URLs (`ImageEtag.OkOrNotModified`), `POST /images/sign`, `oasdiff` job `openapi:breaking` with
  `docs/api/breaking-allowed.txt`.
- Core rules (`src/CLAUDE.md`): API-first (no WebUI-only endpoints), library types only through
  `ILibraryTypeHandler`, import sources only through `IWatchHistorySource`, the core knows no type- or source-specific
  terms, D16 product not homelab, both DB providers.
- `docs/ARCHITECTURE.md` section 1 lists "a plugin runtime for third-party code" under "Not intended"; section 12
  sketches a larger `ILibraryTypeHandler` (kinds, parser, providers, playback strategy, cleanup scopes) than the
  current interface (`src/Snugshelf.Core/Libraries/ILibraryTypeHandler.cs`: type name, identity impact, `ParsePath`,
  `ArrKind`, `HasFolders`, `HasItems`). Section "No server rendering of UI logic" says the API delivers sorting,
  filters, hubs and banners ready.
- Extension points today: `IHomeHub` (`src/Snugshelf.Data/Home/IHomeHub.cs`, item ids only, title key
  `browse.hubs.<key>` translated by the client), D63 steps (`IHousekeepingStep`, `IRestoreFollowUpStep`,
  `IStartupStep`), `IItemPurgeParticipant`/`IItemMergeParticipant`, `IUserDeletionStep`, job handlers per module.
  Modules register through DI in the host.
- Module tables that do not fit "core storage only": YouTube (`YouTubeChannel`, `YouTubeFollow`, `YouTubeVideo`,
  `YouTubeVideoState`) and Sonarr/Radarr (`ArrInstance`, `ArrRequestTarget`, `ArrLibraryEntry`,
  `ArrUnmonitorPending`, plus the *arr columns of `MediaRequest`); the import tables are largely source-neutral already.
- ROADMAP: new milestone M8 "Server-driven views and addons" (2026-12-14) with four tasks; the Apple app, the WebUI
  rebuild and Android are under "Afterwards" after M8.

### Decisions taken with the developer for this plan (2026-12-14)

1. This plan delivers spec and decision only; server views, the addon loader and the module refactor are follow-up
   plans (M8 tasks).
2. Third-party addons run **in-process** as .NET assemblies; ARCHITECTURE section 1 changes accordingly.
3. Texts in view descriptions are **localized by the server** (user language, then `Accept-Language`); addons ship
   their translations. Clients translate only their native engines.
4. Data is **hybrid**: a description carries the first page of each section inline plus a source URL on an existing
   `/api/v1` endpoint for paging, refresh, `ETag` and `updatedSince`.
5. Covered views: home, libraries with their tabs (Start, Stoebern, Regal, Kollektionen, Genres), detail pages,
   search, the user's own settings, requests and Discover, notifications (including recommendations and reviews),
   persons, playlists, watchlist, own history, the Live TV guide and channel list, and the YouTube pages. Never admin
   views in the Apple app.
6. Roadmap: one milestone M8 before the Apple app.
7. Catalogue: **semantic blocks** (native look and focus per platform) over a small set of **primitives** that every
   client must support and that the server falls back to.
8. Addon admin settings use the **same description format** (form blocks), served only to clients that report the
   admin capability (the WebUI), never to the Apple app.
9. Addons store data **only in core structures**: items, versions, files, streams, `Item.ExtraJson`,
   `Library.Settings` and a core-managed JSON store per addon; no addon migrations.
10. Installation: from the config volume **and** by the admin in the WebUI from a package URL or a repository; the
    repository path also delivers updates.
11. First-party modules stay in the image, use **only** the addon contract and can be disabled one by one.
12. The server applies a **store policy** the client reports (`apple`): views then omit download state and *arr
    names; the raw API stays as in D147; D147 gets this addition.
13. Existing module tables (YouTube, *arr) move to **neutral core tables per extension point** that the addon fills;
    the migration belongs to the refactor plan.

## Scope

`docs/features/VIEWS.md` (new) settles at least:

- **Format:** document shape, `formatVersion` (major), how a view is addressed (route form, parameters), the root
  navigation description (tabs or sidebar entries), sections, blocks, the binding of blocks to typed data models of
  the existing API (item card and friends) instead of free-form data, inline first page plus source (URL, cursor,
  `ETag`, `updatedSince`), signed images (D157), empty and error states.
- **Actions:** a closed set (for example navigate to a route, start an engine, call an `/api/v1` operation then
  refresh named sections, submit a form, open an external link), optimistic state of toggles, what the server returns
  after an action. No expressions, scripts or templates that a client evaluates beyond declared bindings (2.5.2).
- **Live updates:** how SSE events (existing event types) mark sections stale and how the client refreshes them, including `resync` and `server-updated` while a view is open.
- **Catalogue:** block, primitive and engine entries with integer versions and feature flags, plus client
  capabilities (platform family, input model such as focus, touch or pointer, admin capability, store policy);
  how and when a client reports it (registration and reference per request, behaviour after a server restart or an
  app update), caching and `Vary`.
- **Fallbacks:** fallback chains resolved on the server so a client never receives a block or version it did not
  report; the mandatory primitive set; what happens to actions and engines the client lacks (for example the YouTube
  embedded player needs WebKit, which tvOS lacks); store-policy filtering (decision 12).
- **Versioning:** per-block versions, `formatVersion` major and how long older majors stay served, relation to
  `/api/v1`, `oasdiff` and `breaking-allowed.txt` (D157), deprecation path.
- **Localization:** server-side resolution (decision 3), language fallback, plural and number formats, the existing
  wording rules (`docs/sprache.md`) and what happens to the WebUI locale files after its rebuild.
- **Covered views:** every view of decision 5 with its sections, blocks, data sources (existing endpoints) and
  actions; which views exist only for admin-capable clients; the native engines (sign-in by device code, video player
  with decode fallback and libass subtitles, Live TV player, readers later, YouTube embed) and how a view hands over
  to them.
- **Security and visibility:** descriptions go through the same visibility rules as the data (`VisibleItemsFor`),
  never leak admin-only or hidden-library information, rate limits and size limits.
- **WebUI:** how the WebUI reports its catalogue (admin capable, no store policy) so its later rebuild draws the same
  description.
- **Accessibility and appearance:** accessible name and role per block (server-localized), heading structure, focus
  groups and order for tvOS, icon symbols as catalogue entries with a text fallback (icon rule of D153/D156), WCAG 2.2
  AA for the WebUI rebuild, and how a view carries appearance values (accent D116, backdrop D151, avatars, logo).
- **Caching:** the `ETag` of a description covers language, catalogue reference, store policy and the image window
  (D157 (6)); behaviour when an app update changes the catalogue while a cached description is shown; size limits
  with numbers (sections, inline items) against the `api` rate limit.
- **App Store:** why described views of an addon library type are data and not downloaded code under guideline 2.5.2
  (quoted verbatim), the app's responsibility for third-party addon views under guideline 4.7, and user-generated
  content (reviews, recommendation notes) under guideline 1.2 as answered in open question 12.

`docs/features/ADDONS.md` (new) settles at least:

- **Addon kinds and contributions:** library types, metadata providers, request backends, import sources,
  notification transports (M8), and per addon: contributed views and sections, settings forms (decision 8), translations,
  jobs, timers, home hubs, D63 steps, purge/merge participants; the later kinds stay listed as future extension points.
- **Contract:** a separate abstractions assembly with its own semantic version and license (open question 11),
  which types it exposes, which it never exposes (EF model, host internals), compatibility rule between server and
  addon contract versions; the replacement of `ILibraryTypeHandler.ArrKind` and of other *arr or type terms in core
  contracts.
- **Host registries:** for each (lock keys, client event types with their visibility rule and per-type test, domain
  events, security audit kinds, settings, CSP sources, export parts, user deletion steps, start-up slots, health,
  metrics) whether an addon may contribute and how the existing completeness tests cover contributed entries;
  conflicts when two addons claim the same library type name, route or key.
- **Endpoints:** the route form of addon endpoints (for example `/api/v1/addons/{addonId}/...`), policies and rate
  limits, problem codes prefixed with the addon id, how first-party addon endpoints stay in `docs/api/openapi.json`
  and under `openapi:breaking`, how third-party endpoints are described (or not), the `ImageEtag` rule for addon
  `GET`s.
- **Package and manifest:** id, version, contract range, display names per language, contributions, required
  capabilities; package format, integrity (hash, signature or both), the repository index format and the update flow
  (decision 10); install from the volume; enable, disable (decision 11), uninstall and what happens to the data of
  an uninstalled addon.
- **Loading:** in-process (decision 2), load context per addon, start order, failure of one addon (refused, admin
  notice, the server starts without it), restart requirement, dependency conflicts between addons and the host.
- **Storage:** decision 9 in detail: what the per-addon JSON store is (shape, size limits, backup and restore, both
  providers, purge, merge, user deletion and export), its schema version per addon with an addon-owned upgrade step
  and a refusal rule for data written by a newer addon version (D50 analogue), restore with a missing or different
  addon set (D52, D55), whether addon packages are part of the nightly backup, data of disabled and uninstalled
  addons, and the neutral core tables per extension point that replace the module tables and module columns
  (decision 13) as a target design whose migration the refactor plan carries out.
- **First-party modules as addons:** the target cut for the current modules (video library types including YouTube,
  TMDB metadata, Plex import, Sonarr/Radarr request backend, notifications), what stays core (users, auth, libraries,
  items, playback, deletion rules, Live TV, jobs), and for each core feature that uses an addon today (deletion via
  *arr, Live TV fillers from `clips`, Discover, requests, recommendations and persons on TMDB) what it does while the
  addon is disabled (open questions 6 to 8).
- **Trust and security:** an addon runs with full server rights; who may install it, how the WebUI warns, security
  audit entries, what the product promises (D16) about third-party code; package download rules (SSRF, size limit,
  archive path check, `Admin:AllowedNetworks`), atomic installation (an interrupted download, extraction or restart
  never loads a half-installed addon), and the failure of an addon inside a shared transaction (purge, merge, user
  deletion).

Other documents:

- `docs/OPEN_QUESTIONS.md`: the decision row with the binding summary, rejected alternatives and links; D147 and D158
  point to it.
- `docs/OPEN_QUESTIONS.md`: D147, D150 (server-known navigation entries), D152 (seed source of the described home)
  and D158 link the new row, which amends them where needed.
- `docs/ARCHITECTURE.md`: section 1 ("Not intended" no longer excludes third-party code, principle 2 names addons,
  glossary rows addon, module, extension point, block, native engine, catalogue), section 2 (i18n row), section 3
  (abstractions assembly and dependency direction), section 7 (view and catalogue resources, errors, event visibility,
  the UI-logic line), section 9 (settings, backup), section 11 (third-party code, package download, CSP), section 12
  (points to `ADDONS.md` instead of the outdated interface sketch).
- `src/CLAUDE.md`: the core rule on library types and import sources names the addon contract, the API-first rule
  says capabilities select presentation only, change-type rows for a new view or block and an addon contribution.
- `docs/features/DATA_MODEL.md` and `docs/features/DATABASE.md`: pointer rows for the addon store and the target
  tables, the backup and restore rule; `docs/DEPLOYMENT.md`: the addon folder in the volume table and the repository
  setting; `docs/features/LIVE_TV.md`: `clips` ownership (open question 7), guide and channel list as views;
  `docs/features/DELETION_RULES.md`: `DeleteViaArr` while the *arr addon is disabled (open question 6);
  `docs/sprache.md`: server-localized texts and addon translations follow the wording rules.
- `docs/features/REQUESTS.md` "Native apps in an app store": the store-policy addition (decision 12).
- `docs/ROADMAP.md` M8: tasks refined into separately plannable tasks (at least server views, addon contract and
  loader, addon installation and updates, neutral core tables and module refactor, addon settings forms), a waves
  block like M5/M6, the order against Feedback J (still open in M7, adds YouTube tables), a spike on the load context
  (shared abstractions assembly, conflicting package versions) before the loader task, exit criteria set; the
  "Afterwards" lines stay consistent.
- `docs/README.md` index rows for both new documents; root `CLAUDE.md` convention line that `VIEWS.md` and
  `ADDONS.md` are binding for every M8 plan.

## Out of scope

- Any code: no endpoint, no abstractions assembly, no loader, no migration, no WebUI change.
- Apple app code, the WebUI rebuild itself, Android.
- Feedback J, D130, D131.
- The later addon kinds (deletion actions, rule conditions, external sources, subtitle providers, auth, scrobbling,
  home blocks as a generic kind, Live TV sources, metadata export) beyond naming them as future extension points.
- A machine-readable schema file of the description: the server plan exports it into `docs/api/openapi.json` from
  code (API-first, one source of truth).

## Acceptance criteria

- [x] `docs/features/VIEWS.md` exists and has a section for each scope item of VIEWS above (format, actions, live
      updates, catalogue, fallbacks, versioning, localization, covered views, security and visibility, WebUI,
      accessibility and appearance, caching, App Store), each
      with binding rules and no "TBD".
- [x] `VIEWS.md` lists every view of decision 5 and every page open question 13 includes (excluded ones named with the
      reason) with sections, blocks, data source endpoints
      (names of existing `/api/v1` endpoints that exist in `docs/api/openapi.json`, or marked "new" with the M8 task
      that adds it) and actions, and one complete JSON example each for home, a library Regal tab, a movie detail
      page, a view of a third-party library type, the same view resolved for a client that lacks one of its blocks,
      and a requests section under store policy `apple`.
- [x] `VIEWS.md` states for each section with a store-policy-relevant field its source endpoint and how the policy
      applies to it (open question 9), that a reported capability never grants rights, and that an admin signed in to a
      client without the admin capability gets the user view of requests (no `scope=all`, no request targets).
- [x] `VIEWS.md` defines the mandatory primitive set, the initial semantic block list with version 1, the engine list,
      and a fallback for every semantic block that ends in primitives.
- [x] `docs/features/ADDONS.md` exists and has a section for each scope item of ADDONS above (kinds and contributions,
      contract, host registries, endpoints, package and manifest, loading, storage, first-party modules, trust and
      security), each with binding rules and no "TBD".
- [x] `ADDONS.md` maps every current module table named under "Starting point" and every module-specific column,
      enum value and contract member in core tables (list from T2) to its neutral core table or to an existing core
      structure, states for each current module whether it becomes an addon or stays core, and for each core feature
      that uses an addon what it does while the addon is disabled.
- [x] The decision row is in `docs/OPEN_QUESTIONS.md` with decisions 1 to 13 of this work package (as amended by the answers) and the answers to
      the open questions below, rejected alternatives included; the developer approved its text in chat before it was
      written as final.
- [x] `grep` shows that D147, D150, D152 and D158 link the new decision row.
- [x] `docs/ARCHITECTURE.md` sections 1, 2, 3, 7, 9, 11 and 12 match the decision; `grep -n "plugin runtime"`
      finds no exclusion of third-party code any more.
- [x] `src/CLAUDE.md`, `DATA_MODEL.md`, `DATABASE.md`, `DEPLOYMENT.md`, `LIVE_TV.md`, `DELETION_RULES.md` and
      `sprache.md` carry the changes listed under "Other documents".
- [x] `docs/features/REQUESTS.md` "Native apps in an app store" carries the store-policy addition and links the
      decision.
- [x] ROADMAP M8 has at least the five tasks of the scope, each with its own deliverable, a waves block, the Feedback J
      order and the load-context spike; every exit criterion names a test or a measurement; the spec task is ticked.
- [x] `docs/README.md` and the root `CLAUDE.md` link both documents; `wc -c CLAUDE.md` stays at or below 25,000.
- [x] The privacy hook raised nothing on the changed files, and `grep` over them for host names, IP addresses, VM or
      node names, pipeline or job numbers and local paths finds nothing; documents use `example.org` for URLs.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` for exactly the final tree.

## Post-merge checks

- The origin/main pipeline after the developer's push is green (qualified CI), including the privacy gate before the
  mirror job.

## Open questions

Settled with the developer at the start of T3, before any text becomes binding (each answer goes into the decision
row and is recorded with `session-cli decision`). An answer that changes one of decisions 1 to 13 (for example open
question 6 keeping *arr in the core against decision 13, or open question 9 against decision 4 or 12) is written into
the decision row as an amendment of that decision, with the developer's explicit OK:

1. Package integrity for WebUI installs and repository updates: hash pinned in the repository index only, or also a
   publisher signature checked against keys the admin trusts?
2. Repository index: one official repository built in, operator-added repositories, or both?
3. Catalogue registration: kept per device in a core table (survives restarts) or content-addressed in memory with a
   re-register answer after a restart or a `db restore`?
4. tvOS has neither WebKit nor a browser: YouTube pages and trailers (embedded player), the external-link action and
   flows that need a browser (Plex PIN sign-in of the self-import, Google OAuth of the YouTube import): omit, show a
   URL or QR code for another device, or hide?
5. How long an older `formatVersion` major stays served after a new one (fixed number of releases or a date window).
6. Sonarr/Radarr as an addon: does it also contribute the deletion backend (`DeleteViaArr`, ownership by path,
   `inArrMonitored`, webhook, path mapping, `ArrUnmonitorPending`), which moves "deletion actions" and "rule
   conditions" forward from the later kinds, or does the *arr connection stay core and only the request backend
   becomes an addon? What happens to armed `DeleteViaArr` rules while it is disabled (DryRun as D145 (4))?
7. Is library type `clips` core (Live TV fillers depend on it) or part of the video addon, and what does Live TV do
   when it is disabled?
8. Which features stay core when the TMDB addon is disabled: Discover, requests, recommendations, person titles,
   TMDB collections; and where do the items API, hard deletion and age rating (today in `Snugshelf.Metadata`) go?
9. Store policy on section sources (decision 4 against decision 12): raw endpoints also apply the reported store
   policy, section sources point to view-owned paging endpoints, or the Apple app keeps the D147 mapping for paged
   data?
10. Text of bound typed values (availability, age rating, dates, runtimes) and of errors: the server sends formatted
    labels next to typed values, or the client keeps a fixed table for core values and the server labels only addon
    values? Addon error codes: the server-localized problem `detail` shown as is? (Changes ARCHITECTURE "The apps
    localize via the code".) Which mechanism gives plural and number formats on the server (a new dependency must be
    named)?
11. License of the abstractions assembly and the rule for third-party addons: AGPL-3.0 like the server (addons must
    be AGPL-compatible), AGPL with an addon linking exception, or a permissive license for the abstractions only?
12. Reviews and recommendation notes in the Apple app (guideline 1.2, user-generated content): add report and block,
    or omit them under the store policy?
13. Further pages: About (AGPL section 13 source offer, recommended included), Favorites, keep marks, Sections
    (Faecher), the Live TV channel and schedule editors for channel owners, device code approval (`/link`),
    sidebar reorder: covered or excluded?
14. Who hosts a built-in addon repository, if any (no hosted service is intended, ARCHITECTURE section 1), and is
    its URL a setting rather than a literal in tracked files?
