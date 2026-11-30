# CLAUDE.md: Snugshelf.Integrations (*arr, plan m1-arr)

Sonarr/Radarr integration (D20). Overview in `docs/ARCHITECTURE.md` section 5 "Implementation *arr", routes in section 7 "Integrations".

## Structure (`Arr/`)
- `ArrInstanceService`: CRUD, connection test, webhook secret, `LoadTargetAsync` (instance + decrypted connection + mappings + folders of their libraries without `DeletingAt`). Error codes in `ArrErrors`.
- `ArrApi`: the only HTTP access to *arr, named `HttpClient` `ArrApi.HttpClientName` (tests replace the handler through `AddHttpClient(...).ConfigurePrimaryHttpMessageHandler`). Writing since `m4-arr-delete` (section below), never `deleteFiles=true` on `/movie` or `/series` (D20).
- `ArrClient` (`IArrClient`, M4 wave 0b-2, D107): loads the target per call through `LoadTargetAsync`, maps `ArrApiException` (`HttpStatus` 404 -> `arr.entry_not_found`) to `ArrCallStatus`, never throws because of the instance. Writing methods: section `m4-arr-delete`. Reading since M4 wave 0b of wave 1 also `GetEpisodesAsync` (Sonarr `episode?seriesId=`, `episodeFileId` 0 -> `null`) and `ListEntriesAsync` (Radarr `GET /movie`, Sonarr `GET /series`, one call per instance, external IDs 0/empty -> `null`).
- `ArrPathMapper` (`IPathMapper`) and `ArrPaths` (since M4 wave 0b in `Core/Paths`, also for the path check of the deletion rules; local paths: absolute, `/`-separated, without `.`/`..`). The caller checks library folders with `ArrPaths.IsUnder`, never with `StartsWith`.
- `ArrDateAdded` (`IArrDateAdded`): Radarr one call `GET /movie`, Sonarr `GET /series` + `GET /episodefile?seriesId=` per series with files under a library folder (without `seriesId` Sonarr answers 400). Error of the instance -> empty result, no throw.
- `ArrWebhookReceiver` + `ArrScanDebouncer` (hosted service, options `ArrWebhookOptions`): payload -> partial-scan folders -> one `scan` per library through `IJobScheduler` (wave 0 contract, not the scanner).
- `ArrSecrets`: API key through Data Protection (never change the purpose), webhook secret as SHA-256. Creating and resetting the secret write `SecurityAuditKind.ArrWebhookSecretIssued` in the same transaction (`Detail.renewed`), so `CreateAsync`/`RenewWebhookSecretAsync` take actor and IP. Tests: the test admin must exist as a user row (FK `ActorId`, `ArrTests.Running.AddAdminAsync`).

## Rules and pitfalls
- The project has `FrameworkReference Microsoft.AspNetCore.App` (Data Protection, `IHttpClientFactory`, hosting, `StatusCodes`), no additional packages.
- Check API and payload fields against the source before changes (D34): `src/Sonarr.Api.V3/openapi.json`, `src/Radarr.Api.V3/openapi.json`, `src/NzbDrone.Core/Notifications/Webhook/` (both repos, `eventType` as text, camelCase).
- Do not query libraries + folders via `SelectMany` over the navigation: SQLite cannot do `APPLY` (filter over `db.LibraryFolders` with `Any`).
- Deleting an instance while a library uses it -> 409 `arr.instance_in_use` (review E-10, D12). The FK `SET NULL` stays only as a net.
- Fixtures: `tests/fixtures/arr/` (shape from the source, values invented). Unit tests in `tests/Snugshelf.Integrations.Tests`, host tests in `tests/Snugshelf.IntegrationTests/Arr` (`FakeArrHandler`, counts requests).
- New error codes for the WebUI (wave 2, `errors.<code>` in both locales): `arr.not_found`, `arr.name_invalid`, `arr.kind_invalid`, `arr.url_invalid`, `arr.api_key_required`, `arr.path_mapping_invalid`, `arr.instance_in_use`, `arr.unreachable`, `arr.unauthorized`, `arr.bad_response`, `arr.kind_mismatch`, `arr.api_key_unreadable`, `arr.webhook_unauthorized`, `arr.webhook_payload_invalid`, `arr.unmonitor_pending` (M4: deleting the instance with open `ArrUnmonitorPending`), `arr.entry_not_found` (M4, `IArrClient`). Texts in `libraries.json`.

## m4-arr-delete (writing, D20, D34)
- **Spec state:** checked 2026-11-25 against `openapi.json`, branch `develop` (Radarr `131bf15254`, Sonarr `03f822c782`). Radarr `DELETE /api/v3/moviefile/{id}` (200/404), `PUT /api/v3/movie/{id}` (query `moveFiles`, default `false`, 202), `DELETE /api/v3/movie/{id}?deleteFiles=&addImportExclusion=`. Sonarr `DELETE /api/v3/episodefile/{id}` (spec names only 200, we map 404 anyway), `PUT /api/v3/episode/monitor` (`EpisodesMonitoredResource`: `episodeIds`, `monitored`; 200 without body), `PUT /api/v3/series/{id}` (`moveFiles`, body `SeriesResource` with `seasons`), `DELETE /api/v3/series/{id}?deleteFiles=&addImportListExclusion=`.
- **Implementation:** `ArrApi` sends `moveFiles=false` explicitly, PUT bodies are the raw `JsonObject` read via GET with only `monitored` changed (unknown fields and all seasons stay). `deleteFiles=false` is fixed in the path. Unknown season -> `arr.entry_not_found` without PUT, empty episode list -> no request.
- **Fixtures** `tests/fixtures/arr/cleanup/` (values invented): Radarr movie 31 with two files, movie 32 (wrong match), Sonarr series 41 with two seasons, episodes, files, upgrade file 413. `FakeArrScenario` (in `ArrFakes.cs`, via `FakeArrHandler.Scenario`) holds them as state, deletes real files through `Mappings`, `Intercept` for errors; `FakeArrHandler.Log` records method, path, query, body. Tests `IntegrationTests/Arr/ArrWriteTests`.

## From the root pointer line

Moved verbatim from the root `CLAUDE.md` (2026-11-30, baseline rollout).

- **\*arr (M1 wave 1, `m1-arr`):** `/integrations/arr`, webhook `/hooks/arr/{id}`, `IPathMapper`, `IArrDateAdded` in `src/Snugshelf.Integrations/Arr/`. Read `src/Snugshelf.Integrations/CLAUDE.md` before working there.
