# CLAUDE.md: Snugshelf
<!-- developer-index: v1 -->
As of: 2026-12-31
- Product: self-hosted media server with WebUI (alternative to Plex), one type per library, phase 1 movies and series; API-first, deletion rules with exceptions, built-in import of the watch history; license AGPL-3.0 (`LICENSE.md`).
- Users: operators who run the Docker image and the people they invite (admins, users, guests); later native apps via `/api/v1`.
- Stack: .NET 10 (`global.json`, `Snugshelf.slnx`), ASP.NET Core, EF Core 10 on PostgreSQL 18/19 or SQLite; React/TypeScript WebUI in `web/` (Node 24); FFmpeg; GitLab CI, Docker image.
- Boundary: TMDB, Sonarr/Radarr and import sources (Plex) are external and reached only through the addons `snugshelf.tmdb`, `snugshelf.arr` and `snugshelf.plex`; media files only below library folders.

## Units
| Unit | Role | Read first |
|---|---|---|
| `src/Snugshelf.Core` | Domain: entities, contracts, job kinds, locks, media URL signing; no infrastructure | `src/Snugshelf.Core/CLAUDE.md`, core rules `src/CLAUDE.md` |
| `src/Snugshelf.Data` | EF Core model, `IDatabaseProvider`, visibility, lifecycle extension points | `src/Snugshelf.Data/CLAUDE.md` |
| `src/Snugshelf.Data.Postgres` | Postgres provider and migrations (default) | `docs/features/DATABASE.md` |
| `src/Snugshelf.Data.Sqlite` | SQLite provider and migrations (option) | `docs/features/DATABASE.md` |
| `src/Snugshelf.Scanning` | Library scan, watcher, name parser, ffprobe | `src/Snugshelf.Scanning/CLAUDE.md` |
| `src/Snugshelf.Metadata` | Metadata refresh and Discover over the provider registries (no built-in provider since D179), images, items API, hard deletion, age rating | `src/Snugshelf.Metadata/CLAUDE.md` |
| `src/Snugshelf.Streaming` | Playback decision, sessions, transcode, progress, trickplay | `src/Snugshelf.Streaming/CLAUDE.md` |
| `src/Snugshelf.Cleanup` | Deletion rules, candidates, runs, trash, `DeleteViaManager` (stored `DeleteViaArr`) through the media managers | `src/Snugshelf.Cleanup/CLAUDE.md` |
| `src/Snugshelf.Integrations` | Request workflow and syncs over the request backends, access to backends and media managers (none built in since D180), manager events, path mapping, host-owned feed flow for addon feed sources (follows, `feed-fetch`, retention, D171) | `src/Snugshelf.Integrations/CLAUDE.md` |
| `src/Snugshelf.Import` | Watch history import, matching, sources through the import source registry (`Registries/IImportSources`, D171), self-import; no built-in source since D181 but the E2E source `test` | `src/Snugshelf.Import/CLAUDE.md` |
| `src/Snugshelf.Addons.Video` | First-party addon `snugshelf.video` (M8): library types movies, shows and clips with kinds, parsers, settings checks, item views, texts and the theme source `tvthemes` (D176); references only the addon contract, packed into the image by the server build | `src/Snugshelf.Addons.Video/CLAUDE.md` |
| `src/Snugshelf.Addons.YouTube` | First-party addon `snugshelf.youtube` (M8): library type `youtube`, per-user account link, live reads, views, feed job and notifications, retention, handlers of the 16 legacy `/youtube` operations; references only the addon contract, packed into the image by the server build | `src/Snugshelf.Addons.YouTube/CLAUDE.md` |
| `src/Snugshelf.Addons.Nfo` | First-party addon `snugshelf.nfo` (M8, D179): metadata provider `nfo` (NFO files and local images); references only the addon contract, packed into the image by the server build | `src/Snugshelf.Addons.Nfo/CLAUDE.md` |
| `src/Snugshelf.Addons.Tmdb` | First-party addon `snugshelf.tmdb` (M8, D179): TMDB client, metadata and catalogue provider `tmdb`, images, AniList season and anime mapping job; references only the addon contract, packed into the image by the server build | `src/Snugshelf.Addons.Tmdb/CLAUDE.md` |
| `src/Snugshelf.Addons.Arr` | First-party addon `snugshelf.arr` (M8, D180): request backends and media managers `sonarr` and `radarr`, handlers of the 12 *arr operations; references only the addon contract, packed into the image by the server build | `src/Snugshelf.Addons.Arr/CLAUDE.md` |
| `src/Snugshelf.Addons.Plex` | First-party addon `snugshelf.plex` (M8, D181): import source `plex` with watchlists, account profiles and self-import; references only the addon contract, packed into the image by the server build | `src/Snugshelf.Addons.Plex/CLAUDE.md` |
| `src/Snugshelf.Addons.Abstractions` | Addon contract (D159, D160), own version 1.11.0, Microsoft.Extensions baseline 10.0.0, no solution reference | `src/Snugshelf.Addons.Abstractions/CLAUDE.md` |
| `src/Snugshelf.Server` | ASP.NET host: DI, endpoints, auth, SSE, jobs, backup, CLI, WebUI files, addon loader | `src/Snugshelf.Server/CLAUDE.md` |
| `web` | React WebUI, built into `src/Snugshelf.Server/wwwroot` | `web/CLAUDE.md` |
| `tests/Snugshelf.ArchitectureTests` | Project graph, namespace and raw SQL rules | `tests/CLAUDE.md` |
| `tests/Snugshelf.IntegrationTests` | Host-level tests on both databases, benchmarks | `tests/CLAUDE.md` |
| `tests/Snugshelf.Core.Tests` | Unit tests of `Snugshelf.Core` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Data.Tests` | Unit tests of `Snugshelf.Data` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Data.Postgres.Tests` | Tests of the Postgres provider | `tests/CLAUDE.md` |
| `tests/Snugshelf.Data.Sqlite.Tests` | Tests of the SQLite provider | `tests/CLAUDE.md` |
| `tests/Snugshelf.Scanning.Tests` | Unit tests of `Snugshelf.Scanning` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Metadata.Tests` | Unit tests of `Snugshelf.Metadata` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Streaming.Tests` | Unit tests of `Snugshelf.Streaming` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Cleanup.Tests` | Unit tests of `Snugshelf.Cleanup` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Integrations.Tests` | Unit tests of `Snugshelf.Integrations` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Import.Tests` | Unit tests of `Snugshelf.Import` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Video.Tests` | Unit tests of the addon `snugshelf.video` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.YouTube.Tests` | Unit tests of the addon `snugshelf.youtube` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Nfo.Tests` | Unit tests of the addon `snugshelf.nfo` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Tmdb.Tests` | Unit tests of the addon `snugshelf.tmdb` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Arr.Tests` | Unit tests of the addon `snugshelf.arr` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Plex.Tests` | Unit tests of the addon `snugshelf.plex` | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Abstractions.Tests` | Baseline tests of the addon contract (lock file, version, references) | `tests/CLAUDE.md` |
| `tests/Snugshelf.Server.Tests` | Unit tests of the host | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Fixtures.Full` | Fixture addon (contract `>=1.11 <2`): one contribution of every registry, metadata providers `fullmeta` with switchable failure modes and `fullfiles` (reads sidecar files, decision 17), request backend `bookshop` (`bookdb` titles, store-backed entries `b-<n>`, queue, holdings, switch `shop-down`) and media manager `vault` (ownership by store file list and settings roots, action `forget`/`Entry`, webhook folders), import source `fullimport` with every capability (states, sessions and PINs via `PUT import/states`, `POST import/pins/{pinId}/confirm`, switch `fullimport-down` and one per outage reason), library type `casts` without items, feed source `fullfeed` serving `casts` (feeds and entries via `PUT feeds/{feed}...`, engine `audio-player`; 34 endpoints), per-member modes `throw`/`slow`/`badKey`/`each:<seconds>` via `PUT state`, endpoints the addon tests drive (services, targets, webhook secret through `IAddonServices`) | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Fixtures.FirstParty` | Fixture addon `snugshelf.fixture` (first-party bundle, D175): contract `>=1.8 <2`; endpoints `GET ping` answering `AddonContext.Version` and `GET problem`, the operations named in a file `legacy-operations` in its folder, library type `shelves` without items with two library CSP sources (D177), `storeSchemaVersion` 1, a file `fail-configure` in the addon folder makes `Configure` throw | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Fixtures.Library` | Fixture addon `org.example.books` (contract 1.9.0): library type `books`, `GET list-query` (what a catalogue list was asked with), metadata and catalogue provider `bookdb`, views in every slot, navigation, settings tab, notification kind, translations, named endpoints; Humanizer.Core 2.14.1 | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Fixtures.Old` | Fixture addon: conflict library Humanizer.Core 2.8.26 (load-context test) | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Fixtures.New` | Fixture addon: conflict library Humanizer.Core 2.14.1 (load-context test) | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Fixtures.Throws` | Fixture addon: `Configure` throws (load refusal) | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Fixtures.Future` | Fixture addon: built against Microsoft.Extensions.Options 11.0.0 (shared assembly check) | `tests/CLAUDE.md` |
| `tests/Snugshelf.Addons.Fixtures.Leaky` | Fixture addon referencing `Snugshelf.Data`, negative control of the architecture test, never loaded | `tests/CLAUDE.md` |

## Commands
- `node .claude/verify.js`: the one check (build without warnings, web checks, migrations check, all .NET tests, Playwright E2E); `VERIFY_LEVEL=quick` skips `Snugshelf.IntegrationTests` and E2E. Needs Docker (exit 3 without it). Details: `tests/CLAUDE.md`.
- .NET tests run on Microsoft.Testing.Platform only: `dotnet test --solution Snugshelf.slnx` (`--project <path>` for one). Web (`cd web`): `npm run lint`, `typecheck`, `test`, `build`, `api:check`, `e2e`.
- Model change: `tools/add-migration.sh <Name>` (both providers); scripts and CI: `tools/CLAUDE.md`.
- Qualified CI (2026-12-01): the origin/main pipeline replaces the local full run, locally `VERIFY_LEVEL=quick` is enough (verify-guard denies a local full run). It holds because every `verify.js` full step has a CI job, the backend skips only on a green record of exactly these backend files, and every mirror/publish/deploy job needs the whole test chain (`tools/verify/ci-rules.test.mjs`; mapping in `docs/DEPLOYMENT.md` "Coverage of the full check").

ci-verify: full

## Conventions
- Core rules (API-first, D16 product not homelab, names D5, IDs not paths, both DB providers): `src/CLAUDE.md`, read before any feature work.
- Live TV (M6): `docs/features/LIVE_TV.md` "Contracts for wave 0" (with D136 "Wave 0 decisions") is binding for every M6 plan; read it before touching channels, schedules, fillers, clips, chapters or live sessions. Server-driven views and addons (M8): `docs/features/VIEWS.md` and `docs/features/ADDONS.md` (D159) are binding for every M8 plan and every client; read them before touching views, the catalogue, the addon contract or the neutral tables. The server views code (catalogue, resolver, enrichment, engine, routes, `ViewTestKit`, D163): `src/Snugshelf.Server/Views/CLAUDE.md`, read before touching `src/Snugshelf.Server/Views/` or a view route.
- UI texts in German and English, wording per `docs/sprache.md`; every new string in every locale under `web/src/i18n/locales/`. English in every file; `<name>_DE.md` files are German snapshots of 2026-11-30, the English file is the source.
- Release check: every green `main` goes live via `:edge`; git-guard reports the test plan status for tags, migrations (after going live only reversible by a restore), `Dockerfile` and `.gitlab-ci.yml` (`publish:edge`, `deploy:trigger`).

release-check: testplan=docs/release/TESTPLAN.md live=src/Snugshelf.Data.*/Migrations/*.cs,Dockerfile,.gitlab-ci.yml

## Doc index
[docs/README.md](docs/README.md) (human index, all documents) - [docs/ROADMAP.md](docs/ROADMAP.md) - plans [docs/plans/](docs/plans/) - work packages [docs/workpackages/](docs/workpackages/)

## Important for working in the repo
- Never touch or commit: `bin/`, `obj/`, `TestResults/`, `src/Snugshelf.Server/wwwroot/`, `web/e2e-results/`, `bench-results/`, generated `THIRD-PARTY-NOTICES.md`; `web/src/api/schema.gen.ts` only via `npm run api:generate`.
- Public mirror (full history of `main` and tags, `mirror-to-github`, 2026-12-20): every tracked file is published, `*CLAUDE.md` included; no host, node, VM or pipeline names in tracked files (privacy gate); environment knowledge only in the local `CLAUDE.local.md`.
- No raw SQL and no `if (isSqlite)` outside `Data.Postgres`/`Data.Sqlite`; never `dotnet ef` for one provider; start steps only via `TestHost`, never `WebApplicationFactory`.
- Never filter `dotnet test` output when the exit code matters (stdout buffering, `tests/CLAUDE.md`); no ASP.NET environment config file, settings only via `settings.json` and `SNUGSHELF__` env. The secrets hook blocks Bash commands that name secret-bearing file names: use Write/Edit (`src/CLAUDE.md`).
- Change types and their artifact chains (a change without its doc update is incomplete): `src/CLAUDE.md` "Change types".
