<p align="center"><img src="site/images/icon.png" width="96" height="96" alt=""></p>
<h1 align="center">Snugshelf</h1>

Self-hosted media server for movies and series, with a WebUI and an open REST API for your own apps.
Intended as an alternative to Plex: libraries, playback with transcoding, multiple users with permissions per
library, import of the watch history from an existing server and automatic deletion rules with
exceptions.

> **Status:** in development. Milestones M0 to M4 are implemented, M5 (app readiness,
> publishing) is open. There is no finished image on GHCR yet; until then you build the image
> yourself (below). Details: [docs/ROADMAP.md](docs/ROADMAP.md).

## Features

- **Libraries with exactly one type** (movies or series), several folders per library, e.g. spread across
  several disks. Scan on a schedule and by file system watcher.
- **Metadata** from TMDB, from NFO files and local images, fix match, locked fields, age ratings
  per country.
- **Playback in the browser:** direct play, remux or transcoding to HLS-fMP4, hardware encoding via
  NVENC, VAAPI or QSV, subtitles, track selection by language preference, progress and preview images.
- **Multiple users:** invitations, permissions per library, age limits, guests, device and session administration.
- **Import of the watch history** (first from Plex): read-only, repeatable, also in parallel operation
  next to the old server.
- **Automatic deletion:** rules with preview, DryRun, grace period, keep marks, trash
  and deletion audit. For libraries managed by Sonarr/Radarr, Snugshelf deletes through *arr.
- **Sonarr/Radarr integration** with webhook and path mapping.
- **Backup and restore** of database and keys, nightly and via CLI.
- **API-first:** The WebUI uses only the public API under `/api/v1` (OpenAPI 3.1 in
  [docs/api/openapi.json](docs/api/openapi.json)), real-time events via Server-Sent Events.
- **Publicly operable** behind a reverse proxy or VPN: rate limits, security headers, signed
  media URLs, setup token for the initial setup.
- Interface in German and English.

## Running with Docker Compose

Snugshelf runs as a single container on port **8420**, as UID/GID 1000. Data lives in `/config`, `/cache`,
`/transcode`, media under `/media`. The folder [deploy/](deploy/) contains two examples:

| File | Setup |
|---|---|
| [`deploy/docker-compose.yml`](deploy/docker-compose.yml) | Snugshelf + PostgreSQL 18 (default) |
| [`deploy/docker-compose.sqlite.yml`](deploy/docker-compose.sqlite.yml) | Snugshelf only, with SQLite, for small single installations |

1. Build the image (as long as there is no published one):
   ```sh
   docker buildx build --load -t snugshelf:local .
   ```
2. Create a `.env` next to `deploy/docker-compose.yml`:
   ```sh
   SNUGSHELF_IMAGE=snugshelf:local
   POSTGRES_PASSWORD=<long random password>
   ```
3. Adjust the media path (`/srv/media`) in the Compose file, then start:
   ```sh
   docker compose up -d
   ```
4. Get the setup token from the log (`docker compose logs snugshelf`, alternatively `/config/setup-token`)
   and open `http://<host>:8420` in the browser.

Important for operation:

- **Exactly one Snugshelf instance per database**, no pooler such as PgBouncer in front. A second instance
  does not start.
- Media may be mounted read-only as long as deletion rules delete through Sonarr/Radarr.
- Settings come from environment variables with the prefix `SNUGSHELF__` (e.g.
  `SNUGSHELF__Database__Provider=sqlite`), secrets also as a file via `*_FILE`.
- For hardware transcoding, pass the device to the container (NVIDIA Container Toolkit or `/dev/dri`)
  and set `SNUGSHELF__Transcode__Hardware`.
- On startup errors the container exits with its own exit code (configuration, DB unreachable,
  schema, start lock ...), the message is in the log.

Remote access, reverse proxy, GPU, backup, restore, Postgres upgrade, exit codes and parallel operation
next to Plex or Jellyfin: [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).

### CLI

The image contains the CLI `snugshelf`, e.g.:

```sh
docker compose exec snugshelf snugshelf admin reset-password <user>   # emergency access
docker compose run --rm --no-deps snugshelf snugshelf db backup       # with the server stopped
docker compose run --rm --no-deps snugshelf snugshelf db restore /config/backups/<archive>
```

## Development

Prerequisites: .NET SDK 10, Node.js 24, Docker (for the test containers with PostgreSQL and PgBouncer,
local or as a remote Docker context).

| Part | Technology |
|---|---|
| Server | ASP.NET Core / .NET 10, Minimal APIs, EF Core |
| Database | PostgreSQL 18/19 (default) or SQLite |
| WebUI | React, TypeScript, Vite, TanStack Query/Router, hls.js, i18next |
| Media | jellyfin-ffmpeg (FFmpeg/ffprobe) |
| Tests | xUnit v3 (Microsoft.Testing.Platform), Vitest, Playwright |

```sh
node .claude/verify.js                     # build and test everything (build, lint, unit, integration, E2E)
VERIFY_LEVEL=quick node .claude/verify.js  # faster run without integration tests and E2E
```

Run locally: build the WebUI (`cd web && npm ci && npm run build`, lands in
`src/Snugshelf.Server/wwwroot`), then `dotnet run --project src/Snugshelf.Server` (port 8420, data under
`.local/`). For the E2E tests run `cd web && npx playwright install chromium` once.

Layout:

```
src/
  Snugshelf.Server/             host: endpoints, auth, SSE, jobs, backup, static WebUI
  Snugshelf.Core/               domain and contracts, without infrastructure
  Snugshelf.Data/               EF Core, shared model
  Snugshelf.Data.Postgres/      Postgres provider and migrations
  Snugshelf.Data.Sqlite/        SQLite provider and migrations
  Snugshelf.Scanning/           scan, watcher, name parser, ffprobe
  Snugshelf.Metadata/           metadata refresh, Discover, images, age ratings
  Snugshelf.Streaming/          playback decision, transcoding, HLS, subtitles
  Snugshelf.Cleanup/            deletion rules, candidates, trash
  Snugshelf.Integrations/       requests, media managers, feeds
  Snugshelf.Import/             import of the watch history, matching, self-import
  Snugshelf.Addons.Abstractions/ addon contract
  Snugshelf.Addons.Video/       first-party addon: library types movies, series and clips
  Snugshelf.Addons.YouTube/     first-party addon: library type YouTube
  Snugshelf.Addons.Nfo/         first-party addon: metadata from NFO files and local images
  Snugshelf.Addons.Tmdb/        first-party addon: metadata and catalogue from TMDB
  Snugshelf.Addons.Arr/         first-party addon: Sonarr and Radarr
  Snugshelf.Addons.Plex/        first-party addon: import from Plex
tests/                          one test project per project, integration and architecture tests
web/                            WebUI
deploy/                         Compose examples
docs/                           planning and operation
tools/                          scripts for build, migrations, licenses, benchmarks
```

Model changes need migrations for both providers: `tools/add-migration.sh <Name>`.

## Documentation

| Topic | File |
|---|---|
| Architecture, API, security, configuration | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) |
| Image, pipeline, operation | [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) |
| Milestones | [docs/ROADMAP.md](docs/ROADMAP.md) |
| Data model and database | [docs/features/DATA_MODEL.md](docs/features/DATA_MODEL.md), [docs/features/DATABASE.md](docs/features/DATABASE.md) |
| Playback and transcoding | [docs/features/PLAYBACK.md](docs/features/PLAYBACK.md) |
| Deletion rules | [docs/features/DELETION_RULES.md](docs/features/DELETION_RULES.md) |
| Import of the history | [docs/features/IMPORT.md](docs/features/IMPORT.md) |
| Decisions | [docs/OPEN_QUESTIONS.md](docs/OPEN_QUESTIONS.md) |

## License

[AGPL-3.0](LICENSE.md). Anyone who modifies Snugshelf and offers it to others over the network must
provide the source code; the "About" page links to it. Third-party components, including jellyfin-ffmpeg (GPL-3.0):
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
