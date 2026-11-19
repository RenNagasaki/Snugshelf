# Build, Pipeline und Deployment

> Build: GitLab-Pipeline (D3). Auslieferung: öffentliches Docker-Image auf GHCR (D23). Betrieb: docker-compose als Standard, Kubernetes als Option. Snugshelf ist ein Produkt für beliebige Betreiber (D16). Die <redacted> steht nur unten unter „Machbarkeitsprüfung“.

## Docker-Image (multi-stage)

Quelle: [`Dockerfile`](../Dockerfile) (M0 T5), Build-Kontext gefiltert über `.dockerignore`. Die Eckpunkte:
- **Cross-Build:** Web (`node:24-alpine`) und .NET (`sdk:10.0`) bauen mit `--platform=$BUILDPLATFORM` genau einmal, ohne QEMU. Das .NET-Ergebnis ist **portabel** (framework-dependent, ohne `-a`/RID), dieselben Dateien laufen auf amd64 und arm64. Ein RID-spezifischer Restore würde `packages.lock.json` um Laufzeit-Abschnitte erweitern und `--locked-mode` brechen. Nur die Runtime-Stufe (`aspnet:10.0`, Ubuntu 24.04 „noble“) baut je Zielplattform, ihre `RUN`-Schritte unter arm64 über binfmt.
- **Restore-Cache:** Eine Hilfsstufe kopiert nur `*.csproj` und `packages.lock.json` aus `src/`, der Restore-Layer (`dotnet restore --locked-mode`) läuft also nur bei Paketänderungen neu.
- **Version:** `--build-arg VERSION` → `/p:Version`, `SOURCE_REVISION` → `/p:SourceRevisionId` (SemVer-Build-Metadaten, `/system/info` lässt sie weg). OCI-Labels für Version, Revision und Lizenz.
- **Runtime-Pakete:** `tools/install-jellyfin-ffmpeg.sh` (Version gepinnt, unten) und `tools/install-postgresql-client.sh` (`postgresql-client-18` und `-19` aus PGDG für Backup und Restore passend zum Server; bis zur GA von PG 19 mit der Komponente „19“ von noble-pgdg, Spike c). Beide entfernen `curl` und `gnupg` wieder, wenn sie sie selbst installiert haben.
- **CLI:** `tools/snugshelf` liegt als `/usr/local/bin/snugshelf` im Image (`exec dotnet /app/Snugshelf.Server.dll "$@"`), damit `docker exec <c> snugshelf …` geht (D5, D41).
- **Ordner und Benutzer:** `/config`, `/cache` und `/transcode` werden vor `VOLUME` angelegt und UID 1000 gegeben, sonst übernehmen Named Volumes root als Besitzer. `USER 1000:1000` (D24). `ASPNETCORE_HTTP_PORTS` ist geleert, der Port kommt nur aus `Http:Port`.
- **Healthcheck:** `HEALTHCHECK --start-period=10m --interval=30s --timeout=5s CMD ["snugshelf", "healthcheck"]`. Der Unterbefehl zweigt vor dem Aufbau des Hosts ab, liest nur `Http:Port`, `Http:BindAddress` und das Schema (https, sobald `Http:CertificatePath` gesetzt ist) und ruft `/health/live` mit 3 s Timeout auf: auf `127.0.0.1` (bei `::` auf `[::1]`, bei einer festen Bind-Adresse auf diese), bei https ohne Zertifikatsprüfung, weil das Zertifikat auf den Hostnamen lautet. Kein Host, keine DB, kein Start-Lock. Health-Endpunkte liegen immer ohne BaseUrl-Präfix, aspnet enthält kein curl. `start-period` deckt Migration und Backup ab.
- **Gemessen (2026-11-18, arm64 lokal unter Colima):** Start ohne DB, `snugshelf healthcheck` → `healthy`, `id` → 1000:1000, ffmpeg `8.1.3-Jellyfin`, `pg_dump` 18.7 und 19rc2, `Europe/Berlin` aus `TZ`. `/config` als root-eigenes tmpfs → Exit 73 mit `chown -R 1000:1000`-Hinweis. amd64 prüft die Pipeline (`smoke:image`).
- **Gemessen in der Pipeline (2026-11-18, `5dac5ab`, ohne Build-Cache):** `build:image` rund 4 min, davon der arm64-Runtime-Schritt (jellyfin-ffmpeg und postgresql-client unter QEMU) 205 s, amd64 41 s. Web und .NET bauen einmal. `smoke:image` grün auf amd64 und arm64. Trivy 0.76.2: 0 HIGH/CRITICAL auf beiden Plattformen (Ubuntu 24.04 mit 150 Paketen, `Snugshelf.Server.deps.json`, .NET- und ASP.NET-Runtime 10.0.15). Der Registry-Cache `:buildcache` entsteht im ersten Lauf, ab dem zweiten entfallen unveränderte Schritte.
- **Lokal bauen ohne buildx-Plugin** (z. B. Colima): `docker run --rm -v /var/run/docker.sock:/var/run/docker.sock -v "$PWD":/work -w /work docker:27 docker buildx build --load -t snugshelf:local .`

**GPU:** Das Image enthält nur die FFmpeg-Seite. Treiber und Device liefert der Host:
- docker-compose, NVIDIA: `deploy.resources.reservations.devices: [{driver: nvidia, count: 1, capabilities: [gpu]}]` (NVIDIA Container Toolkit auf dem Host)
- docker-compose, VAAPI/QSV: `devices: ["/dev/dri:/dev/dri"]` und `group_add: ["<GID von render>"]`
- Kubernetes: `runtimeClassName: nvidia` + `nvidia.com/gpu: 1` bzw. ein Device-Plugin für `/dev/dri`

**Plattformen:** `linux/amd64` und `linux/arm64` (per `docker buildx`). NVENC gibt es nur auf amd64.

**jellyfin-ffmpeg (Spike b, M0, geprüft 2026-11-18 an den Paketlisten des Repos):**
- Quelle: `https://repo.jellyfin.org/ubuntu`, Suite `noble`, Komponente `main` ([Release](https://repo.jellyfin.org/ubuntu/dists/noble/Release), Architekturen amd64, armhf, arm64). Schlüssel `https://repo.jellyfin.org/jellyfin_team.gpg.key`, per `gpg --dearmor` nach `/etc/apt/keyrings/jellyfin.gpg`, Quelle im deb822-Format in `/etc/apt/sources.list.d/jellyfin.sources` mit `Signed-By:` darauf (so wie das offizielle [install-debuntu.sh](https://repo.jellyfin.org/install-debuntu.sh)).
- Paket **`jellyfin-ffmpeg8`**, Stand `8.1.3-2-noble` für **amd64 und arm64** ([binary-amd64/Packages](https://repo.jellyfin.org/ubuntu/dists/noble/main/binary-amd64/Packages), [binary-arm64/Packages](https://repo.jellyfin.org/ubuntu/dists/noble/main/binary-arm64/Packages)). Es ersetzt die Pakete 5 bis 7 (`Conflicts`/`Replaces`). `tools/install-jellyfin-ffmpeg.sh` pinnt die Version, die „Über“-Seite nennt den Quell-Tag (GPL).
- Pfade: `/usr/lib/jellyfin-ffmpeg/ffmpeg`, `ffprobe` und `vainfo`, Bibliotheken in `/usr/lib/jellyfin-ffmpeg/lib` ([debian/jellyfin-ffmpeg8.install](https://github.com/jellyfin/jellyfin-ffmpeg/blob/jellyfin/debian/jellyfin-ffmpeg8.install)).
- GPU-Teile kommen im Paket mit, nicht als apt-Abhängigkeit: libva, libdrm, libvpl, Vulkan/libplacebo, auf amd64 zusätzlich Intel `iHD` und `i965`, vpl-gpu-rt und der Mesa-Treiber `radeonsi`, auf arm64 rkmpp und librga ([docker-build.sh](https://github.com/jellyfin/jellyfin-ffmpeg/blob/jellyfin/docker-build.sh)). NVENC lädt den NVIDIA-Treiber zur Laufzeit vom Host (Container Toolkit), im Paket liegt keine NVIDIA-Bibliothek. Apt-Abhängigkeiten sind nur Codec- und Systembibliotheken plus `ocl-icd-libopencl1 | libopencl1`.

## GitLab-Pipeline

Quelle: [`.gitlab-ci.yml`](../.gitlab-ci.yml) (M0 T5). Stufen `test → build → verify → publish`, Scan und Smoke-Test laufen **vor** dem Publish.

| Job | Stufe | Inhalt |
|---|---|---|
| `probe:runner` | `.pre` | misst die Runner-Annahmen (Spike e, unten): buildx, binfmt arm64, buildkit mit `network=host`, Auflösung der Registry, Service-Aliase und Ports. `allow_failure`, meldet nur. Seit der Messung (2026-11-18) `when: manual`, für Änderungen am Runner |
| `test:server:pg18`, `test:server:pg19` | test | `dotnet test --solution` gegen einen Postgres-Service (D25), JUnit über `--report-xunit-junit`. Vorher `tools/install-jellyfin-ffmpeg.sh` (dasselbe ffmpeg wie im Image). Host: Alias `postgres`, sonst `localhost`. Die Pooler- und Versionstests (T6, D59) starten PgBouncer und `postgres:17` per Testcontainers im dind-Sidecar: Der Job setzt `DOCKER_HOST`/TLS wie `.dind`, wartet auf die Zertifikate und schaltet Ryuk ab (`TESTCONTAINERS_RYUK_DISABLED`). PG 19 bis zur GA als `postgres:19rc2` mit `allow_failure` (Spike c). Zwei Jobs statt `parallel:matrix`, damit nur der 19er-Zweig `allow_failure` trägt |
| `test:web` | test | `npm ci`, `api:check`, `lint`, `typecheck`, `test` |
| `openapi:check` | test | `tools/export-openapi.sh` (Debug-Build schreibt `docs/api/openapi.json`), dann `git diff --exit-code` |
| `license:check` | test | `tools/check-licenses.sh`: NuGet (`nuget-license`, Tool-Manifest `.config/dotnet-tools.json`) und npm-`production` (`license-checker-rseidelsohn`) gegen `tools/licenses/allowed.json`, Ausnahmen nur in `tools/licenses/exceptions.json` mit Begründung. Erzeugt `THIRD-PARTY-NOTICES.md` als Artefakt. Node kommt per `tools/ci/install-node.sh` ins SDK-Image |
| `migrations:check` | test | `tools/check-migrations.sh`: `has-pending-model-changes` für beide Provider, dazu gleiche Migrationen in beiden (T6) |
| `build:image` | build | binfmt arm64, `buildx` (docker-container, `network=host`), `linux/amd64,linux/arm64`, Registry-Cache `:buildcache`, Push als `:<short-sha>`. Zwei Aufrufe nacheinander: erst Bau mit Cache-Export (`--output type=cacheonly`), dann Push aus dem Builder-Cache ohne Provenance-Attestation (`--provenance=false`) mit bis zu 3 Versuchen. Grund: Im gemeinsamen Aufruf ließ buildkit am 2026-11-18 zweimal das amd64-Manifest aus, die Registry wies das Attestation-Manifest mit `MANIFEST_BLOB_UNKNOWN` ab (Pipelines #488, #489, Registry-Log). Version: Tag ohne `v`, sonst `<VersionPrefix>-edge.<Pipeline-IID>` |
| `smoke:image` | verify | je Plattform: Start mit SQLite und mit `postgres:18` (Docker-Netz im dind), `snugshelf healthcheck`, `database.lock`, UID/GID 1000, ffmpeg und `pg_dump`. Eine zweite Instanz auf derselben DB endet mit Exit 75, ohne Connection-String mit 78, ein root-eigenes `/config` mit 73 und `chown`-Hinweis. Lokal nachgestellt am 2026-11-18 (arm64, `snugshelf:local`), dazu `db upgrade` bei laufendem Server → 75. Container- und Netzwerknamen tragen die Job-ID, `after_script` entfernt beide: Die Docker-Daten des dind liegen als hostPath auf <redacted> und überleben den Job (am 2026-11-18 scheiterte der arm64-Lauf an `snugnet` aus dem amd64-Lauf) |
| `scan:trivy` | verify | `aquasec/trivy:0.76.2`, beide Plattformen ausdrücklich, Bericht HIGH/CRITICAL, blockiert Releases bei behebbaren CRITICAL |
| `e2e` | verify | ab T14 (Playwright gegen den Container, mit BaseUrl-Präfix und axe) |
| `publish:edge` | publish | nur auf dem Standardbranch: dasselbe Manifest bekommt `:edge` (`buildx imagetools create`), kein Neubau |
| `publish:release` | publish | mit dem ersten Release-Tag, siehe „Veröffentlichung“ |

**Allgemein:**
- NuGet- und npm-Caches laufen über GitLab-Cache-Keys (`Directory.Packages.props` + `packages.lock.json` des Servers, `web/package-lock.json`).
- **Versionierung:** SemVer per Git-Tag. Die Version wird über `/p:Version` ins Assembly geschrieben und von `/api/v1/system/info` gemeldet (die Apps prüfen damit die Kompatibilität, `minClientVersion`). Lokal gilt `0.1.0-dev` aus `Directory.Build.props`.
- Die `needs` prüft der CI-Lint von GitLab (`CI/CD › Pipelines › CI lint` oder `glab ci lint`).

## Veröffentlichung (D23)

- **Ziel-Registry: GHCR** (`ghcr.io/<owner>/snugshelf`). `publish:release` (GitLab) **kopiert das geprüfte Manifest per Digest** nach GHCR (`docker buildx imagetools create` oder `crane copy`, GHCR-Token als maskierte CI-Variable). Es wird nicht neu gebaut, das GHCR-Image ist also genau das Artefakt, das e2e und trivy geprüft haben. Der GitHub-Mirror dient nur dem Quellcode und ist der Standard für `sourceUrl` (AGPL §13). Die eigene GitLab-Registry bleibt für `:edge` und CI-Zwischenstände.
- **Tags:** `:1.2.3`, `:1.2`, `:1`, `:latest` nur bei Release-Tags. `:edge` vom Hauptbranch.
- **Multi-Arch:** ein Manifest für `linux/amd64` und `linux/arm64`.
- **Signatur und SBOM:** `cosign sign` per Digest auf GHCR (keyless über `id_tokens: {SIGSTORE_ID_TOKEN: {aud: sigstore}}` oder mit Projektschlüssel) für jedes Release-Image, SBOM je Plattform per `trivy image --platform <p> --format cyclonedx` als Release-Artefakt und als Attestation am Image.
- **GPL-Pflichten für jellyfin-ffmpeg:** „Über“-Seite und `THIRD-PARTY-NOTICES` verlinken die genaue Quell-Version (Tag) des gebündelten Pakets.
- **Release-Notes:** aus den Commits seit dem letzten Tag, mit einem eigenen Abschnitt für Breaking Changes und nötige Migrationen.

## Betrieb allgemein: docker-compose

Das ist der Standardweg für Betreiber. Im Repo liegen zwei Beispiele (seit T6, geprüft mit `docker compose config`):
- `deploy/docker-compose.yml`: Server + `postgres:18` (Standard, D25). Ab PG 18 setzt das offizielle Image `PGDATA=/var/lib/postgresql/18/docker` und `VOLUME /var/lib/postgresql`, das Volume gehört also nach `pgdata:/var/lib/postgresql`, **nicht** nach `…/data` (sonst Startfehler bzw. Daten in einem anonymen Volume)
- `deploy/docker-compose.sqlite.yml`: nur der Server, `SNUGSHELF__Database__Provider=sqlite`

**Start und Exit-Codes:** Ohne Connection-String startet der Standard-Provider Postgres nicht (kein stiller Rückfall auf SQLite). Der Container endet beim Start mit einem eigenen Code, damit Betreiber und Orchestrierung den Grund sehen: 78 Konfiguration oder unpassende DB (Version, Pooler D59, anderer Provider in `/config/database.lock`, `pg_trgm` ohne Rechte), 73 Ordner nicht schreibbar, 69 DB nicht erreichbar, 75 eine andere Instanz hält den Start-Lock (D26, auch wenn der Lock im Betrieb verloren geht), 65 Schema passt nicht (ausstehende Migrationen bei `Database:AutoMigrate=false`, dann `docker compose run --rm snugshelf snugshelf db upgrade` bei gestopptem Server, oder ein neueres Schema als das Image), 70 Migration gescheitert, 74 Schlüssel in `/config/keys` unlesbar oder nicht schreibbar (Data-Protection-Ring fehlt oder stammt aus einer anderen Installation, Datei beschädigt; der Server ersetzt sie nie selbst, `/config/keys` gehört aus demselben Backup wie die DB zurück). Die Meldung steht im Log.

**Ersteinrichtung (D18):** Nach dem ersten Start steht das Setup-Token im Log (`docker compose logs snugshelf`) und in `/config/setup-token`. Für unbeaufsichtigte Installationen den Admin per `SNUGSHELF__Setup__AdminUser` + `SNUGSHELF__Setup__AdminPassword_FILE` vorbelegen.

**Admin-Passwort vergessen (D38):** `docker compose exec snugshelf snugshelf admin reset-password <user>` (Kubernetes: `kubectl exec`). Den Benutzernamen nennt `snugshelf admin list`. Der Reset-Code steht nur in der Ausgabe dieses Befehls, nicht im Log, und gilt 1 h. Eingelöst wird er auf der Anmeldeseite unter „Code eingeben“. Jeder Notzugang erscheint im Sicherheits-Audit (`ResetViaCli`) und als Admin-Hinweis.

**Benutzer im Container (D24):** Das Image läuft als UID/GID 1000. Gehören die Medien einem anderen User, setzt der Betreiber `user: "<uid>:<gid>"` in compose (bzw. `securityContext.runAsUser`/`runAsGroup` in Kubernetes). Die Gruppe für `/dev/dri` kommt per `group_add` dazu. Ein schon angelegtes Volume mit anderem Besitzer muss der Betreiber per `chown` anpassen, die Startprüfung nennt den Befehl. In Kubernetes zusätzlich `securityContext.fsGroup` setzen.

**Eine Instanz (D26):** Nie zwei Snugshelf-Container auf dieselbe DB. In Kubernetes `replicas: 1` und `strategy: Recreate`, ein RollingUpdate scheitert am Start-Lock. Kein Pooler (PgBouncer, auch im Session-Modus) vor Postgres, der Start bricht dann ab (D59, [features/DATABASE.md](features/DATABASE.md)).

**Secrets:** DB-Passwort, Plex-Token und *arr-API-Keys lassen sich per WebUI setzen (verschlüsselt in der DB) oder per `*_FILE` übergeben, z. B. `SNUGSHELF__Database__ConnectionString_FILE`, `SNUGSHELF__Import__Plex__Token_FILE`.

**Backup:** Der Server sichert nachts DB und `/config/keys` zusammen nach `/config/backups` ([features/DATABASE.md](features/DATABASE.md)). Bei gestopptem Server zieht `snugshelf db backup` dasselbe Archiv (D55). Der Betreiber kopiert diese Archive zusätzlich auf ein anderes Medium. Ein Backup auf demselben Volume schützt nicht vor dessen Ausfall. Weil die Archive den Key-Ring enthalten, sollte vorher `SNUGSHELF__Backup__Passphrase_FILE` gesetzt sein (ARCHITECTURE §9).

**Nach einem Leck von `/config` oder eines Backup-Archivs:** `POST /admin/keys/rotate` mit `revokeLogins=true` (Standard, D33), danach *arr-API-Keys, Plex-Token und SMTP-Passwort an der Quelle erneuern, denn der Data-Protection-Ring war mit betroffen. Sind nur JWT- und HMAC-Schlüssel geleakt, nicht die DB, reicht `revokeLogins=false`. Betroffen ist dann auch der Pseudonym-Schlüssel (D37): Mit ihm lassen sich Pseudonyme zu bekannten alten UserIds nachrechnen (z. B. aus alten Exporten). Er rotiert bewusst nie, sonst passten alte Pseudonyme nicht mehr zueinander.

**Postgres-Major-Upgrade** (z. B. 18 → 19): Snugshelf stoppen → `snugshelf db backup` (D55) → neuen Postgres-Container mit **leerem** Volume starten → `snugshelf db restore <archiv> --keep-logins` (mit demselben oder einem neueren Image als dem, das das Archiv erzeugt hat, D50; das Archiv ist frisch, ein Widerruf der Anmeldungen ist hier unnötig, D52; die leere Ziel-DB erkennt der Restore selbst) → Snugshelf starten → den angehaltenen Löschlauf freigeben (nach jedem Restore, [features/DELETION_RULES.md](features/DELETION_RULES.md)). Ein In-place-`pg_upgrade` gibt es im offiziellen Image nicht. Unterstützt sind die zwei jüngsten Majors (D25).

**Fernzugriff (D10):** Snugshelf bringt keinen Relay-Dienst mit. Der Betreiber stellt ihn über einen Reverse Proxy mit TLS (Beispielkonfigurationen für Caddy, Traefik und nginx in `deploy/proxy/`) oder über ein VPN bereit. Die Doku nennt:
- die Pflicht-Einstellungen `Http:TrustedProxies` und `Http:BaseUrl`. Ohne `Http:TrustedProxies` greifen `Admin:AllowedNetworks` und Rate-Limits nicht.
- SSE: Pufferung für `/api/v1/events` abschalten (nginx `proxy_buffering off`, der Server sendet zusätzlich `X-Accel-Buffering: no`) und Idle-Timeouts über 30 s.
- Signierte Medien-URLs (`st`, D17) landen in den Access-Logs des Proxys. Ein Session-Token gilt für die Ressourcen seiner Session, solange sie lebt, und wer es hat, kann sie durch Abrufe verlängern. Bild-Tokens gelten höchstens 48 h. Wer die Logs lange aufbewahrt, sollte Query-String und `/stream/…`-Pfad dort maskieren. Snugshelfs eigenes Request-Log maskiert sie selbst.
- HTTP/2 am Proxy, damit offene Event-Streams nicht das Verbindungslimit der Browser aufbrauchen.
- Direktzugriff per HTTP im LAN (D36) nur über die IP oder einen anderen Hostnamen als den des Proxys. HSTS gilt laut MDN für alle Ports eines Hosts: Hat der Browser es einmal unter `https://snugshelf.example.com` gesehen, erzwingt er auch für `http://snugshelf.example.com:8420` HTTPS, und der Zugriff scheitert.
- Manche CDN-Proxys schließen Video in ihren Nutzungsbedingungen aus. Beispiel Cloudflare: Video über das CDN ist nur mit Cloudflare-Diensten wie Stream/R2 bzw. im Enterprise-Plan erlaubt ([Service-Specific Terms](https://www.cloudflare.com/service-specific-terms-application-services/), [Delivering Videos with Cloudflare](https://developers.cloudflare.com/fundamentals/reference/policies-compliances/delivering-videos-with-cloudflare/), Stand 2026-11-17).

## Parallelbetrieb neben Plex/Jellyfin (D13, D21)

- **Gleiche Medien-Mounts, read-only.** Snugshelf braucht keine Umbenennung. Gelöscht wird über `DeleteViaArr`, dafür reichen read-only-Mounts für Snugshelf. Sonarr/Radarr selbst brauchen dann Schreibrechte auf dieselben Dateien (im Parallelbetrieb ohnehin gegeben).
- **Port:** Snugshelf nutzt 8420 und kollidiert nicht mit Plex (32400) oder Jellyfin (8096).
- **Webhook:** In Sonarr/Radarr den Snugshelf-Webhook **zusätzlich** zum bestehenden Connector anlegen (`/api/v1/hooks/arr/{instanceId}`, mit Username/Password aus der Integration).
- **Import:** Import-Quelle mit `ParallelMode` und Zeitplan (z. B. nächtlich) anlegen. Dann prüft Snugshelf vor jedem Löschen die Historie und die laufenden Sessions der Quelle.
- **Andere Lösch-Werkzeuge abschalten:** Maintainerr o. ä. vor dem Scharfschalten eigener Lösch-Regeln abschalten. Sonst löschen zwei Engines, und jede Löschung wirkt auch im parallelen Server.
- **GPU teilen:** Consumer-GPUs haben ein NVENC-Sitzungslimit, das sich beide Server teilen. Snugshelf fällt dann pro Session auf Software zurück.
- **Papierkorb:** `MoveToTrash` legt `.snugshelf-trash` in den Bibliotheksordnern an. Ob Plex/Jellyfin und *arr Punkt-Ordner ignorieren, wird in M4 geprüft und hier festgehalten. Bis dahin im Parallelbetrieb `DeleteViaArr` verwenden.
- **Nicht-Ziel:** Snugshelf schreibt keinen Status in den anderen Server zurück.
- Wer den alten Server abschaltet, schaltet `ParallelMode` an der Import-Quelle ab. Nach dem endgültigen Umzug die Quelle archivieren (`DELETE`, D44), nicht löschen und neu anlegen. Wieder eingeschaltet wird sie über Reaktivieren (D46). `purge` nur, wenn die übernommene Zuordnung weg soll.

## Machbarkeitsprüfung: Betrieb beim Autor (Skizze für `<redacted>-cluster/k8s/<name>/`)

> Nur ein Beispiel-Betreiber (D16). Nichts hier ist eine Produktanforderung. Es zeigt nur, dass die Produktentscheidungen in dieser Umgebung umsetzbar sind. Die Manifeste entstehen im Repo `<redacted>-cluster`, nicht hier.

- Build: GitLab CE `gitlab.example.org` (Repo `private/snugshelf`), Registry `registry.example.org`, Runner = k8s-Executor mit DinD auf <redacted>. Betrieb im k3s-Cluster über ArgoCD.
- **Runner (Spike e, M0, gelesen 2026-11-18 aus `<redacted>-cluster/k8s/gitlab/runner.yaml`, gemessen von `probe:runner` am 2026-11-18, Ergebnis im nächsten Punkt):** gitlab-runner v18.10.1, Kubernetes-Executor, `privileged = true` für Runner und Build-Container, `docker:27-dind` ist als **globaler Service für jeden Job** eingetragen (auch Test-Jobs bekommen den DinD-Sidecar), `concurrent = 1`, Job-Pods nur auf `k3s-<redacted>`, Speicherlimit 16 GiB je Container. Job-Services (Postgres, PgBouncer) teilen beim Kubernetes-Executor den Pod, sind also über `localhost` erreichbar und brauchen verschiedene Ports. Folgen für die Pipeline: Docker-Jobs deklarieren keinen eigenen dind-Service (der globale belegt schon `docker:2376`). `DOCKER_HOST=tcp://docker:2376` und die TLS-Variablen setzt die Pipeline selbst (Vorlage `.dind`, mit Warten auf die Zertifikate in `/certs/client`): Im ersten Lauf (2026-11-18) kam die `environment` des Runners nicht im Job an, der Client suchte den Unix-Socket. Ursache im Manifest: `environment = [...]` steht hinter der Tabelle `[runners.kubernetes.build_container_security_context]` und gehört in TOML damit zu ihr, nicht zu `[[runners]]`. `sd-mcp-server` setzt die Variablen deshalb ebenfalls selbst, und buildkit läuft mit `--driver-opt network=host`. Sonst sähe der buildkit-Container im dind-Daemon nicht die `host_aliases` des Pods und schöbe die Registry-Pushes über Cloudflare (100-MB-Limit). Der Probe-Job vergleicht die Auflösung von `$CI_REGISTRY` im Pod, mit und ohne Host-Netz. `binfmt --install arm64` registriert QEMU im Kernel von <redacted> bis zum nächsten Neustart.
- **Gemessen von `probe:runner` (2026-11-18, Pipeline auf `aad7f8a`):** <redacted> ist amd64 mit 12 CPUs und 32 GB. dind 27.5.1 antwortet über `tcp://docker:2376` mit TLS, sobald die Pipeline die Variablen selbst setzt. `buildx` v0.20.1 ist im Image `docker:27`. `tonistiigi/binfmt:qemu-v10.2.3 --install arm64` funktioniert, arm64-Container laufen. `docker buildx create` scheitert mit TLS aus der Umgebung („could not create a builder instance with TLS data loaded from environment“), deshalb vorher `docker context create` und den Builder auf diesem Context anlegen (so auch die GitLab-Doku). `$CI_REGISTRY` löst im Pod und in einem dind-Container mit `--network host` auf 192.0.2.1 auf (Ingress), ohne Host-Netz auf eine Cloudflare-Adresse (IPv6). Damit ist `network=host` für buildkit nötig. Service-Aliase (`postgres`, `pgbouncer`, `docker`) stehen per `hostAliases` als 127.0.0.1 in `/etc/hosts`, Postgres war über `localhost:5432` erreichbar. PgBouncer (`edoburu/pgbouncer:v1.26.1-p0`, `LISTEN_PORT=6432`) war auf `localhost:6432` nicht erreichbar, das klärt T6 zusammen mit der Pooler-Erkennung.
- Der Registry-Push geht über `host_aliases` direkt ans Ingress. Das Image (aspnet + ffmpeg ≈ 400 MB) würde sonst am Cloudflare-Limit von 100 MB scheitern. Das ist schon so eingerichtet.
- `concurrent = 1` und die langsame <redacted>-Platte machen Pipelines zäh. Der DinD-Layer-Cache bleibt erhalten (hostPath auf <redacted>).
- Deployment `strategy: Recreate` (eine Instanz, D26), `zone=sensitive` (GPU und Medien-Platten).
- **Postgres** als eigenes StatefulSet (`postgres:18`) im selben Namespace, Datenverzeichnis auf **<redacted>**. Passwort per External Secret aus Vault, an den Server über `SNUGSHELF__Database__ConnectionString_FILE`.
- Volumes: `/config` und `/transcode` auf **<redacted>**, `/cache` auf <redacted> oder <redacted>, Medien <redacted> … g read-only. Sollen Lösch-Regeln direkt löschen, braucht es die betroffenen Mounts read-write. Mit `DeleteViaArr` reicht read-only.
- Ingress `snugshelf.internal.example.org`, Image-Tag per ArgoCD-Image-Updater oder Renovate.
- Backup: Der Server erstellt nachts selbst ein Backup in `/config/backups` (DB + Schlüssel), danach greift das bestehende Backup-Namespace.
