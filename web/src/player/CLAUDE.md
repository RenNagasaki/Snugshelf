# CLAUDE.md: WebUI, Wiedergabe

Wörtlich aus `web/CLAUDE.md` verschoben (2026-11-23, Größenbudget). Querschnitt dort.

## Wiedergabe (M3 Welle 0c)
- Bereich `player`: `routes/player.tsx` (Route `/play/$id`, Slot `actions` order 5 = `PlayAction`, nur Film/Episode und angemeldet), `pages/player.tsx` (Stub: Titel, Rückweg; Player mit hls.js baut `m3-player-web` ein), Bausteine in `src/player/`, Styles `player/player.css`. Bereich `activity`: `routes/activity.tsx` (Nav order 70, admin), `pages/activity.tsx` (Stub, Liste aus `GET /activity` mit Event `session` = `m3-player-web`), Texte `activity.json` (`admin.activity.*`).
- **`player/progress.ts` ist die einzige Stelle für `POST /sessions/{id}/progress`** (`m3-player-web`, `m3-progress`): `startProgressReporter({ fetch: session.fetch, baseUrl, sessionId, source })` meldet alle 10 s, bei `visibilitychange` (hidden und wieder sichtbar) und bei `pagehide` mit `keepalive`, `report()` von Hand bei Pause/Seek/Stopp, `stop()` meldet ab. Fehler gehen an `onError` (Ablauf D35 entscheidet der Aufrufer). `document`/`window` in Tests ersetzbar, Request-URL in Node nur absolut.
- Ticks: `ticksPerSecond` und `watchedPercent` in `ui/format.ts`. `PosterCard` zeigt `<progress class="poster-progress">` (Name `cards.progress`) nur bei `positionTicks > 0`, nicht gesehen und mit `runtimeSeconds` (keine Inline-Styles, natives Element). Hub-Texte `browse.hubs.continue-watching`/`next-up` ohne Bibliothek (Hubs füllt `m3-progress`).
- E2E: `browse.spec.ts` klickt „Play“ auf dem Film und prüft die Player-Seite, keine „Play“ auf Serien; `a11y.spec.ts` prüft `/admin/activity`.

## Geräteprofil (M3 Welle 1, Plan `m3-direct`)
- **`player/deviceProfile.ts` ist die einzige Stelle für das Geräteprofil von `decide`** (`m3-player-web` ruft nur `detectDeviceProfile()`): Feature-Erkennung über `MediaSource.isTypeSupported` (HLS über hls.js) oder `canPlayType` (Direct Play), HDR nur bei `matchMedia('(dynamic-range: high)')` und Main 10. Nur Werte aus dem Vokabular des Servers. Nie `mkv` (Chrome meldet `video/x-matroska` nicht verlässlich, MKV geht über Remux), AAC mit `maxChannels: 6`, Untertitel nur `webvtt`, keine Bitrate/Auflösung. Fähigkeiten in Tests über `MediaCapabilities` ersetzbar (`deviceProfile.test.ts`).
