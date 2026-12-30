# CLAUDE.md: Snugshelf.Integrations (request workflow, syncs, service access, manager events, feed flow)

Core side of request backends, media managers and feed sources. Since D180 no backend and no manager is built in: Sonarr and Radarr are the addon `snugshelf.arr` (`src/Snugshelf.Addons.Arr/CLAUDE.md`, read it before touching anything that talks to them). Overview in `docs/ARCHITECTURE.md` section 5, routes in section 7 "Integrations".

## Structure
- **Boundary:** no *arr type, kind or addon id here. *arr names that stay for good (API values, stored codes, timer `arr-library-sync`, `ArrLibrarySyncOptions`) stand in the grouped file list of `ArchitectureTests/ManagerMentions`; an entry without a mention fails too.
- `Requests/` (`RequestService`, views, held titles, backend states) and `Sync/` (request sync, holdings sync): `Requests/CLAUDE.md` and `Requests/sync.CLAUDE.md`, read them before working there.
- `Paths/PathMapper` (`IPathMapper`, used by the watch history import): longest prefix at a path boundary, Windows paths on the foreign side case-insensitive, without a matching mapping an absolute path stays, `..` yields `null`. Generic helpers: `Core/Paths/LocalPaths` (also for the path check of the deletion rules). The caller checks library folders with `LocalPaths.IsUnder`, never with `StartsWith`.
- `Registries/` (D170 (13)): `IRequestBackends.For(addonId, kind)` (contract instances, implemented by the host `ContractServices`; addon backends guarded, built-ins unwrapped), `IBuiltInRequestBackend`/`IBuiltInMediaManager` (contract interface plus `AddonId`, `Kind`, singletons in registry order; since D180 only tests implement them), `ServiceRecords.Of` (the one mapping of `ExternalService`/`ExternalServiceTarget` rows to `ServiceRecord`/`ServiceTargetRecord`).
- `Feeds/` (contract 1.6.0, D171): the host-owned feed flow of addon feed sources (follows, entries, states, play targets, job `feed-fetch`, timer, `feed-entry`, `feed-retention`): `Feeds/CLAUDE.md`, read it before working there.
- `Managers/` (decision 9): `IServiceEventsFactory` (implemented and registered by the addon host, `Server/Addons/Services/ServiceEventsFactory`; events ignore service ids of other addons and rows without the point), `ManagerScanDebouncer` (hosted service: 30 s quiet, at most 5 min, inner folders fold into outer ones, flush at shutdown; one `scan` per library through `IJobScheduler`), `AddManagerEvents()` (idempotent, called by the addon host registration, not by `AddSnugshelfIntegrations`).

## Rules and pitfalls
- **Storage (D167):** service instances are `ExternalService` rows, targets `ExternalServiceTarget` rows (`ContentKind`, `Quality` `standard`/`uhd`), settings JSON belongs to the addon of the row. Every write goes through `Data/Integrations/ExternalServiceChanges` (D170 (1)) in the host's `AddonServices`; `HoldingsChangeParticipant` drops the holdings on an ownership change.
- The project has `FrameworkReference Microsoft.AspNetCore.App` (hosting, `StatusCodes`), no additional packages.
- Do not query libraries + folders via `SelectMany` over the navigation: SQLite cannot do `APPLY` (filter over `db.LibraryFolders` with `Any`).
- Unit tests in `tests/Snugshelf.Integrations.Tests`; host tests of the workflow in `tests/Snugshelf.IntegrationTests/Requests` and `Feeds`, with the real *arr addon in `Arr`.
- Error codes `arr.*` belong to the operations the host declares for the addon (`Server/Api/Arr/ArrProblemCodes`), `media_request.*` to `Core/Requests/RequestErrors`.
