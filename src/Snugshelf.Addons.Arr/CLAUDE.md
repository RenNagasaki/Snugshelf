# CLAUDE.md: first-party addon `snugshelf.arr` (`src/Snugshelf.Addons.Arr`)

Request backends and media managers `sonarr` and `radarr` and the 12 *arr operations of the API (D180). Contract: `src/Snugshelf.Addons.Abstractions/CLAUDE.md`; rules every first-party addon follows (references, packing, lock file): `src/Snugshelf.Addons.Video/CLAUDE.md`. The request workflow, the syncs, the path mapper and the scan debouncer are core: `src/Snugshelf.Integrations/CLAUDE.md`.

## Rules

- References only `Snugshelf.Addons.Abstractions`; contract `>=1.10 <2`; `storeSchemaVersion` 0 (no own store).
- Stored or public names never change (`ArrNames`): addon id, kinds, points, entry, file and quality keys (decimal text), settings JSON, action kinds `unmonitor-movie|-episode|-season|-series` with their payloads and audit detail names. The image before D180 reads the same rows after a rollback.
- **Never** `deleteFiles=true` on `/movie` or `/series` (D20): `deleteFiles=false` is fixed in the path, files go one by one. `moveFiles=false` is always explicit.
- The API key and the webhook secret never appear in a log, an answer, a notice or an exception text.
- Check API and payload fields against the source before changes (D34): `src/Sonarr.Api.V3/openapi.json`, `src/Radarr.Api.V3/openapi.json`, `src/NzbDrone.Core/Notifications/Webhook/` of both repositories.
- **Time (`ArrBudget`):** every call the host waits for ends shortly before its limit (`ServiceCallLimits` in the host): work 105 s of 2 min, dates 14 of 15 min, coverage and advanced options 14 of 15 s; one HTTP call at most 100 s, body included. An end of the budget is `ArrErrors.Unreachable`, so a slow *arr is an outage and never `addon.handler_failed`. The operations have no budget.
- One budget covers one whole member call, not each HTTP call. Instances of a kind are asked at the same time, so a dead one does not use up the time of the others.
- After a send that ran out of time, one last look (`RunInRestAsync`, up to 1 s before the host's limit) finds out whether *arr added the entry after all. A delete *arr carried out after the limit is a 404 on the next try and counts as done.
- A body that is not the expected JSON, also with wrong types or `null` in lists, is an outage, never an exception.
- Singletons of the addon are registered before `AddMediaManager`/`AddRequestBackend`: the host reads their static members from a scope at load.

## Layout

| Folder | Holds |
|---|---|
| `Client/` | `ArrApi` (the only HTTP access, named client `arr`), `ArrBudget`, `ArrConnections`, `ArrEntryLoader` (one bulk list per instance; Sonarr episode files per series on demand), `ArrPathMapper` and `LocalPaths` (copies of the core rules, an addon cannot reference them), `ArrLibraryFolders` (`IAddonServices.ListLibrariesAsync`), settings JSON, target validation |
| `Manager/` | `ArrMediaManager` (one per kind), ownership (`ArrOwnershipService`, snapshot, pure rules in `ArrOwnershipResolver`), entry files, unmonitor and entry removal (`ArrMediaManagerEntries`, `ArrServiceCalls`), `ArrDateAdded` |
| `Requests/` | `ArrRequestBackend` (one per kind), `ArrRequestSender`, holdings and their rules (`ArrHoldings`, `ArrLibraryRules`), `ArrRequestSyncRules`, `RequestTagLabel`, failure codes `ArrSendFailures` |
| `Operations/` | the handlers of the 12 operations; the host declares them in `Server/Api/Arr/ArrLegacyEndpoints` with schemas (`ArrSchemas`) and codes (`ArrProblemCodes`) |

## Ownership and deletion

- One snapshot per content kind: one bulk call per instance; an error or an unreadable key makes it incomplete, then nothing is deleted. Rules: exact file match, else the deepest mapped entry path; `Owned`, `None`, `Ambiguous`, `Unknown`. Sonarr episode files are loaded only for queries whose candidates are at least two series, once per (instance, series); a failed load turns `Ambiguous` into `Unknown`. Not thread-safe per snapshot.
- Coverage: the instances whose mapped root folder lies under or above a library folder of the kind.
- PUT bodies are the raw `JsonObject` read before with only `monitored` changed, so unknown fields and all seasons stay. An unknown season ends without a PUT, an empty episode list without a request. A 404 on a delete or an entry removal counts as done.
- Checked against `develop` on 2026-11-25 (Radarr `131bf15254`, Sonarr `03f822c782`): `DELETE moviefile/{id}`, `PUT movie/{id}`, `DELETE movie/{id}?deleteFiles=&addImportExclusion=`, `DELETE episodefile/{id}`, `PUT episode/monitor`, `PUT series/{id}`, `DELETE series/{id}?deleteFiles=&addImportListExclusion=`.

## Added dates (`ArrDateAdded`)

- Radarr one `GET /movie`; Sonarr `GET /series` and one `GET /episodefile?seriesId=` per series with files under a given folder, 4 at once (without `seriesId` Sonarr answers 400). Per path the earliest date any instance reports.
- An instance that fails contributes nothing and holds nothing back. One whose time ends contributes its finished series; a path below the folder of a series it did not finish stays without a date, and the next lookup starts with the series not reached (kept in memory only).

## Requests

- **`ArrRequestSender`** (used only by `ArrRequestBackend`): loads the target's instance and the profiles of the standard targets on it, then per kind: existing entry first (Radarr `GET movie?tmdbId=`, Sonarr `GET series?tvdbId=`), so a repeat never posts twice. Radarr existing: `PUT movie/editor` (`movieIds`, `monitored: true`; `qualityProfileId` + `moveFiles: false` only when a 4K request finds the entry on a standard target's profile of the same instance, never downward), then `MoviesSearch` when `SearchOnAdd`. Radarr new: `GET movie/lookup/tmdb`, `POST movie` = lookup resource without `id` plus `qualityProfileId`, `rootFolderPath`, `tags`, `minimumAvailability`, `monitored`, `addOptions.searchForMovie`. Sonarr existing: unknown season -> `season_unknown` before any write; `PUT series/editor` only for the 4K raise or the user tag (never `seriesType`); `POST seasonpass` with only the requested seasons and no `monitoringOptions`; `GET episode?seriesId=` + `PUT episode/monitor` for the unmonitored episodes of the requested seasons; `SeasonSearch` per newly monitored season (every requested one after a 4K raise). Sonarr new: `GET series/lookup?term=tvdb:`, `POST series` with the lookup seasons flagged, `seasonFolder`, `seriesType` (anime when `IsAnime`), `addOptions` without `monitor` (`ignoreEpisodesWithFiles: true`, `searchForMissingEpisodes = SearchOnAdd`). Anime uses the target's anime profile, root and tags unless the request carries an override. User tag: `RequestTagLabel`, `GET tag` once per send, exact label case-insensitive, else `POST tag`; existing entries get it via the editor with `applyTags: add`. A POST that ends unreachable looks the entry up once more (timeout after create). 4xx -> `refused` (400 message from the validation errors), everything else -> `unreachable`. `addOptions` never names `monitor`: `none` would unmonitor every season.
- Failure codes `unreachable`, `refused`, `season_unknown`, `instance_gone`; the host stores them as `snugshelf.arr.<code>`. Requests failed before D180 keep `media_request.arr_*`; the codes the core sync writes itself (`arr_entry_gone`, `arr_instance_gone`) stay in the core.
- A refused override is `overrides_invalid` with field and text variant; its texts are in `translations/`.
- A target holds no language profile (`languageprofile` is deprecated in Sonarr v4). User-visible rules: `docs/features/REQUESTS.md` "Sending to Sonarr/Radarr".
- **Spec state:** checked 2026-12-07 against `openapi.json` and the controllers/services, branch `develop` (Radarr `68dd818a7a`, Sonarr `5c6c271fda`). Radarr: `GET /api/v3/movie/lookup/tmdb?tmdbId=` (one `MovieResource`), `POST /api/v3/movie` (201), `PUT /api/v3/movie/editor` (`MovieEditorResource`; `MovieEditorController` applies only `monitored`/`qualityProfileId`/`minimumAvailability` with a value, `rootFolderPath` when not blank, `tags` with `applyTags` add/remove/replace), `AddMovieOptions.searchForMovie`, `MoviesSearchCommand.movieIds`. Sonarr: `GET /api/v3/series/lookup?term=` (array), `POST /api/v3/series`, `PUT /api/v3/series/editor` (`SeriesEditorController`: the same field-by-field rule, plus `seriesType`/`seasonFolder` only with a value), `POST /api/v3/seasonpass` (`SeasonPassController`: series `monitored` with a value, flags only of the listed seasons, seasons Sonarr does not have are ignored silently, then `EpisodeMonitoredService` with `monitoringOptions`: `null` = series saved, episodes untouched), `AddSeriesOptions` without `monitor` = `MonitorTypes.unknown` -> `LegacySetEpisodeMonitoredStatus` on the first scan (`SeriesScannedHandler`): with `ignoreEpisodesWithFiles` the episodes with files unmonitored, aired ones without files monitored, every episode of an unmonitored season unmonitored, `SeasonSearchCommand` (`seriesId`, `seasonNumber`). Both: `POST /api/v3/command` (`CommandResource.name` + command fields), `POST /api/v3/tag` (`TagResource.label`), `GET /api/v3/queue` (`page`, `pageSize` default 10, repeated `movieIds`/`seriesIds` as `[FromQuery] int[]`, `QueueResourcePagingResource.totalRecords`/`records`, `QueueResource.movieId`/`seriesId`/`seasonNumber`/`size`/`sizeleft`/`estimatedCompletionTime`), `SeasonStatisticsResource.episodeCount` = monitored and aired, or with a file, `episodeFileCount` = with a file (`SeriesStatisticsRepository`). Webhook `eventType` `Grab` as text.

## Operations and webhook

- Instances and targets are written only through `IAddonServices`; `RefusedCode` and `PendingActions` become the codes of the API (`cleanup.run_in_progress`, `arr.instance_busy`, `arr.unmonitor_pending`, `arr.target_name_taken`, `arr.target_conflict`, `item.conflict`). A change that three tries cannot save is 409 `item.conflict`.
- Create: service, webhook secret and audit entry `snugshelf.arr:webhook-secret-issued` in one transaction; the secret is answered once.
- Targets are checked live (profile, root folder, tags, the anime ones too); the root is stored as the instance spells it. Warning `arr.target_root_outside_libraries` is computed on every read.
- Webhook: the host checks throttle, secret and size and parses the JSON before the addon is called. `Download`, `Rename`, the file deletes and the entry deletes report their folders (`FoldersChanged`), `Grab` and `Download` the queue, the library events the holdings.

## Tests

`tests/Snugshelf.Addons.Arr.Tests` (fake HTTP handler, fake clock). With the real package: `IntegrationTests/Arr` (`ArrSeam.UseArr(handler)` replaces the handler of the client `addon:snugshelf.arr:arr`; `Recorded/` compares every request to Sonarr and Radarr with files recorded from the code before the cut), `Cleanup/ArrDelete`, `Addons/ArrUpgrade`, `Addons/ArrUnavailable`. Fixtures: `tests/fixtures/arr/` (shape from the source, values invented). A test that registers its own built-ins under `snugshelf.arr` needs a bundle without this addon, otherwise the start aborts with "registered twice".
