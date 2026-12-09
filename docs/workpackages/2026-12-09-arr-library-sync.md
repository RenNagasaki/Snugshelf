# Requests A: *arr library sync

Implementation plan: [2026-12-09-arr-library-sync](../plans/2026-12-09-arr-library-sync.md)

## Goal

Discover and the request flow know which titles Sonarr/Radarr already hold. A title (or a season) that an instance
monitors or has complete is no longer offered for request in that quality, also when another request tool (for example
Seerr) or an operator added it directly in *arr. Without it, users request titles that are already on their way or on the
shelf, and the request turns into a duplicate *arr write (search, monitor) or a confusing 409 only after the dialog.

## Starting point

- D146: the quality state of a title (`none`, `partial`, `requested`, `downloading`, `available`) comes from local
  versions in visible libraries and from open Snugshelf requests only (`Core/Requests/RequestAvailability.Of`,
  `Metadata/Discover/DiscoverStates`, `LocalTitles`). The *arr side is read only for `Sent` requests (`RequestSync`,
  bulk entry list and queue per instance with `Sent` requests).
- D145: request targets (`ArrRequestTarget`: instance, quality `Is4K`, quality profile, anime profile) and the bulk entry
  list per instance (`ArrEntryLoader.LoadResourcesAsync`: Radarr `GET /movie` with `hasFile`, `monitored`, `tmdbId`,
  `qualityProfileId`; Sonarr `GET /series` with `tvdbId`, `tmdbId`, `monitored`, seasons with `monitored` and statistics).
- The create flow (`Integrations/Requests/RequestService`) refuses duplicates only against open Snugshelf requests and local
  presence; the webhook triggers the request sync on `Grab` and `Download` only.

## Scope

- New table `ArrLibraryEntry` (both providers, migration `AddArrLibraryEntries` via `tools/add-migration.sh`): one row per
  held *arr entry (instance, entry id, kind, TMDB id, TVDB id, quality profile id, held season numbers for shows,
  `SyncedAt`). FK to the instance `CASCADE`; no item or user reference, so no purge, merge, user-deletion or export part.
- "Held" (the one term for the rule): a movie is held when it is monitored or has a file. A season is held when series and
  season are monitored, or when it is complete: `totalEpisodeCount > 0` and `episodeFileCount >= totalEpisodeCount`
  (field checked against Sonarr `develop`, D34). A show is held when at least one season is. Unheld entries get no row.
- The library sync (timer `arr-library-sync`, module hosted timer in `Integrations/Sync`, D54): first run at once after
  start, then every 15 minutes, and after webhook bursts (15 s quiet, at most 1 min) of `MovieAdded`, `SeriesAdd`,
  `Download`, `MovieDelete`, `SeriesDelete`, `MovieFileDelete`, `EpisodeFileDelete`, and after a request-target change. Per instance with at least one request
  target one bulk call; rows diffed by (instance, entry id) in one transaction per instance. A failing instance keeps its
  rows; an instance deleted during a run is skipped; rows of instances without targets are deleted.
- Staleness: rows whose `SyncedAt` is older than 24 h are ignored on read. A change of an instance that affects ownership
  (base URL, path mappings, D145 `IArrInstanceChangeParticipant`) deletes its rows in the same transaction.
- Quality of a row, derived on read from the instance's request targets and requests (a target change needs no resync):
  a single-quality instance gives that quality; on a shared instance a row is 4K when its profile is the quality or anime
  profile of a 4K target there, or the profile of a `Sent`/`Available` 4K request on that instance; a profile used by a
  standard and a 4K target counts as 4K; otherwise standard. Rows of instances without targets are never read.
- Availability: a held row of a quality counts like an open request of that quality (`requested`; per season only the
  held seasons; like an open request it beats local `partial`); a queue record of a held entry shows `downloading` with
  progress. `available`/`partial` stay bound to local versions the viewer can see. No new API value or field (D147).
- Matching: cards match by TMDB id; the detail and the create flow by TMDB id or TVDB id. Held season numbers are Sonarr
  numbers (documented limit, like `media_request.season_unknown`).
- Queue: the request sync reads the queue for instances with `Sent` requests or held rows, also when no request is open;
  the download store keeps both.
- Create flow: a movie present locally stays `already_available`; otherwise held in the requested quality -> 409
  `media_request.duplicate`. Shows: held seasons drop after present seasons, like open requests. On a shared instance a
  title held as 4K makes a standard request `already_available` (extends `HeldIn4KAsync`, create, approve, retry). Other
  approve/retry/resend behaviour unchanged.
- Webhook setup text: the existing locale values `stepTriggers` (de, en) and the webhook endpoint summary name the needed
  triggers (On Grab, On Import, On Rename, On Delete incl. file deletes, On Movie Added / On Series Add). No new key.
- Decision D148 (amends D146 point 6); docs listed in the plan.

## Out of scope

- New WebUI strings or components (only the existing `stepTriggers` values change). Packages B to G of the backlog.
- Writing to *arr, importing Seerr requests, user attribution of entries added elsewhere.
- `available` from an *arr file without a visible local version.
- An admin notice for a failing library sync, settings for the interval, a per-instance switch.
- Deriving 4K from profiles that no target or request names (documented limit).
- jellyfin-ffmpeg cache, backlog flakes, splitting `web/CLAUDE.md`.

## Acceptance criteria

- [ ] `ArrLibraryEntry` with migrations for both providers from `tools/add-migration.sh`; migrations check green; deleting an
  instance removes its rows (host test, both providers).
- [ ] Held rule: fixtures give exactly the expected rows: movie monitored without file -> row; unmonitored with file -> row;
  neither -> none; series season 1 complete -> held; season 2 monitored -> held; season 3 neither -> not; unmonitored
  season with 1 of 10 files -> not held; series unmonitored with only a monitored season and no files -> no row (unit tests).
- [ ] The sync calls every instance with a target and no instance without one, keeps rows of a failing instance, skips an
  instance deleted between load and write, deletes rows of instances without targets (host tests, both providers,
  request counts asserted).
- [ ] An ownership-affecting instance change deletes its rows; rows older than 24 h are ignored on read (tests).
- [ ] Each of the seven webhook events of a known instance triggers a library sync run (test).
- [ ] Quality derivation: single standard, single 4K, shared + 4K profile, shared + 4K anime profile, shared + profile of a
  sent 4K request, profile on both targets -> 4K, shared + other profile -> standard (unit tests).
- [ ] Without any Snugshelf request, a held entry in the queue appears in `IRequestDownloads` with its progress after one
  request-sync run and disappears when its row is gone (host test, both providers).
- [ ] Discover card and detail: held movie -> `requested`; held entry in the queue -> `downloading` with progress; visible
  local version -> `available`; complete in *arr without visible version -> `requested`; per season only held seasons;
  detail matches a row without TMDB id by TVDB id (host tests, both providers).
- [ ] `POST /requests`: movie present locally and held -> 409 `already_available`; held only -> 409 `duplicate` with no
  *arr call; show with season 1 held, request [1,2] -> creates [2]; all held -> 409 `duplicate`; standard held does not
  block 4K; shared instance with the title held as 4K -> standard request 409 `already_available` (host tests).
- [ ] Watchlist with 1,200 wishes on SQLite answers 200 with correct states (id lists chunked at 500).
- [ ] `A_discover_page_of_30_titles_runs_as_many_queries_as_a_page_of_3` green with held rows for titles without local versions.
- [ ] `Snugshelf.IntegrationTests` namespaces `Arr`, `Requests` and `DiscoverTests` green on the merged plan tree, both
  providers (Docker context `docker-host`; otherwise reported as not run and the criterion stays open).
- [ ] Docs: D148, D146 marked "amended by D148", REQUESTS, DATA_MODEL, `docs/README.md`, ARCHITECTURE section 5 webhook
  paragraph, TESTPLAN section 15, module CLAUDE.md files, endpoint descriptions, `docs/api/openapi.json` (`npm run
  api:check` green); no environment names in public docs.
- [ ] `VERIFY_LEVEL=quick node .claude/verify.js` green on the plan branch.

## Post-merge checks

- origin/main pipeline green after the developer's push (qualified CI), including both provider test jobs.
- On `:edge`: migration `AddArrLibraryEntries` applied; webhook set up with the listed triggers; a movie added in Radarr by
  another tool shows `requested` in Discover within about a minute (webhook) or 15 minutes (timer), and its request answers
  `duplicate`; TESTPLAN items ticked only when run.

## Open questions

None.

