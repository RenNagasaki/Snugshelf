# syntax=docker/dockerfile:1
# Snugshelf-Image (DEPLOYMENT, M0 T5). Cross-Build: Web und .NET bauen einmal auf der Build-Plattform (kein QEMU für
# npm und dotnet), nur die Runtime-Stufe läuft je Zielplattform. Das .NET-Ergebnis ist portabel (framework-dependent,
# ohne RID), dieselben Dateien laufen auf amd64 und arm64.

# 1) WebUI → /src/src/Snugshelf.Server/wwwroot (vite outDir, relative Assets)
FROM --platform=$BUILDPLATFORM node:24-alpine AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

# 2a) Nur Projektdateien und Lockfiles, damit der Restore-Layer nur bei Paketänderungen neu läuft
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS restore-files
WORKDIR /in
COPY src/ src/
RUN mkdir /out && find src \( -name '*.csproj' -o -name packages.lock.json \) -print | tar -cf - -T - | tar -xf - -C /out

# 2b) Server
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json nuget.config ./
COPY --from=restore-files /out/ ./
# The first-party addons are no project references of the server (D175), so their lock files are checked by their own restore.
RUN dotnet restore src/Snugshelf.Server/Snugshelf.Server.csproj --locked-mode \
 && dotnet restore src/Snugshelf.Addons.Arr/Snugshelf.Addons.Arr.csproj --locked-mode \
 && dotnet restore src/Snugshelf.Addons.Nfo/Snugshelf.Addons.Nfo.csproj --locked-mode \
 && dotnet restore src/Snugshelf.Addons.Plex/Snugshelf.Addons.Plex.csproj --locked-mode \
 && dotnet restore src/Snugshelf.Addons.Tmdb/Snugshelf.Addons.Tmdb.csproj --locked-mode \
 && dotnet restore src/Snugshelf.Addons.Video/Snugshelf.Addons.Video.csproj --locked-mode \
 && dotnet restore src/Snugshelf.Addons.YouTube/Snugshelf.Addons.YouTube.csproj --locked-mode
COPY src/ src/
ARG VERSION=0.1.0-local
ARG SOURCE_REVISION=
# Quellcode-Link für „Über“ und /system/info (AGPL §13). Leer = Standard aus Snugshelf.Server.csproj. Nur gesetzt
# übergeben, denn eine leere globale Eigenschaft ließe sich im csproj nicht mehr überschreiben).
ARG SOURCE_URL=
# First-party bundle (D175): the signing key arrives only as a BuildKit secret of this RUN, so it never lands in a
# layer or the exported cache; without it the build signs with an ephemeral key. A set FIRST_PARTY_KEY_FINGERPRINT
# fails this RUN when the bundle key differs, before anything is pushed.
ARG FIRST_PARTY_KEY_FINGERPRINT=
RUN --mount=type=secret,id=addon_signing_key \
    signing_key=/run/secrets/addon_signing_key; \
    if [ -f "$signing_key" ]; then signing_property="/p:SnugshelfAddonSigningKeyFile=$signing_key"; else signing_property=; fi; \
    dotnet publish src/Snugshelf.Server/Snugshelf.Server.csproj -c Release --no-restore -o /app \
      /p:UseAppHost=false /p:RestoreLockedMode=true /p:Version=$VERSION /p:SourceRevisionId=$SOURCE_REVISION ${SOURCE_URL:+/p:SnugshelfSourceUrl=$SOURCE_URL} \
      $signing_property \
 && if [ -n "$FIRST_PARTY_KEY_FINGERPRINT" ]; then \
      actual="$(dotnet /app/Snugshelf.Server.dll addons fingerprint /app/addons/first-party/first-party-key.pub)" \
      && if [ "$actual" != "$FIRST_PARTY_KEY_FINGERPRINT" ]; then \
           echo "ERROR: the first-party bundle key is $actual, expected FIRST_PARTY_KEY_FINGERPRINT $FIRST_PARTY_KEY_FINGERPRINT" >&2; exit 1; \
         fi; \
    fi
# Lizenztexte für „Über“ (GET /api/v1/system/licenses): THIRD-PARTY-NOTICES.md und third-party-programs.json erzeugt
# license:check (tools/check-licenses.sh) in den Build-Kontext. Lokal ohne die Dateien fehlen sie nur (Muster in []
# passen auf null Dateien, LICENSE.md ist immer da).
COPY LICENSE.md THIRD-PARTY-NOTICES.m[d] third-party-programs.jso[n] /app/

# 3) Runtime (aspnet:10.0 = Ubuntu 24.04 „noble“)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

# jellyfin-ffmpeg (NVENC/VAAPI/QSV, Spike b) und postgresql-client für alle unterstützten Majors (D25, Spike c)
COPY --chmod=0755 tools/install-jellyfin-ffmpeg.sh tools/install-postgresql-client.sh /tmp/tools/
COPY tools/lib/apt-repo.sh /tmp/tools/lib/
RUN /tmp/tools/install-jellyfin-ffmpeg.sh && /tmp/tools/install-postgresql-client.sh && rm -rf /tmp/tools

COPY --from=build /app /app
# CLI `snugshelf` (D5, D41), damit `docker exec <c> snugshelf …` geht
COPY --chmod=0755 tools/snugshelf /usr/local/bin/snugshelf

# Port kommt aus Http:Port (D15), nicht aus ASPNETCORE_HTTP_PORTS des Basis-Images
ENV SNUGSHELF__Paths__Config=/config \
    SNUGSHELF__Paths__Cache=/cache \
    SNUGSHELF__Paths__Transcode=/transcode \
    ASPNETCORE_HTTP_PORTS= \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

# NVENC (M3, m3-transcode): Die NVIDIA-Container-Runtime bindet die Encoder-Bibliothek nur mit "video" ein (Standard ist
# compute,utility). Ohne GPU wirkungslos.
ENV NVIDIA_DRIVER_CAPABILITIES=compute,video,utility

# Ordner vor VOLUME anlegen und UID 1000 geben, sonst übernehmen Named Volumes root als Besitzer
RUN mkdir -p /config /cache /transcode \
 && chown 1000:1000 /config /cache /transcode \
 && chmod 0770 /config /cache /transcode
VOLUME ["/config", "/cache", "/transcode"]
EXPOSE 8420

# Erst nach dem letzten RUN: Buildkit gibt ein ARG an jeden folgenden RUN weiter, der Wert ändert sich je Pipeline und
# baute sonst die ffmpeg-Installation jedes Mal neu (unter QEMU für arm64 über 3 min). tools/verify/dockerfile-cache.test.mjs
ARG VERSION=0.1.0-local
ARG SOURCE_REVISION=
LABEL org.opencontainers.image.title="Snugshelf" \
      org.opencontainers.image.description="Self-hosted media server" \
      org.opencontainers.image.licenses="AGPL-3.0-only" \
      org.opencontainers.image.version="$VERSION" \
      org.opencontainers.image.revision="$SOURCE_REVISION"

# Der Unterbefehl zweigt vor dem Host ab und fragt nur /health/live auf Loopback ab (aspnet enthält kein curl).
# start-period deckt Migration und Backup vor dem Öffnen des Ports ab.
HEALTHCHECK --start-period=10m --interval=30s --timeout=5s CMD ["snugshelf", "healthcheck"]
USER 1000:1000
# Arbeitsordner = Content-Root des Hosts: ohne ihn ist es "/" und die WebUI unter /app/wwwroot liefert 404 (Pipeline vom 2026-11-19).
WORKDIR /app
# WebUI als letzter Layer: Eine reine Frontend-Änderung baut die Runtime-Schichten nicht neu (der .NET-Publish läuft
# wegen VERSION immer, ~20 s), und ein Update lädt beim Betreiber nur /app und diesen Layer.
COPY --from=web /src/src/Snugshelf.Server/wwwroot /app/wwwroot
ENTRYPOINT ["dotnet", "/app/Snugshelf.Server.dll"]
