# Build, Pipeline und Deployment

> Build: GitLab-Pipeline (D3). Auslieferung: öffentliches Docker-Image auf GHCR (D23). Betrieb: docker-compose als Standard, Kubernetes als Option. Snugshelf ist ein Produkt für beliebige Betreiber (D16). Die <redacted> steht nur unten unter „Machbarkeitsprüfung“.

## Docker-Image (multi-stage)

```dockerfile
# Cross-Build: SDK- und Node-Stufe laufen auf der Build-Plattform, nur die Runtime je Zielplattform (kein QEMU für dotnet/npm)
# 1) WebUI
FROM --platform=$BUILDPLATFORM node:24-alpine AS web
WORKDIR /web
COPY web/package*.json ./
RUN npm ci
COPY web/ .
RUN npm run build                       # → /web/dist (relative Assets, base: './')

# 2) Server
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json nuget.config Snugshelf.slnx ./
COPY src/*/*.csproj src/*/packages.lock.json ./   # per Skript in die Ordnerstruktur zurücksortiert, dann restore --locked-mode (Layer-Cache)
RUN dotnet restore src/Snugshelf.Server -a $TARGETARCH --locked-mode
COPY . .                                # .dockerignore: web/node_modules, .git, **/bin, **/obj
COPY --from=web /web/dist src/Snugshelf.Server/wwwroot
RUN dotnet publish src/Snugshelf.Server -c Release -a $TARGETARCH -o /app /p:UseAppHost=false

# 3) Runtime (aspnet:10.0 basiert auf Ubuntu 24.04 „noble“)
FROM mcr.microsoft.com/dotnet/aspnet:10.0
# jellyfin-ffmpeg (NVENC/VAAPI/QSV) aus repo.jellyfin.org, Paket jellyfin-ffmpeg8 (Spike b, unten), Binärdateien in /usr/lib/jellyfin-ffmpeg/
# postgresql-client aus dem PGDG-Repo für ALLE unterstützten Majors (18, 19): Backup/Restore wählen den Client passend zum Server
#   (bis zur GA von PG 19 liegt postgresql-client-19 nur in der Komponente „19“ von noble-pgdg, nicht in „main“, Spike c)
RUN ./tools/install-jellyfin-ffmpeg.sh && … install postgresql-client-18 postgresql-client-19 …
COPY --from=build /app /app
# CLI `snugshelf` (D5, D41): Shell-Wrapper `exec dotnet /app/Snugshelf.Server.dll "$@"`, damit `docker exec <c> snugshelf …` geht
COPY --chmod=0755 tools/snugshelf /usr/local/bin/snugshelf
ENV SNUGSHELF__Paths__Config=/config SNUGSHELF__Paths__Cache=/cache SNUGSHELF__Paths__Transcode=/transcode
# Ordner vor VOLUME anlegen und UID 1000 geben, sonst übernehmen Named Volumes root als Besitzer
RUN mkdir -p /config /cache /transcode && chown 1000:1000 /config /cache /transcode && chmod 0770 /config /cache /transcode
VOLUME ["/config", "/cache", "/transcode"]
EXPOSE 8420
# Der Unterbefehl zweigt VOR dem Aufbau des Hosts ab: liest nur Port, Bind-Adresse und Schema (http/https) aus der Konfiguration,
# ruft http(s)://127.0.0.1:{port}/health/live mit 3 s Timeout auf und beendet sich. Bei https ohne Zertifikatsprüfung
# (nur auf Loopback, das Zertifikat lautet auf den Hostnamen). Kein Host, keine DB, kein Start-Lock.
# Health-Endpunkte liegen immer ohne BaseUrl-Präfix (aspnet enthält kein curl). start-period deckt Migration + Backup ab
HEALTHCHECK --start-period=10m --interval=30s --timeout=5s CMD ["snugshelf", "healthcheck"]
USER 1000:1000                          # fest, kein PUID/PGID (D24)
ENTRYPOINT ["dotnet", "/app/Snugshelf.Server.dll"]
```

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

```yaml
stages: [test, build, verify, publish]   # Scan und E2E VOR dem Publish

variables:
  IMAGE: $CI_REGISTRY_IMAGE

test:server:
  stage: test
  image: mcr.microsoft.com/dotnet/sdk:10.0
  parallel:
    matrix: [{ PG_IMAGE: "postgres:18", RUN_SQLITE: "true" }, { PG_IMAGE: "postgres:19", RUN_SQLITE: "false" }]   # D25, SQLite-Tests nur in einem Zweig
  # postgres:19 mit allow_failure bis zur GA. Spike c (2026-11-18): PG 19 ist noch RC 2, GA geplant für den 19.11.2026
  #   (https://www.postgresql.org/about/news/postgresql-187-1712-1616-1520-1425-and-19-rc-2-released-3442/), auf Docker Hub
  #   gibt es nur `postgres:19rc2`, kein `postgres:19`, und `postgresql-client-19` (19~rc2) liegt nur in der Komponente „19“ von noble-pgdg.
  #   Bis dahin läuft der Zweig mit PG_IMAGE `postgres:19rc2`. Nach der GA neu prüfen, dann allow_failure streichen (WORKLOG).
  services: [{ name: $PG_IMAGE, alias: postgres }]   # Integrationstests laufen gegen Postgres UND SQLite
  variables: { POSTGRES_PASSWORD: test, SNUGSHELF_TEST_PG: "Host=postgres;Username=postgres;Password=test" }
  # dasselbe jellyfin-ffmpeg wie im Runtime-Image (nicht Distro-ffmpeg), sonst weichen HLS-fMP4-Flags und Tonemapping ab
  before_script: [./tools/install-jellyfin-ffmpeg.sh]
  script:
    - dotnet test --logger "junit;LogFilePath=../../junit/{assembly}.xml" --collect "XPlat Code Coverage"
  artifacts: { reports: { junit: junit/*.xml } }

test:web:
  stage: test
  image: node:24-alpine
  script: [cd web, npm ci, npm run lint, npm run typecheck, npm test -- --run]

migrations:check:        # beide Provider: Modell und Migrationen müssen übereinstimmen
  stage: test
  image: mcr.microsoft.com/dotnet/sdk:10.0
  script: [dotnet tool restore, ./tools/check-migrations.sh]

openapi:check:            # API-Vertrag: erzeugte openapi.json muss eingecheckt und aktuell sein (ab M0)
  stage: test
  image: mcr.microsoft.com/dotnet/sdk:10.0
  script: [dotnet build, ./tools/export-openapi.sh, git diff --exit-code docs/api/openapi.json]

license:check:            # Lizenzen aller NuGet- und npm-Abhängigkeiten gegen eine AGPL-kompatible Allowlist (D14)
  stage: test
  image: mcr.microsoft.com/dotnet/sdk:10.0   # + Node per before_script
  script: [./tools/check-licenses.sh]   # z. B. dotnet-project-licenses + license-checker, erzeugt auch THIRD-PARTY-NOTICES

build:image:
  stage: build
  image: docker:27
  services: [docker:27-dind]
  script:
    - docker login -u $CI_REGISTRY_USER -p $CI_REGISTRY_PASSWORD $CI_REGISTRY
    - docker run --privileged --rm tonistiigi/binfmt --install arm64   # nur für die RUN-Schritte der arm64-Runtime-Stufe
    - docker buildx create --use --driver docker-container
    - docker buildx build --platform linux/amd64,linux/arm64 --pull -t $IMAGE:$CI_COMMIT_SHORT_SHA --push .

e2e:
  stage: verify
  needs: [build:image]
  # Container starten, Playwright gegen ihn: Ersteinrichtung mit Setup-Token → Bibliothek → Testvideo abspielen,
  # dazu ein Lauf mit BaseUrl-Präfix und axe-Prüfung (Barrierefreiheit)

publish:edge:      { needs: [e2e, scan:trivy], rules: [{ if: '$CI_COMMIT_BRANCH == $CI_DEFAULT_BRANCH' }], … retag → :edge }
publish:release:   { needs: [e2e, scan:trivy], rules: [{ if: '$CI_COMMIT_TAG =~ /^v\d+\.\d+\.\d+$/' }], … siehe „Veröffentlichung“ }

scan:trivy:
  stage: verify
  needs: [build:image]
  image: aquasec/trivy
  script:
    # ohne --platform prüft trivy nur eine Plattform des Multi-Arch-Manifests, deshalb beide ausdrücklich
    - for P in linux/amd64 linux/arm64; do trivy image --platform $P --exit-code 0 --severity HIGH,CRITICAL $IMAGE:$CI_COMMIT_SHORT_SHA; done   # Bericht
    - '[ -z "$CI_COMMIT_TAG" ] || for P in linux/amd64 linux/arm64; do trivy image --platform $P --exit-code 1 --severity CRITICAL --ignore-unfixed $IMAGE:$CI_COMMIT_SHORT_SHA || exit 1; done'   # blockiert Releases
```

**Allgemein:**
- NuGet- und npm-Caches laufen über GitLab-Cache-Keys (`packages.lock.json`, `package-lock.json`).
- **Versionierung:** SemVer per Git-Tag. Die Version wird über `/p:Version=$CI_COMMIT_TAG` ins Assembly geschrieben und von `/api/v1/system/info` gemeldet (die Apps prüfen damit die Kompatibilität, `minClientVersion`).

## Veröffentlichung (D23)

- **Ziel-Registry: GHCR** (`ghcr.io/<owner>/snugshelf`). `publish:release` (GitLab) **kopiert das geprüfte Manifest per Digest** nach GHCR (`docker buildx imagetools create` oder `crane copy`, GHCR-Token als maskierte CI-Variable). Es wird nicht neu gebaut, das GHCR-Image ist also genau das Artefakt, das e2e und trivy geprüft haben. Der GitHub-Mirror dient nur dem Quellcode und ist der Standard für `sourceUrl` (AGPL §13). Die eigene GitLab-Registry bleibt für `:edge` und CI-Zwischenstände.
- **Tags:** `:1.2.3`, `:1.2`, `:1`, `:latest` nur bei Release-Tags. `:edge` vom Hauptbranch.
- **Multi-Arch:** ein Manifest für `linux/amd64` und `linux/arm64`.
- **Signatur und SBOM:** `cosign sign` per Digest auf GHCR (keyless über `id_tokens: {SIGSTORE_ID_TOKEN: {aud: sigstore}}` oder mit Projektschlüssel) für jedes Release-Image, SBOM je Plattform per `trivy image --platform <p> --format cyclonedx` als Release-Artefakt und als Attestation am Image.
- **GPL-Pflichten für jellyfin-ffmpeg:** „Über“-Seite und `THIRD-PARTY-NOTICES` verlinken die genaue Quell-Version (Tag) des gebündelten Pakets.
- **Release-Notes:** aus den Commits seit dem letzten Tag, mit einem eigenen Abschnitt für Breaking Changes und nötige Migrationen.

## Betrieb allgemein: docker-compose

Das ist der Standardweg für Betreiber. Im Repo liegen zwei Beispiele:
- `deploy/docker-compose.yml`: Server + `postgres:18` (Standard, D25). Ab PG 18 setzt das offizielle Image `PGDATA=/var/lib/postgresql/18/docker` und `VOLUME /var/lib/postgresql`, das Volume gehört also nach `pgdata:/var/lib/postgresql`, **nicht** nach `…/data` (sonst Startfehler bzw. Daten in einem anonymen Volume)
- `deploy/docker-compose.sqlite.yml`: nur der Server, `SNUGSHELF__Database__Provider=sqlite`

**Ersteinrichtung (D18):** Nach dem ersten Start steht das Setup-Token im Log (`docker compose logs snugshelf`) und in `/config/setup-token`. Für unbeaufsichtigte Installationen den Admin per `SNUGSHELF__Setup__AdminUser` + `SNUGSHELF__Setup__AdminPassword_FILE` vorbelegen.

**Admin-Passwort vergessen (D38):** `docker compose exec snugshelf snugshelf admin reset-password <user>` (Kubernetes: `kubectl exec`). Den Benutzernamen nennt `snugshelf admin list`. Der Reset-Code steht nur in der Ausgabe dieses Befehls, nicht im Log, und gilt 1 h. Eingelöst wird er auf der Anmeldeseite unter „Code eingeben“. Jeder Notzugang erscheint im Sicherheits-Audit (`ResetViaCli`) und als Admin-Hinweis.

**Benutzer im Container (D24):** Das Image läuft als UID/GID 1000. Gehören die Medien einem anderen User, setzt der Betreiber `user: "<uid>:<gid>"` in compose (bzw. `securityContext.runAsUser`/`runAsGroup` in Kubernetes). Die Gruppe für `/dev/dri` kommt per `group_add` dazu. Ein schon angelegtes Volume mit anderem Besitzer muss der Betreiber per `chown` anpassen, die Startprüfung nennt den Befehl. In Kubernetes zusätzlich `securityContext.fsGroup` setzen.

**Eine Instanz (D26):** Nie zwei Snugshelf-Container auf dieselbe DB. In Kubernetes `replicas: 1` und `strategy: Recreate`, ein RollingUpdate scheitert am Start-Lock. Keine Transaction-Pooler vor Postgres ([features/DATABASE.md](features/DATABASE.md)).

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
- **Runner (Spike e, M0, gelesen 2026-11-18 aus `<redacted>-cluster/k8s/gitlab/runner.yaml`, noch nicht per Probe-Pipeline gemessen):** gitlab-runner v18.10.1, Kubernetes-Executor, `privileged = true` für Runner und Build-Container, `docker:27-dind` ist als **globaler Service für jeden Job** eingetragen (auch Test-Jobs bekommen den DinD-Sidecar), `concurrent = 1`, Job-Pods nur auf `k3s-<redacted>`, Speicherlimit 16 GiB je Container. Job-Services (Postgres, PgBouncer) teilen beim Kubernetes-Executor den Pod, sind also über `localhost` erreichbar und brauchen verschiedene Ports. Offen bis zum ersten Pipeline-Lauf in T5: `buildx` im Image `docker:27`, `tonistiigi/binfmt --install arm64` auf dem Kernel von <redacted> (binfmt_misc gilt für den ganzen Host) und ob der Alias `postgres` neben `localhost` auflöst. T5 legt dafür zuerst einen Probe-Job an.
- Der Registry-Push geht über `host_aliases` direkt ans Ingress. Das Image (aspnet + ffmpeg ≈ 400 MB) würde sonst am Cloudflare-Limit von 100 MB scheitern. Das ist schon so eingerichtet.
- `concurrent = 1` und die langsame <redacted>-Platte machen Pipelines zäh. Der DinD-Layer-Cache bleibt erhalten (hostPath auf <redacted>).
- Deployment `strategy: Recreate` (eine Instanz, D26), `zone=sensitive` (GPU und Medien-Platten).
- **Postgres** als eigenes StatefulSet (`postgres:18`) im selben Namespace, Datenverzeichnis auf **<redacted>**. Passwort per External Secret aus Vault, an den Server über `SNUGSHELF__Database__ConnectionString_FILE`.
- Volumes: `/config` und `/transcode` auf **<redacted>**, `/cache` auf <redacted> oder <redacted>, Medien <redacted> … g read-only. Sollen Lösch-Regeln direkt löschen, braucht es die betroffenen Mounts read-write. Mit `DeleteViaArr` reicht read-only.
- Ingress `snugshelf.internal.example.org`, Image-Tag per ArgoCD-Image-Updater oder Renovate.
- Backup: Der Server erstellt nachts selbst ein Backup in `/config/backups` (DB + Schlüssel), danach greift das bestehende Backup-Namespace.
