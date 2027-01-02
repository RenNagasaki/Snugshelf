# Snugshelf - documentation

As of: 2026-12-31

Documentation lives in the repo, derived from the code: every statement points to a file, and a change to the
code updates its document in the same commit. The AI index is [../CLAUDE.md](../CLAUDE.md). German versions
(`*_DE.md`) are snapshots of 2026-11-30; the English file is the source.

## Contents

| Document | Content | German |
|---|---|---|
| [../README.md](../README.md) | Overview, running with Docker Compose, development | [../README_DE.md](../README_DE.md) |
| [ARCHITECTURE.md](ARCHITECTURE.md) | Stack, modules, API, WebUI, security | [ARCHITECTURE_DE.md](ARCHITECTURE_DE.md) |
| [features/DATA_MODEL.md](features/DATA_MODEL.md) | Entities, fields, keys, `PlayCount`, removed items | [features/DATA_MODEL_DE.md](features/DATA_MODEL_DE.md) |
| [features/DATABASE.md](features/DATABASE.md) | Postgres/SQLite, provider layer, migrations | [features/DATABASE_DE.md](features/DATABASE_DE.md) |
| [features/PLAYBACK.md](features/PLAYBACK.md) | Playback, transcoding, subtitles, progress | [features/PLAYBACK_DE.md](features/PLAYBACK_DE.md) |
| [features/DELETION_RULES.md](features/DELETION_RULES.md) | Automatic deletion, exceptions, safety nets | [features/DELETION_RULES_DE.md](features/DELETION_RULES_DE.md) |
| [features/IMPORT.md](features/IMPORT.md) | Import of the watch history (Plex first) | [features/IMPORT_DE.md](features/IMPORT_DE.md) |
| [features/LIVE_TV.md](features/LIVE_TV.md) | Live TV channels: spikes M6, sessions, contracts for wave 0 | - |
| [features/REQUESTS.md](features/REQUESTS.md) | Requests from Discover into Sonarr/Radarr: rights, quotas, sending, sync, status per quality | - |
| [features/VIEWS.md](features/VIEWS.md) | Server-driven views: document format, catalogue, fallbacks, versioning, covered views (D159) | - |
| [features/ADDONS.md](features/ADDONS.md) | Addons: contract, registries, library types, view contributions, notification kinds, translations, packages, loading, installation and updates, storage, neutral tables, first-party addons (D159, D168, D174 to D177) | - |
| [DEPLOYMENT.md](DEPLOYMENT.md) | Dockerfile, GitLab pipeline, operation | [DEPLOYMENT_DE.md](DEPLOYMENT_DE.md) |
| [ROADMAP.md](ROADMAP.md) | Milestones M0 to M5 (plus M3.5 "Migration" before deletion), Backlog; read "Parallel work (waves)" with its rules and bottleneck files before every plan | [ROADMAP_DE.md](ROADMAP_DE.md) |
| [release/TESTPLAN.md](release/TESTPLAN.md) | Release test plan, status, mixed states (read before a rollout) | [release/TESTPLAN_DE.md](release/TESTPLAN_DE.md) |
| [M0_TASKS.md](M0_TASKS.md) | M0 in steps T0 to T15 with done criteria and M0 security tests | [M0_TASKS_DE.md](M0_TASKS_DE.md) |
| [OPEN_QUESTIONS.md](OPEN_QUESTIONS.md) | Decisions D1 to D176, no open question | [OPEN_QUESTIONS_DE.md](OPEN_QUESTIONS_DE.md) |
| [sprache.md](sprache.md) | Language of the interface: shelf imagery, glossary, limits (read before any new UI text) | [sprache_DE.md](sprache_DE.md) |
| [api/openapi.json](api/openapi.json) | OpenAPI 3.1 of `/api/v1`, written by every Debug build | - |
| [api/breaking-allowed.txt](api/breaking-allowed.txt) | Intended `/api/v1` breaks the CI job `openapi:breaking` lets pass (oasdiff ignore format, one line with reason each), emptied after a release (D157 (8)) | - |
| [project.yml](project.yml) | Project portal profile | - |
| [plans/](plans/) | Implementation plans (finished ones in `archive/`) | - |
| [workpackages/](workpackages/) | Work packages (finished ones in `archive/`) | - |

Plan reviews up to 2026-11-26 are archived in `archive/reviews/`.

## System overview

```mermaid
flowchart LR
  Client[Browser / app] -->|/api/v1, SSE| Server[Snugshelf.Server]
  Web[web/ WebUI] -->|built into wwwroot| Server
  Server --> Modules[Scanning, Metadata, Streaming, Cleanup, Integrations, Import]
  Modules --> Data[Snugshelf.Data]
  Server --> Data
  Data --> Core[Snugshelf.Core]
  Server --> Abstractions[Snugshelf.Addons.Abstractions]
  Modules --> Abstractions
  Video[Snugshelf.Addons.Video] --> Abstractions
  Video -->|signed package in the image| Server
  YouTube[Snugshelf.Addons.YouTube] --> Abstractions
  YouTube -->|signed package in the image| Server
  YouTube -->|Data API, RSS, OAuth| Ext
  Data --> DB[(PostgreSQL or SQLite)]
  Nfo[Snugshelf.Addons.Nfo] --> Abstractions
  Nfo -->|signed package in the image| Server
  Tmdb[Snugshelf.Addons.Tmdb] --> Abstractions
  Tmdb -->|signed package in the image| Server
  Tmdb -->|TMDB, AniList| Ext[External systems]
  Arr[Snugshelf.Addons.Arr] --> Abstractions
  Arr -->|signed package in the image| Server
  Arr -->|Sonarr/Radarr| Ext
  Plex[Snugshelf.Addons.Plex] --> Abstractions
  Plex -->|signed package in the image| Server
  Plex -->|Plex, plex.tv| Ext
  Modules -->|FFmpeg, files| Media[(Library folders)]
```

## Building blocks

- **Core** (`src/Snugshelf.Core/`): domain entities, contracts and rules without infrastructure: job kinds, locks, events, media URL signing.
- **Data** (`src/Snugshelf.Data/`): EF Core model shared by both databases, `IDatabaseProvider`, visibility (`VisibleItemsFor`), lifecycle extension points. Providers with their migrations in `src/Snugshelf.Data.Postgres/` and `src/Snugshelf.Data.Sqlite/`.
- **Scanning** (`src/Snugshelf.Scanning/`): job `scan`, watcher and schedule, ffprobe; the library types with their name parsers come from the addon `src/Snugshelf.Addons.Video/`.
- **Metadata** (`src/Snugshelf.Metadata/`): refresh and Discover over the providers of the addons, images, items API, hard deletion, age rating, home hubs.
- **Streaming** (`src/Snugshelf.Streaming/`): playback decision, sessions, remux/transcode to HLS, subtitles, progress, trickplay.
- **Cleanup** (`src/Snugshelf.Cleanup/`): deletion rules, candidates, runs, keep marks, trash, deletion via Sonarr/Radarr.
- **Integrations** (`src/Snugshelf.Integrations/`): requests (service, sync timers `request-sync` and `arr-library-sync`, D148), path mapping, manager events, feed flow.
- **Import** (`src/Snugshelf.Import/`): watch history import from the sources of the addons behind `IWatchHistorySource`, matching, merge.
- **Addon contract** (`src/Snugshelf.Addons.Abstractions/`): the contract addons build against (D159, created by D160), own version, no reference into the solution; tables `AddonState`/`AddonData` in Data.
- **Video addon** (`src/Snugshelf.Addons.Video/`): first-party addon `snugshelf.video` with the library types movies, shows and clips, their name parsers, item views and the theme source tvthemes (D176); references only the addon contract, packed into the image by the server build.
- **YouTube addon** (`src/Snugshelf.Addons.YouTube/`): first-party addon `snugshelf.youtube` with the library type `youtube`, the per-user account link, live reads, views, feed job and notifications (D164, D178); same packaging.
- **TMDB addon** (`src/Snugshelf.Addons.Tmdb/`): first-party addon `snugshelf.tmdb`, the TMDB metadata and catalogue provider with the AniList season list and its id mapping job; **NFO addon** (`src/Snugshelf.Addons.Nfo/`): first-party addon `snugshelf.nfo`, metadata and artwork from local files.
- **Sonarr and Radarr addon** (`src/Snugshelf.Addons.Arr/`): first-party addon `snugshelf.arr`, request backends and media managers for Sonarr and Radarr with instances, request targets, ownership, deletion, added dates and webhook (D180).
- **Plex addon** (`src/Snugshelf.Addons.Plex/`): first-party addon `snugshelf.plex`, import source for Plex with watchlists, account profiles and self-import (D181).
- **Server** (`src/Snugshelf.Server/`): ASP.NET host with endpoints, auth, keys, SSE, jobs, backup/restore, CLI, the built WebUI.
- **WebUI** (`web/`): React and TypeScript app on the public API, areas per route, German and English locales.
- **Tests** (`tests/`): one test project per source project, `Snugshelf.IntegrationTests` on both databases, `Snugshelf.ArchitectureTests` for layering.
- **Tooling** (`tools/`, `.gitlab-ci.yml`, `Dockerfile`, `.claude/verify.js`): migrations, OpenAPI export, license checks, benchmarks, image and pipeline.

## Data flows

1. Scan: schedule, watcher or `POST /libraries/{id}/scan` -> job `scan` -> items and files in the database -> event `ItemsScanned` -> metadata refresh.
2. Metadata: job `metadata-refresh` -> TMDB/NFO/local images -> item fields, images, age rating -> client events.
3. Playback: client asks the decision engine -> direct play or remux/transcode via FFmpeg -> signed media URLs -> progress -> `PlayEvent` at the watched threshold.
4. Import: import run reads a source (Plex, read-only) -> matching against items -> merged play events and offsets in `PlayCount`.
5. Deletion: rule run -> candidates with grace period -> re-check -> action (trash, delete files or delete via Sonarr/Radarr) -> deletion audit.
6. Operation: nightly chain from `Jobs:NightlyCron` (`NightlyChain.Links`: `backup`, `housekeeping`, `trash-purge`, `cleanup-import-orphans`, `db-maintenance`, `trickplay`); `db backup`/`db restore` via the CLI.

## Where is what in the code

| Concern | Location |
|---|---|
| Host start, DI, pipeline | `src/Snugshelf.Server/Program.cs`, `src/Snugshelf.Server/SnugshelfHost.cs` |
| HTTP endpoints | `src/Snugshelf.Server/Api/` |
| Auth, tokens, keys | `src/Snugshelf.Server/Auth/`, `src/Snugshelf.Server/Keys/` |
| API keys and device management (D138) | `src/Snugshelf.Server/Devices/`, `src/Snugshelf.Server/Api/ApiKeyEndpoints.cs`, `src/Snugshelf.Server/Api/DeviceEndpoints.cs` |
| Device code login (D138) | `src/Snugshelf.Server/DeviceCodes/`, `src/Snugshelf.Server/Api/DeviceCodeEndpoints.cs` |
| Job kinds and scheduler | `src/Snugshelf.Core/Jobs/JobContracts.cs`, `src/Snugshelf.Server/Jobs/` |
| Nightly chain | `src/Snugshelf.Server/Jobs/Nightly/NightlyChain.cs` |
| CLI (`db`, `admin`, `healthcheck`) | `src/Snugshelf.Server/Cli/` |
| Backup and restore | `src/Snugshelf.Server/Backup/` |
| EF model configuration | `src/Snugshelf.Data/Configurations/` |
| Migrations | `src/Snugshelf.Data.Postgres/Migrations/`, `src/Snugshelf.Data.Sqlite/Migrations/` |
| Item visibility and hard deletion participants | `src/Snugshelf.Data/Items/` |
| Scanner and parser table | `src/Snugshelf.Scanning/`, `tests/fixtures/scanning/parser-table.tsv` |
| Metadata refresh, access to the providers | `src/Snugshelf.Metadata/Refresh/`, `src/Snugshelf.Metadata/Providers/` |
| TMDB (metadata, catalogue lists), NFO files | `src/Snugshelf.Addons.Tmdb/`, `src/Snugshelf.Addons.Nfo/` |
| Playback decision, sessions, transcode, progress | `src/Snugshelf.Streaming/` |
| Deletion rules, candidates, actions | `src/Snugshelf.Cleanup/` |
| Sonarr/Radarr | `src/Snugshelf.Addons.Arr/`, declared operations `src/Snugshelf.Server/Api/Arr/` |
| Requests: service, sending, sync | `src/Snugshelf.Integrations/Requests/`, `src/Snugshelf.Addons.Arr/Requests/ArrRequestSender.cs`, `src/Snugshelf.Integrations/Sync/` |
| Request rules and contracts | `src/Snugshelf.Core/Requests/` |
| Discover detail, availability per quality, request titles | `src/Snugshelf.Metadata/Discover/` |
| Request endpoints | `src/Snugshelf.Server/Api/RequestEndpoints.cs` |
| Watch history import | `src/Snugshelf.Import/` |
| Plex: client, accounts, history, watchlists, self-import | `src/Snugshelf.Addons.Plex/` |
| Import source registry and contract adapter (D171) | `src/Snugshelf.Core/Import/Registry/`, `src/Snugshelf.Import/Registries/`, `src/Snugshelf.Server/Addons/Registries/ContractImportSources.cs` |
| Live TV contracts, DTOs, access rule, job parameters | `src/Snugshelf.Core/LiveTv/`, `src/Snugshelf.Core/Entities/LiveTv.cs` |
| Job kind `channel-schedule` (Live TV schedule; handler from `m6-schedule`, enqueued through `IChannelScheduleRequests`) | `src/Snugshelf.Core/LiveTv/LiveTvContracts.cs`, `src/Snugshelf.Data/LiveTv/ChannelScheduleRequests.cs` |
| Live TV participants and rebuild collector | `src/Snugshelf.Data/LiveTv/` |
| Job kind `episode-air-check` (daily notice of aired episodes, D155; handler from Feedback I T9) | `src/Snugshelf.Core/Jobs/JobContracts.cs`, `src/Snugshelf.Metadata/Notifications/` |
| Job kinds `snugshelf.youtube:feeds` (new videos per linked YouTube account: RSS of the subscribed channels, dedupe, notifications, D164) and `snugshelf.youtube:notification-check` | `src/Snugshelf.Addons.YouTube/Feeds/YouTubeFeedsJob.cs`, `src/Snugshelf.Addons.YouTube/Feeds/YouTubeNotificationCheckJob.cs`, `src/Snugshelf.Addons.YouTube/Feeds/YouTubeTimers.cs` |
| YouTube account link (OAuth with PKCE, encrypted refresh token, needs-relink, live Data API reads, D164) | `src/Snugshelf.Addons.YouTube/Account/`, `src/Snugshelf.Addons.YouTube/Client/YouTubeApi.cs`, `src/Snugshelf.Addons.YouTube/Library/YouTubeLiveData.cs`, `src/Snugshelf.Server/Api/YouTubeLegacyEndpoints.cs`, `web/src/youtube/YouTubeAccountPage.tsx` |
| Job kind `snugshelf.tmdb:anime-mapping` (anime id mapping list, D155; job and timer of the addon `snugshelf.tmdb`) | `src/Snugshelf.Addons.Tmdb/Anime/` |
| Job kind `feed-fetch` (entries of addon feed sources, D171; timer `FeedFetchScheduler`, `feed-entry` notifications, housekeeping `feed-retention`) | `src/Snugshelf.Core/Jobs/JobContracts.cs`, `src/Snugshelf.Integrations/Feeds/Fetch/` |
| Job kind `addon-update-check` (newest compatible version per installed addon from the live repository indexes, D174; daily timer `AddonUpdateCheckTimer` while a repository exists, notices `addon.update_available`, `addon.repository_unreachable`) | `src/Snugshelf.Core/Jobs/JobContracts.cs`, `src/Snugshelf.Server/Addons/Repositories/AddonUpdateCheck.cs` |
| Job kind `addon-delete-data` (deletes everything a removed addon left behind, D174; target type `Addon`, enqueued by `POST /addons/{id}/delete-data`) | `src/Snugshelf.Core/Jobs/JobContracts.cs`, `src/Snugshelf.Server/Addons/DataDeletion/` |
| Addon installation: packages, signatures, installer, start steps, downloads, repositories, keys, admin API (D174) | `src/Snugshelf.Server/Addons/Packages/`, `src/Snugshelf.Server/Addons/Install/`, `src/Snugshelf.Server/Addons/Startup/`, `src/Snugshelf.Server/Addons/Downloads/`, `src/Snugshelf.Server/Addons/Repositories/`, `src/Snugshelf.Server/Addons/Api/`, `web/src/addons/` |
| Feed follows, entries, states, play targets (D171) | `src/Snugshelf.Integrations/Feeds/Follows/`, `src/Snugshelf.Server/Api/FeedEndpoints.cs`, core feed view `src/Snugshelf.Server/Views/Kinds/Feeds/` |
| Social, notifications, avatars, collections: participants, user deletion, export parts (Feedback I) | `src/Snugshelf.Data/Items/ReviewParticipants.cs`, `src/Snugshelf.Data/Items/CollectionParticipants.cs`, `src/Snugshelf.Data/Users/SocialUserDeletionStep.cs`, `src/Snugshelf.Data/Export/SocialExportParts.cs` |
| Live TV endpoints (skeletons until waves 1 and 2) | `src/Snugshelf.Server/Api/ChannelEndpoints.cs`, `src/Snugshelf.Server/Api/ChannelPlayEndpoints.cs`, `src/Snugshelf.Server/Api/GuideEndpoints.cs`, `src/Snugshelf.Server/Api/LiveStreamEndpoints.cs`, `src/Snugshelf.Server/Api/FillerPresetEndpoints.cs`, `src/Snugshelf.Server/Api/ClipEndpoints.cs` |
| Live TV WebUI | `web/src/livetv/`, `web/src/livetv-player/` |
| Devices WebUI (`/devices`, `/link`, `/admin/devices`) | `web/src/devices/`, `web/src/pages/devices.tsx` |
| Requests WebUI (dialog, `/requests`, `/admin/requests`) | `web/src/requests/`, `web/src/routes/requests.tsx` |
| WebUI routes, pages, shared UI | `web/src/routes/`, `web/src/pages/`, `web/src/ui/` |
| WebUI API client (generated) | `web/src/api/` |
| UI texts | `web/src/i18n/locales/` |
| End-to-end tests | `web/e2e/` |
| Layering rules | `tests/Snugshelf.ArchitectureTests/` |
| Check command, CI, image | `.claude/verify.js`, `.gitlab-ci.yml`, `Dockerfile` |
| Scripts (migrations, OpenAPI, licenses, benchmarks) | `tools/` |
| Compose examples | `deploy/` |
