> German version, snapshot of 2026-11-30. The English [README.md](README.md) is the source.

# Snugshelf

Selbst gehosteter Medienserver für Filme und Serien, mit WebUI und einer offenen REST-API für eigene Apps.
Gedacht als Alternative zu Plex: Bibliotheken, Wiedergabe mit Transcoding, mehrere User mit Rechten je
Bibliothek, Import der Wiedergabe-Historie aus einem bestehenden Server und automatische Lösch-Regeln mit
Ausnahmen.

> **Stand:** in Entwicklung. Die Meilensteine M0 bis M4 sind umgesetzt, M5 (App-Bereitschaft,
> Veröffentlichung) ist offen. Ein fertiges Image auf GHCR gibt es noch nicht, das Image wird bis dahin
> selbst gebaut (unten). Details: [docs/ROADMAP.md](docs/ROADMAP.md).

## Funktionen

- **Bibliotheken mit genau einem Typ** (Filme oder Serien), je Bibliothek mehrere Ordner, z. B. über
  mehrere Platten verteilt. Scan per Zeitplan und Dateisystem-Watcher.
- **Metadaten** von TMDB, aus NFO-Dateien und lokalen Bildern, Fix-Match, feste Felder, Altersfreigaben
  je Land.
- **Wiedergabe im Browser:** Direct Play, Remux oder Transcoding nach HLS-fMP4, Hardware-Encoding über
  NVENC, VAAPI oder QSV, Untertitel, Spurwahl nach Sprachpräferenz, Fortschritt und Vorschaubilder.
- **Mehrere User:** Einladungen, Rechte je Bibliothek, Altersgrenzen, Gäste, Geräte- und Sitzungsverwaltung.
- **Import der Wiedergabe-Historie** (zuerst aus Plex): nur lesend, wiederholbar, auch im Parallelbetrieb
  neben dem alten Server.
- **Automatische Löschung:** Regeln mit Vorschau, DryRun, Schonfrist, Behalten-Markierungen, Papierkorb
  und Lösch-Audit. Bei Sonarr/Radarr-verwalteten Bibliotheken löscht Snugshelf über *arr.
- **Sonarr/Radarr-Anbindung** mit Webhook und Pfad-Abbildung.
- **Backup und Restore** von Datenbank und Schlüsseln, nächtlich und per CLI.
- **API-first:** Die WebUI nutzt nur die öffentliche API unter `/api/v1` (OpenAPI 3.1 in
  [docs/api/openapi.json](docs/api/openapi.json)), Echtzeit-Events per Server-Sent Events.
- **Öffentlich betreibbar** hinter einem Reverse Proxy oder VPN: Rate-Limits, Security-Header, signierte
  Medien-URLs, Setup-Token für die Ersteinrichtung.
- Oberfläche auf Deutsch und Englisch.

## Betrieb mit Docker Compose

Snugshelf läuft als ein Container auf Port **8420**, als UID/GID 1000. Daten liegen in `/config`, `/cache`,
`/transcode`, Medien unter `/media`. Im Ordner [deploy/](deploy/) liegen zwei Beispiele:

| Datei | Aufbau |
|---|---|
| [`deploy/docker-compose.yml`](deploy/docker-compose.yml) | Snugshelf + PostgreSQL 18 (Standard) |
| [`deploy/docker-compose.sqlite.yml`](deploy/docker-compose.sqlite.yml) | nur Snugshelf mit SQLite, für kleine Einzelinstallationen |

1. Image bauen (solange es kein veröffentlichtes gibt):
   ```sh
   docker buildx build --load -t snugshelf:local .
   ```
2. Neben `deploy/docker-compose.yml` eine `.env` anlegen:
   ```sh
   SNUGSHELF_IMAGE=snugshelf:local
   POSTGRES_PASSWORD=<langes Zufallspasswort>
   ```
3. Den Medienpfad (`/srv/media`) in der Compose-Datei anpassen, dann starten:
   ```sh
   docker compose up -d
   ```
4. Das Setup-Token aus dem Log holen (`docker compose logs snugshelf`, alternativ `/config/setup-token`)
   und `http://<host>:8420` im Browser öffnen.

Wichtig für den Betrieb:

- **Genau eine Snugshelf-Instanz je Datenbank**, kein Pooler wie PgBouncer davor. Eine zweite Instanz
  startet nicht.
- Medien dürfen read-only gemountet sein, solange Lösch-Regeln über Sonarr/Radarr löschen.
- Einstellungen kommen per Umgebungsvariable mit Präfix `SNUGSHELF__` (z. B.
  `SNUGSHELF__Database__Provider=sqlite`), Secrets auch als Datei über `*_FILE`.
- Für Hardware-Transcoding das Gerät an den Container geben (NVIDIA Container Toolkit oder `/dev/dri`)
  und `SNUGSHELF__Transcode__Hardware` setzen.
- Bei Startfehlern endet der Container mit einem eigenen Exit-Code (Konfiguration, DB nicht erreichbar,
  Schema, Start-Lock …), die Meldung steht im Log.

Fernzugriff, Reverse Proxy, GPU, Backup, Restore, Postgres-Upgrade, Exit-Codes und Parallelbetrieb
neben Plex oder Jellyfin: [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).

### CLI

Im Image liegt die CLI `snugshelf`, z. B.:

```sh
docker compose exec snugshelf snugshelf admin reset-password <user>   # Notzugang
docker compose run --rm --no-deps snugshelf snugshelf db backup       # bei gestopptem Server
docker compose run --rm --no-deps snugshelf snugshelf db restore /config/backups/<archiv>
```

## Entwicklung

Voraussetzungen: .NET SDK 10, Node.js 24, Docker (für die Testcontainer mit PostgreSQL und PgBouncer,
lokal oder als entfernter Docker-Context).

| Teil | Technik |
|---|---|
| Server | ASP.NET Core / .NET 10, Minimal APIs, EF Core |
| Datenbank | PostgreSQL 18/19 (Standard) oder SQLite |
| WebUI | React, TypeScript, Vite, TanStack Query/Router, hls.js, i18next |
| Medien | jellyfin-ffmpeg (FFmpeg/ffprobe) |
| Tests | xUnit v3 (Microsoft.Testing.Platform), Vitest, Playwright |

```sh
node .claude/verify.js                     # bauen und alles testen (Build, Lint, Unit, Integration, E2E)
VERIFY_LEVEL=quick node .claude/verify.js  # schneller Lauf ohne Integrationstests und E2E
```

Lokal starten: WebUI bauen (`cd web && npm ci && npm run build`, landet in
`src/Snugshelf.Server/wwwroot`), dann `dotnet run --project src/Snugshelf.Server` (Port 8420, Daten unter
`.local/`). Für die E2E-Tests einmal `cd web && npx playwright install chromium`.

Aufbau:

```
src/
  Snugshelf.Server/             Host: Endpunkte, Auth, SSE, Jobs, Backup, statische WebUI
  Snugshelf.Core/               Domäne und Verträge, ohne Infrastruktur
  Snugshelf.Data/               EF Core, gemeinsames Modell
  Snugshelf.Data.Postgres/      Postgres-Provider und Migrationen
  Snugshelf.Data.Sqlite/        SQLite-Provider und Migrationen
  Snugshelf.Scanning/           Scan, Watcher, Namens-Parser, ffprobe
  Snugshelf.Metadata/           TMDB, NFO, Bilder, Altersfreigaben
  Snugshelf.Streaming/          Wiedergabe-Entscheidung, Transcoding, HLS, Untertitel
  Snugshelf.Cleanup/            Lösch-Regeln, Kandidaten, Papierkorb
  Snugshelf.Integrations/       Sonarr/Radarr
  Snugshelf.Import/             Import der Wiedergabe-Historie (Plex)
  Snugshelf.Addons.Abstractions/ Addon-Vertrag
  Snugshelf.Addons.Video/       mitgeliefertes Addon: Bibliothekstypen Filme, Serien und Clips
tests/                          je Projekt ein Testprojekt, Integrations- und Architekturtests
web/                            WebUI
deploy/                         Compose-Beispiele
docs/                           Planung und Betrieb
tools/                          Skripte für Build, Migrationen, Lizenzen, Benchmarks
```

Modelländerungen brauchen Migrationen für beide Provider: `tools/add-migration.sh <Name>`.

## Dokumentation

| Thema | Datei |
|---|---|
| Architektur, API, Sicherheit, Konfiguration | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) |
| Image, Pipeline, Betrieb | [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md) |
| Meilensteine | [docs/ROADMAP.md](docs/ROADMAP.md) |
| Datenmodell und Datenbank | [docs/features/DATA_MODEL.md](docs/features/DATA_MODEL.md), [docs/features/DATABASE.md](docs/features/DATABASE.md) |
| Wiedergabe und Transcoding | [docs/features/PLAYBACK.md](docs/features/PLAYBACK.md) |
| Lösch-Regeln | [docs/features/DELETION_RULES.md](docs/features/DELETION_RULES.md) |
| Import der Historie | [docs/features/IMPORT.md](docs/features/IMPORT.md) |
| Entscheidungen | [docs/OPEN_QUESTIONS.md](docs/OPEN_QUESTIONS.md) |

## Lizenz

[AGPL-3.0](LICENSE.md). Wer Snugshelf verändert und anderen über das Netz anbietet, muss den Quellcode
bereitstellen, die „Über“-Seite verlinkt ihn. Fremdkomponenten, darunter jellyfin-ffmpeg (GPL-3.0):
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
