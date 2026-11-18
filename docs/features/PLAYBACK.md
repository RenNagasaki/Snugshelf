# Wiedergabe und Transcoding

> Teil von [../ARCHITECTURE.md](../ARCHITECTURE.md) §6.

## Entscheidungs-Engine (`IPlaybackDecider`)

**Eingabe:** `MediaVersion` mit Streams, **Geräteprofil**, User-Präferenzen (Audio- und Untertitelsprache, maximale Qualität), gewünschte Spuren und Server-Grenzen (maximale Transcodes, HW verfügbar).

**Geräteprofil** (vom Client mitgeschickt, für Browser per Feature-Erkennung via `MediaSource.isTypeSupported` / `canPlayType`):

```json
{
  "containers": ["mp4", "webm", "hls-fmp4"],
  "video": [{"codec": "h264", "maxLevel": "5.1"}, {"codec": "hevc", "hdr": ["hdr10"]}, {"codec": "av1"}],
  "audio": [{"codec": "aac", "maxChannels": 6}, {"codec": "eac3"}, {"codec": "opus"}],
  "subtitles": {"text": ["webvtt"], "image": false},
  "maxBitrate": 20000000,
  "maxResolution": "2160p"
}
```

**Regeln in Reihenfolge**

1. Passen Container, Video, Audio, Bitrate und gewählter Untertitel → **Direct Play**.
2. Passen die Codecs, aber nicht der Container (z. B. MKV im Browser) → **Remux** nach HLS-fMP4 (`-c copy`, nur Audio ggf. umkodieren).
3. Sonst → **Transcode**. Video wird umgewandelt, wenn Codec, Auflösung oder Bitrate nicht passen oder ein Bild-Untertitel eingebrannt werden muss. HDR→SDR gibt es per Tonemapping, wenn der Client kein HDR kann.

Die Antwort enthält Modus, Begründung (für das Admin-Dashboard: „Transcode, weil: Audio TrueHD nicht unterstützt"), Stream-URLs und Untertitel-URLs. Alle URLs sind mit dem Session-Token signiert und gelten, solange die Session lebt (D17, [../ARCHITECTURE.md](../ARCHITECTURE.md) §7). Alle URIs in erzeugten Playlists tragen das Token als Pfadsegment, damit die relative Auflösung funktioniert.

**Wechsel während der Wiedergabe** (Qualität, Audio- oder Untertitelspur): Der Client ruft `/playback/decide` mit der `sessionId` der laufenden Session auf. Der Server ersetzt Modus und URLs dieser Session (gleiche `SessionId`, Transcode startet FFmpeg neu). Es entsteht keine neue Session und kein zweites PlayEvent (D30). Zulässig nur für eine nicht beendete Session desselben Users, desselben Devices und desselben Items, sonst 409 `playback.session_not_replaceable`, und der Client startet ohne `sessionId` („Nächste Folge“ ist eine neue Session). Ein Wechsel in den Modus Transcode prüft `MaxTranscodes` und `Playback:ServerMaxTranscodes` wie ein Neustart, die eigene Session zählt dabei nicht doppelt. Über dem Limit → 429, die Session bleibt im alten Modus. Ein `decide` mit `sessionId` macht eine ruhende Session nur aktiv, wenn das Limit es zulässt (wie Progress, unten), sonst 429 `playback.limit_reached`. Ein Wechsel der `MediaVersion` setzt `PlaybackSession.MediaVersionId` um, `/files` der alten Version antwortet danach 403. Weil `SessionId` und Token gleich bleiben, ändert sich auch die Playlist-URL nicht, deshalb tragen Playlists `Cache-Control: no-store`. Derselbe Aufruf ohne Spurwechsel liefert frisch signierte URLs, z. B. nach einer Schlüssel-Rotation (D35, [../ARCHITECTURE.md](../ARCHITECTURE.md) §7).

## Transcoding

- FFmpeg-Prozesse verwaltet der `TranscodeManager`. Pro Session gibt es einen Prozess. Er schreibt HLS-fMP4-Segmente (6 s) nach `/transcode/{sessionId}/`.
- **Seek:** Liegt das Ziel außerhalb des fertigen Bereichs, wird FFmpeg mit `-ss` neu gestartet und die Segmentnummer passend gesetzt. Das Master-Playlist-Format bleibt gleich (VOD-Playlist mit allen Segmenten, die Segmente entstehen bei Bedarf).
- **Drosselung:** Läuft FFmpeg mehr als N Segmente vor dem Abspielpunkt, wird es pausiert, damit es keine Last für nichts erzeugt.
- **Aufräumen:** Kein Abruf seit 60 s → Prozess beenden. Segmente bei Session-Ende oder per Größenlimit auf `/transcode` löschen.
- **Hardware:** Einstellbar über `Transcode:Hardware` sind `none | nvenc | vaapi | qsv` (Device für VAAPI/QSV: `Transcode:VaapiDevice`). Für NVENC/NVDEC braucht der Container die NVIDIA-Container-Runtime (Docker: `--gpus`, Kubernetes: `nvidia.com/gpu`), für VAAPI/QSV `/dev/dri`. Die Admin-Seite zeigt erkannte Encoder per Selbsttest (`GET /system/transcoding`, `POST /system/transcoding/selftest`). Gibt es keine GPU, wird automatisch auf Software zurückgefallen, mit Admin-Hinweis. Scheitert der Hardware-Encoder beim Start einer Session (z. B. am NVENC-Sitzungslimit von Consumer-GPUs, das sich im Parallelbetrieb zwei Server teilen), fällt **diese Session** automatisch auf Software zurück, ebenfalls mit Admin-Hinweis (dedupliziert über Code und Encoder, keine Flut bei vielen Sessions).
- **Limit:** gleichzeitige Transcodes konfigurierbar, server-weit (`Playback:ServerMaxTranscodes`) und pro User (`MaxStreams`, `MaxTranscodes`). Remote-Clients (erkannt über `Http:TrustedProxies` + `Http:LocalNetworks`) werden zusätzlich auf `MaxRemoteBitrate` begrenzt. Bei Überschreitung bekommt der Client einen klaren Fehler (429 mit `code`) statt Ruckeln. Gezählt werden nur **aktive** Sessions (D30, siehe Fortschritt). Auch das Transcode-Limit zählt aktive Sessions im Modus Transcode, nicht FFmpeg-Prozesse: Eine Pause behält ihren Slot, obwohl FFmpeg nach 60 s ohne Abruf endet, solange der Client Progress meldet (WebUI, Apps im Vordergrund), höchstens `Playback:PausedActiveMinutes` (60) lang. Apps im Hintergrund verlieren ihn nach `Playback:ActiveStreamSeconds` und bekommen ihn beim Fortsetzen zurück, wenn das Limit es zulässt. **Remux** zählt bewusst nicht zum Transcode-Limit und hat kein server-weites Limit: Er kostet kaum CPU, die I/O-Last ähnelt Direct Play (ebenfalls unbegrenzt), und `/transcode` schützt das Größenlimit. Pro User begrenzt ihn `MaxStreams`. **Annahme, im M3-Spike zu messen:** Remux schreibt anders als Direct Play Segmente nach `/transcode`. Gemessen werden N parallele 4K-Remux-Sessions auf der Referenz-Hardware (CPU, Lese- und Schreibrate auf `/transcode`, Wirkung des Größenlimits). Das Ergebnis kommt hierher.
- **Shutdown:** siehe Graceful Shutdown in [../ARCHITECTURE.md](../ARCHITECTURE.md) §9.

## Untertitel

| Quelle | Ziel |
|---|---|
| SRT, ASS, eingebettete Text-Subs | on-the-fly nach **WebVTT** (`/subtitles/{streamId}.vtt`). ASS optional später per JavaScript-Renderer (libass-wasm / JASSUB) mit Stil |
| PGS, VobSub (Bild) | **einbrennen** (erzwingt Transcode), Hinweis im UI |
| Forced-Subs | automatisch an, wenn die Audiosprache der UI-Sprache entspricht |

## Spurwahl

Standard pro User: bevorzugte Audiosprache, sonst Original, und Untertitelmodus `aus | nur forced | immer | wenn Audio fremdsprachig`. Die Wahl pro Serie wird gemerkt. Das deckt den Funktionsumfang von `plexautolanguages` ab.

## Fortschritt und „Gesehen"

- `POST /sessions/{id}/progress` mit `{positionTicks, paused}` alle 10 s und bei Pause und Seek. Beim Stop sendet der Client einen letzten Progress und danach `DELETE /sessions/{id}` (`EndReason=Stopped`).
- ≥ 90 % = gesehen (`Playback:WatchedPercent`). Unter 2 min (`Playback:ResumeMinSeconds`, 120) gilt nicht als Fortsetzen-Punkt.
- **Session ohne Stop** (Tab zu, App-Crash, Netz weg): Nichts geht verloren. Der Fortschritt steht mit jeder Meldung im Puffer, und das PlayEvent entsteht schon beim Überschreiten der Schwelle. Ohne Aktivität seit `Playback:StreamIdleHours` (6, dieselbe Grenze wie für das Session-Token) schließt der Timer `session-timeout` (kein `Job`, D54) die Session (`EndedAt`, `EndReason=Timeout`). Timer, `GET`/`DELETE /sessions/{id}` und ein Widerruf (D41) können dieselbe Session gleichzeitig schließen: Geschlossen wird nur per bedingtem Update `WHERE EndedAt IS NULL`, der erste `EndReason` gewinnt. Bis dahin bleibt auch eine pausierte Session in einer App gültig, die im Hintergrund keinen Progress senden kann. Der FFmpeg-Prozess endet unabhängig davon nach 60 s ohne Abruf und startet beim Fortsetzen neu wie bei einem Seek.
- **Aktiv oder ruhend (D30):** Eine Session ist **aktiv**, solange in den letzten `Playback:ActiveStreamSeconds` (Standard 120) ein Progress oder ein Segment-/Range-Abruf kam, sonst **ruhend**. Eine pausierte Session, die weiter Progress meldet, bleibt aktiv, aber höchstens `Playback:PausedActiveMinutes` (Standard 60) ab Beginn der Pause (`PlaybackSession.PausedSince`, gesetzt mit dem ersten Progress `paused: true`, gelöscht mit `paused: false`, überlebt Neustart und `decide` mit `sessionId`). Medien-Abrufe während der Pause zählen nicht als Aktivität. Danach zählt Progress mit `paused: true` nicht mehr als Aktivität (die Position wird weiter gespeichert), die Session wird ruhend und endet nach `Playback:StreamIdleHours` mit `Timeout`. Die längste Pause bis zum `Timeout` ist damit `Playback:PausedActiveMinutes` + `Playback:StreamIdleHours` (Standard 7 h), eine Pause ohne Progress endet nach `Playback:StreamIdleHours`. Sonst hielte ein vergessener Tab `MaxStreams` und „Aktiv in Wiedergabe“ für immer. Ruhende Sessions behalten ihr Token bis `Playback:StreamIdleHours`, zählen aber nicht für `MaxStreams`, `MaxTranscodes`, das server-weite Limit, die Admin-Seite „Aktivität“ und die Ausnahme „Aktiv in Wiedergabe“. Wird eine ruhende Session wieder aktiv und wäre ein Limit überschritten, gilt: Progress wird immer angenommen und gespeichert, macht die Session aber nur aktiv, wenn das Limit es zulässt. Medien-Requests bekommen 429 `playback.limit_reached`. Der Client fragt nach jedem Abspielfehler `GET /sessions/{id}` ([../ARCHITECTURE.md](../ARCHITECTURE.md) §7), denn `<video>` sieht den HTTP-Status nicht (`MediaError` hat nur `code` und `message`). Er bekommt `state=dormant`, `blockedBy=limit` (D35) und zeigt die Limit-Meldung. SSE meldet beide Übergänge. So blockiert ein ohne Stop geschlossener Tab ein Limit höchstens 2 min.
- **Eine Session pro Device (D30):** Startet ein Device eine neue Session, endet seine vorige (`EndedAt`, `EndReason=Replaced`, D35). Alle Tabs eines Browsers sind ein Device. Der verdrängte Tab startet nach dem 401 nicht selbst neu, sondern zeigt „Wiedergabe auf einem anderen Gerät oder Tab fortgesetzt“ (Ablauf in [../ARCHITECTURE.md](../ARCHITECTURE.md) §7). Derselbe User darf dasselbe Item auf zwei Devices spielen. Dann gewinnt beim Fortschritt der letzte Schreiber, und jede Session darf ihr PlayEvent erzeugen.
- **Neustart:** Offene Sessions lädt der Server beim Start aus der DB (D32, [../ARCHITECTURE.md](../ARCHITECTURE.md) §9).
- Daraus entstehen `UserItemState` und der Hub „Weiterschauen". „Nächste Folge" = erste ungesehene Episode nach der zuletzt gesehenen.
- Überschreitet eine Session die Gesehen-Schwelle (auch per Seek), entsteht sofort ein `PlayEvent` (`Origin=Session`, D22/D28), höchstens eins pro Session. Event und `Watched` gehen am Fortschrittspuffer vorbei direkt in die DB. Anspielen ab `Playback:ResumeMinSeconds` (2 min) setzt nur `UserItemState.LastPlayedAt`. Genaue Regeln: [DATA_MODEL.md](DATA_MODEL.md). Die Wiedergabe-Historie (wer, was, wann; eigene per `GET /users/me/history`) und die Sessions (Modus, Gerät) bieten die Auswertungen, für die man sonst Tautulli braucht, und füttern die Lösch-Regeln („zuletzt gesehen").

## Später

Trickplay-Vorschaubilder (BIF/Sprites per Hintergrundjob), Intro- und Abspann-Erkennung (Audio-Fingerprint über Episoden einer Staffel), Download für Apps (Offline-Kopie, ggf. vorab transkodiert), Chromecast/AirPlay, SyncPlay (gemeinsam schauen).
