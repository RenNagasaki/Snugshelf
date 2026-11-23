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
- **Segmentgrenzen (H-5, `m3-transcode`):** FFmpeg schreibt ein Fragment je Keyframe (`-hls_time 0`). Remux: Keyframe-Liste der Quelle per ffprobe (Cache `/cache/keyframes/`), Segmentgrenze = erster Keyframe mindestens 6 s nach der vorigen, ein Segment = seine Fragmente hintereinander (bei 2-s-GOP 6 s, bei 10-s-GOP 10 s). Transcode: Grenzen fest alle 6 s, Keyframes genau dort (`-force_key_frames`, sonst keine). Jeder Neustart beginnt an einer Grenze, alle Läufe mit `-copyts`, festem Zeitversatz 1 s und `movflags=+frag_discont`. So steht die VOD-Playlist vorab fest, und Segmente verschiedener Läufe passen lückenlos aneinander (Test mit 2-s- und 10-s-GOP: Video ohne Sprung, Audio höchstens ein bis zwei AAC-Frames Überlappung an einer Neustart-Grenze).
- **Drossel umgesetzt:** `-readrate 2` mit Anfangs-Burst von `SegmentsAhead` Segmenten, darüber `SIGSTOP`/`SIGCONT` je nach Abstand zum Abspielpunkt (höchstes angefragtes Segment, ohne Pause mindestens die gemeldete Position). Gemessen: ein Remux einer 40-s-Datei ist ungedrosselt nach 0,03 s fertig, mit Burst 12 s liegen nach 0,5 s 12 s vor, danach 2 s Medienzeit je Sekunde, bis die Drossel anhält.
- **Seek:** Liegt das Ziel außerhalb des fertigen Bereichs, wird FFmpeg mit `-ss` neu gestartet und die Segmentnummer passend gesetzt. Das Master-Playlist-Format bleibt gleich (VOD-Playlist mit allen Segmenten, die Segmente entstehen bei Bedarf).
- **Drosselung:** Läuft FFmpeg mehr als N Segmente vor dem Abspielpunkt, wird es pausiert, damit es keine Last für nichts erzeugt.
- **Aufräumen:** Kein Abruf seit 60 s → Prozess beenden. Segmente hinter dem Abspielpunkt nach `Transcode:KeepBehindSeconds` und bei Session-Ende löschen. Das Größenlimit `Transcode:MaxSizeGb` löscht nichts: Ist es erreicht, startet kein neuer Prozess (429 `playback.transcode_space`), laufende Sessions bleiben (D81, H-7). Geprüft wird schon bei `decide` vor Remux oder Transcode (`ITranscodeSpace`), lehnt der Manager später einen Prozess ab, liefert `GET /sessions/{id}` `blockedBy=transcode_space` (D82). Das Ende einer Session meldet das Register als Domain-Event `PlaybackSessionChanged`, der `TranscodeManager` beendet dann FFmpeg und löscht `/transcode/{sessionId}` (H-2).
- **Hardware:** Einstellbar über `Transcode:Hardware` sind `none | nvenc | vaapi | qsv` (Device für VAAPI/QSV: `Transcode:VaapiDevice`). Für NVENC/NVDEC braucht der Container die NVIDIA-Container-Runtime (Docker: `--gpus`, Kubernetes: `nvidia.com/gpu`), für VAAPI/QSV `/dev/dri`. Die Admin-Seite zeigt erkannte Encoder per Selbsttest (`GET /system/transcoding`, `POST /system/transcoding/selftest`). Gibt es keine GPU, wird automatisch auf Software zurückgefallen, mit Admin-Hinweis. Scheitert der Hardware-Encoder beim Start einer Session (z. B. am NVENC-Sitzungslimit von Consumer-GPUs, das sich im Parallelbetrieb zwei Server teilen), fällt **diese Session** automatisch auf Software zurück, ebenfalls mit Admin-Hinweis (dedupliziert über Code und Encoder, keine Flut bei vielen Sessions).
- **Limit:** gleichzeitige Transcodes konfigurierbar, server-weit (`Playback:ServerMaxTranscodes`) und pro User (`MaxStreams`, `MaxTranscodes`). Remote-Clients (erkannt über `Http:TrustedProxies` + `Http:LocalNetworks`) werden zusätzlich auf `MaxRemoteBitrate` begrenzt. Bei Überschreitung bekommt der Client einen klaren Fehler (429 mit `code`) statt Ruckeln. Gezählt werden nur **aktive** Sessions (D30, siehe Fortschritt). Auch das Transcode-Limit zählt aktive Sessions im Modus Transcode, nicht FFmpeg-Prozesse: Eine Pause behält ihren Slot, obwohl FFmpeg nach 60 s ohne Abruf endet, solange der Client Progress meldet (WebUI, Apps im Vordergrund), höchstens `Playback:PausedActiveMinutes` (60) lang. Apps im Hintergrund verlieren ihn nach `Playback:ActiveStreamSeconds` und bekommen ihn beim Fortsetzen zurück, wenn das Limit es zulässt. **Remux** zählt bewusst nicht zum Transcode-Limit und hat kein server-weites Limit: Er kostet kaum CPU, die I/O-Last ähnelt Direct Play (ebenfalls unbegrenzt), und `/transcode` schützt das Größenlimit. Pro User begrenzt ihn `MaxStreams`. Remux schreibt anders als Direct Play Segmente nach `/transcode`: Ohne Drossel und ohne Löschen hinter dem Abspielpunkt hält das Größenlimit ihn nicht (Messwerte und Folgen in „Spikes M3“ unten).
- **Shutdown:** siehe Graceful Shutdown in [../ARCHITECTURE.md](../ARCHITECTURE.md) §9.

## Untertitel

| Quelle | Ziel |
|---|---|
| SRT, ASS, eingebettete Text-Subs | on-the-fly nach **WebVTT** (`/subtitles/{streamId}.vtt`). ASS optional später per JavaScript-Renderer (libass-wasm / JASSUB) mit Stil |
| PGS, VobSub (Bild) | **einbrennen** (erzwingt Transcode), Hinweis im UI |
| Forced-Subs | automatisch an, wenn die Audiosprache der UI-Sprache entspricht (UI-Sprache = `uiLanguage` aus `decide`, sonst `User.Locale`, D82) |

## Spurwahl

Standard pro User: bevorzugte Audiosprache, sonst Original, und Untertitelmodus `aus | nur forced | immer | wenn Audio fremdsprachig` (`SubtitleMode` `off|forced|always|foreignAudio`, `User.PlaybackPrefs` mit `audioLang`, `subtitleLang`, `subtitleMode`, `maxQuality`, D81). Sprachen stehen als ISO 639-2/B wie in `MediaStream.Language`, die Abbildung auf BCP 47 (UI-Sprache, `srclang`) liegt nur in `PlaybackLanguages`. Die Wahl pro Serie wird gemerkt: Eine ausdrückliche Audio- oder Untertitelspur oder `subtitleOff` bei `decide` für eine Episode schreibt `UserShowPrefs` (`IShowPrefsWriter`, die Regel „wann“ ist `IPlaybackDecider.ShowPrefsFor`, D82), eine normale Untertitelspur auch ihre Sprache (`SubtitleLang`, D83). Eingestellt wird sie auch direkt über `GET/PUT /items/{id}/playback-prefs` (nur Serien, `null` = Präferenz des Users, alles `null` entfernt die Zeile). Das deckt den Funktionsumfang von `plexautolanguages` ab. Reihenfolge (m3-direct): ausdrückliche Spur > `subtitleOff` > Serie > User > Default-Spur. Ohne Untertitelmodus gilt `forced` (normale Untertitel aus, Forced-Subs nach der Regel oben), `off` schaltet auch Forced-Subs aus. `always` und `foreignAudio` nehmen Untertitel in der Sprache der Serie, sonst in `subtitleLang`, ohne Angabe in der UI-Sprache. Profil und Bittiefe des Videos prüft der Server über eine feste Tabelle (H.264 nur 8 Bit, HEVC Main/Main 10), weil das Geräteprofil sie nicht nennt.

**Auswahl im Player (M3 Welle 0d, D84):** Die Spuren für den Spurwechsel kommen aus `decide` (`audioTracks`, `subtitleTracks` der abgespielten Datei samt Bild-Untertiteln, gewählte `audioStreamId`/`subtitleStreamId`, `subtitleBurned`), nicht aus der Item-API. Ein Wechsel ist `decide` mit `sessionId` und der neuen Spur.

**Grabstein während der Wiedergabe (D81, N-4):** Wird die Version einer laufenden Session zum Grabstein, antworten `/files` und `/subtitles` 404. Der Client fragt dann `GET /sessions/{id}`: Ist die Session aktiv, ruft er `decide` ohne `mediaVersionId` und spielt eine andere Version, sonst zeigt er „nicht mehr verfügbar“.

## Fortschritt und „Gesehen"

- `POST /sessions/{id}/progress` mit `{positionTicks, paused}` alle 10 s und bei Pause und Seek. Beim Stop sendet der Client einen letzten Progress und danach `DELETE /sessions/{id}` (`EndReason=Stopped`).
- ≥ 90 % = gesehen (`Playback:WatchedPercent`). Unter 2 min (`Playback:ResumeMinSeconds`, 120) gilt nicht als Fortsetzen-Punkt.
- **Session ohne Stop** (Tab zu, App-Crash, Netz weg): Nichts geht verloren. Der Fortschritt steht mit jeder Meldung im Puffer, und das PlayEvent entsteht schon beim Überschreiten der Schwelle. Ohne Aktivität seit `Playback:StreamIdleHours` (6, dieselbe Grenze wie für das Session-Token) schließt der Timer `session-timeout` (kein `Job`, D54) die Session (`EndedAt`, `EndReason=Timeout`). Timer, `GET`/`DELETE /sessions/{id}` und ein Widerruf (D41) können dieselbe Session gleichzeitig schließen: Geschlossen wird nur per bedingtem Update `WHERE EndedAt IS NULL`, der erste `EndReason` gewinnt. Bis dahin bleibt auch eine pausierte Session in einer App gültig, die im Hintergrund keinen Progress senden kann. Der FFmpeg-Prozess endet unabhängig davon nach 60 s ohne Abruf und startet beim Fortsetzen neu wie bei einem Seek.
- **Aktiv oder ruhend (D30):** Eine Session ist **aktiv**, solange in den letzten `Playback:ActiveStreamSeconds` (Standard 120) ein Progress oder ein Segment-/Range-Abruf kam, sonst **ruhend**. Eine pausierte Session, die weiter Progress meldet, bleibt aktiv, aber höchstens `Playback:PausedActiveMinutes` (Standard 60) ab Beginn der Pause (`PlaybackSession.PausedSince`, gesetzt mit dem ersten Progress `paused: true`, gelöscht mit `paused: false`, überlebt Neustart und `decide` mit `sessionId`). Medien-Abrufe während der Pause zählen nicht als Aktivität. Danach zählt Progress mit `paused: true` nicht mehr als Aktivität (die Position wird weiter gespeichert), die Session wird ruhend und endet nach `Playback:StreamIdleHours` mit `Timeout`. Die längste Pause bis zum `Timeout` ist damit `Playback:PausedActiveMinutes` + `Playback:StreamIdleHours` (Standard 7 h), eine Pause ohne Progress endet nach `Playback:StreamIdleHours`. Sonst hielte ein vergessener Tab `MaxStreams` und „Aktiv in Wiedergabe“ für immer. Ruhende Sessions behalten ihr Token bis `Playback:StreamIdleHours`, zählen aber nicht für `MaxStreams`, `MaxTranscodes`, das server-weite Limit, die Admin-Seite „Aktivität“ und die Ausnahme „Aktiv in Wiedergabe“. Wird eine ruhende Session wieder aktiv und wäre ein Limit überschritten, gilt: Progress wird immer angenommen und gespeichert, macht die Session aber nur aktiv, wenn das Limit es zulässt. Medien-Requests bekommen 429 `playback.limit_reached`. Der Client fragt nach jedem Abspielfehler `GET /sessions/{id}` ([../ARCHITECTURE.md](../ARCHITECTURE.md) §7), denn `<video>` sieht den HTTP-Status nicht (`MediaError` hat nur `code` und `message`). Er bekommt `state=dormant`, `blockedBy=limit` (D35) und zeigt die Limit-Meldung. SSE meldet beide Übergänge. So blockiert ein ohne Stop geschlossener Tab ein Limit höchstens `Playback:ActiveStreamSeconds` (die Limits rechnen den Zustand live, der Timer `session-timeout` meldet die Übergänge alle 30 s per SSE).
- **Eine Session pro Device (D30):** Startet ein Device eine neue Session, endet seine vorige (`EndedAt`, `EndReason=Replaced`, D35). Alle Tabs eines Browsers sind ein Device. Der verdrängte Tab startet nach dem 401 nicht selbst neu, sondern zeigt „Wiedergabe auf einem anderen Gerät oder Tab fortgesetzt“ (Ablauf in [../ARCHITECTURE.md](../ARCHITECTURE.md) §7). Derselbe User darf dasselbe Item auf zwei Devices spielen. Dann gewinnt beim Fortschritt der letzte Schreiber, und jede Session darf ihr PlayEvent erzeugen.
- **Neustart:** Offene Sessions lädt der Server beim Start aus der DB (D32, [../ARCHITECTURE.md](../ARCHITECTURE.md) §9).
- Daraus entstehen `UserItemState` und der Hub „Weiterschauen". Ein gesehenes Item, das erneut über `Playback:ResumeMinSeconds` angespielt wird, steht mit seiner Position wieder in „Weiterschauen“ (wie Plex), ab der Gesehen-Schwelle ist der Fortsetzen-Punkt wieder 0. „Nächste Folge" = erste ungesehene Episode nach der zuletzt gesehenen.
- Überschreitet eine Session die Gesehen-Schwelle (auch per Seek), entsteht sofort ein `PlayEvent` (`Origin=Session`, D22/D28), höchstens eins pro Session. Event und `Watched` gehen am Fortschrittspuffer vorbei direkt in die DB. Die Position in `UserItemState` schreibt der Sink direkt je Meldung in einer kurzen Transaktion, ohne eigenen Puffer (M3 Welle 0d, D84). Nach dem Speichern sendet er `progress` (mit `watched`), beim Gesehen-Übergang zusätzlich `item-state` für Item, Staffel und Serie. Anspielen ab `Playback:ResumeMinSeconds` (2 min) setzt `UserItemState.LastResumedAt` und darüber `LastPlayedAt`. Genaue Regeln: [DATA_MODEL.md](DATA_MODEL.md). Die Wiedergabe-Historie (wer, was, wann; eigene per `GET /users/me/history`) und die Sessions (Modus, Gerät) bieten die Auswertungen, für die man sonst Tautulli braucht, und füttern die Lösch-Regeln („zuletzt gesehen").

## Spikes M3 (2026-11-22)

Vor der Welle 0 von M3 (Regel „Recherche zuerst“). Gemessen auf einem Entwicklerrechner (macOS, 18 Kerne, NVMe), nicht auf der Referenz-Hardware: Die Remux-Zahlen sind Vorab-Werte, der Lauf im Container mit 4 CPU/8 GB folgt im Nachzug von M3 mit demselben Skript. Aussagen über fremde Player sind gegen Doku und Quellcode der Hersteller geprüft (Stand 2026-11-22), das Browser-Verhalten zusätzlich im eigenen Test.

### Durchsatz Direct Play und 4K-Remux

Skript `tools/spikes/m3-throughput.sh`, synthetische Quelle: HEVC Main10 3840x2160 mit 80 Mbit/s (etwa ein UHD-Blu-ray-Remux), E-AC-3 5.1, MKV, 90 s, 880 MiB.

- **Direct Play:** Kestrel (`Results.File(…, enableRangeProcessing: true)`, Container mit 2 CPU) liefert die Datei an 1/4/8 parallele Clients mit zusammen 2,0/4,6/5,3 GiB/s aus, hinter Caddy 2.10 (1 CPU) mit 3,3/3,8/5,7 GiB/s, hinter nginx 1.29 mit Standard-Pufferung (1 CPU) mit 1,7/1,7/2,0 GiB/s. Die Datei lag im Seitencache. Ein Stream mit 80 Mbit/s braucht 10 MB/s. Server und Proxy sind damit um Größenordnungen kein Engpass. Begrenzen werden die Medienplatte (eine HDD liefert sequenziell 150 bis 250 MB/s, grob 15 bis 25 solche Streams ohne Seeks) und der Upload. **Folge:** Direct Play bleibt ohne server-weites Limit. nginx war mit Standard-Pufferung etwa halb so schnell wie Caddy (Ursache nicht untersucht). DEPLOYMENT „Fernzugriff“ empfiehlt deshalb für die Medienpfade `proxy_buffering off`, wie schon für SSE.
- **Remux** (`-c copy` nach HLS-fMP4, 6-s-Segmente) mit Echtzeit-Drossel (`-readrate 1`, so wie ein abspielender Client nachfragt): 4/8/16 parallele Sessions brauchen zusammen 0,03/0,1/0,2 Kerne (0,008 bis 0,013 Kern je Session) und schreiben 39/78/155 MiB/s nach `/transcode`, also die Bitrate der Quelle je Session (≈ 35 GB je Stunde bei 80 Mbit/s). **Ungedrosselt** (Start oder Seek ohne Abruf-Takt) schreibt ein einziger Remux 2,3 GiB/s (243-fache Echtzeit, in den Seitencache): Die 90 s waren nach 0,4 s fertig, ein zweistündiger Film läge nach etwa 30 s mit 72 GB auf `/transcode`.
- **Annahme D30 bestätigt:** Remux kostet kaum CPU, ein server-weites Limit braucht er nicht, `MaxStreams` je User genügt. **Nicht von selbst erfüllt** ist „`/transcode` schützt das Größenlimit“: Ohne Drossel füllt ein Remux die Platte in Sekunden, mit Drossel wächst `/transcode` je Session mit der Bitrate. **Folgen für die Verträge (Welle 0):**
  1. Die Drosselung („mehr als N Segmente vor dem Abspielpunkt → pausieren“) gilt für Remux genauso wie für Transcode, auch direkt nach Start und Seek. Der `TranscodeManager` behandelt beide Modi gleich.
  2. Segmente **hinter** dem Abspielpunkt löscht er laufend, nicht erst bei Session-Ende. Ein Fenster rückwärts (Vorschlag 2 min) deckt kurze Rücksprünge, ein weiterer Rücksprung startet neu wie ein Seek. Je Session belegt `/transcode` damit höchstens Bitrate × (Fenster vorn + Fenster hinten), bei 80 Mbit/s mit 2 + 2 min etwa 2,4 GB.
  3. Das Größenlimit (`Transcode:MaxSizeGb`, leer = 80 % des Dateisystems) ist nur noch das Netz. Ist es erreicht, bekommt ein **neuer** Remux oder Transcode 429 mit eigenem Code (Vorschlag `playback.transcode_space`, nicht `playback.limit_reached`, denn kein User-Limit ist schuld), laufende Sessions bleiben.
  4. Die Schreibrate auf `/transcode` ist die Summe der Bitraten (16 Sessions mit 80 Mbit/s ≈ 160 MB/s, dazu das Lesen derselben Segmente beim Ausliefern). `/transcode` gehört deshalb auf eine SSD, auch für Remux (DEPLOYMENT).

### Sieht der Player den HTTP-Status?

Test `tools/spikes/m3-player-status.mjs`: eigener Server, Szenarien 401/403/404/429/500/503 auf einem Segment, dem Init-Segment, dem Manifest oder mitten in der Range-Wiedergabe; hls.js 1.7.4, Playwright mit Google Chrome, Firefox und WebKit. Für die Apps aus Doku und Quellcode.

| Player | Status sichtbar | Verhalten bei 4xx (Standard) |
|---|---|---|
| **hls.js** (in Chrome, Firefox und WebKit gleich) | ja, `Hls.Events.ERROR` mit `data.response.code` für Manifest, Level-Playlist, Fragment und Init-Segment, dazu `data.networkDetails` | Manifest: sofort fatal. Fragment und Init-Segment: 4 Versuche (nach 0, 1, 3, 7 s) mit nicht fatalem `fragLoadError`, danach **kein** fataler Fehler, sondern Stillstand (`bufferStalledError`, nicht fatal). Gleich bei 401, 403, 404, 429 und 5xx. Ein einmaliges 429 heilt der zweite Versuch. Laut Quellcode (`retryForHttpStatus`) würde 4xx nicht wiederholt, gemessen wird es wiederholt (Ausweichen auf eine andere Variante, bei nur einer Variante dieselbe) und nie fatal. |
| **`<video>` progressiv** | nein: `MediaError` hat nur `code` und `message` (MDN), `message` ist uneinheitlich (Firefox beim Start „401: Unauthorized“, Chrome „Format error“, WebKit leer) | Start mit 401: Code 4 überall. Mitten in der Wiedergabe: Chrome und Firefox Code 2 nach 3 Requests. **WebKit meldet keinen Fehler** und fragt im Kreis weiter (rund 12.500 Requests in 12 s), das Bild steht. |
| **`<video>` mit nativem HLS** (Chrome, WebKit) | nein | Chrome: Code 4 (`DEMUXER_ERROR_COULD_NOT_PARSE`). WebKit: bei 401 Code 3, bei 429 **kein Fehler**, Stillstand. |
| **AVPlayer** (iOS/tvOS) | laut Doku im Fehlerprotokoll (`AVPlayerItemErrorLogEvent.errorStatusCode`, Notification `newErrorLogEntryNotification`). Dass dort der HTTP-Status steht, sagt Apple nicht ausdrücklich | nicht belegt, mit der App prüfen (M5) |
| **ExoPlayer/Media3** | ja, `HttpDataSource.InvalidResponseCodeException.responseCode` als Ursache der `PlaybackException` (`ERROR_CODE_IO_BAD_HTTP_STATUS`), jeden Versuch schon über `onLoadError` | `DefaultLoadErrorHandlingPolicy` wiederholt jeden Status (Abstand bis 3 s), fatal nach dem 4. Fehlschlag (≈ 6 s). Ausweichen auf eine andere Spur nur bei 403/404/410/416/500/503 |

**Folgen für den Ablauf nach einem Abspielfehler (ARCHITECTURE §7, D35):**
1. **hls.js:** Die WebUI reagiert auf den **ersten** `fragLoadError`/`levelLoadError`/`manifestLoadError` mit `response.code` 401, 403, 404 oder 429, nicht erst auf einen fatalen Fehler (der kommt bei Segmenten nie): `hls.stopLoad()`, dann `GET /sessions/{id}`. Die Lade-Policies (`fragLoadPolicy`, `playlistLoadPolicy`) bekommen ein `shouldRetry`, das 4xx nicht wiederholt (sonst 3 sinnlose Requests in 7 s). 5xx und Netzfehler behalten die Standard-Wiederholung.
2. **Stillstands-Wächter für jeden Player:** Weil WebKit (progressiv und natives HLS) bei 401/429 gar keinen Fehler meldet, gilt als Abspielfehler auch: nicht pausiert, aber `currentTime` steht seit 10 s. Dann derselbe Ablauf (`GET /sessions/{id}`).
3. **Safari/iOS nehmen hls.js statt natives HLS,** wo `ManagedMediaSource` oder `MediaSource` vorhanden ist (iOS ab 17.1), damit der Status sichtbar ist. Natives HLS nur als Rückfall ohne MSE, dann greift nur der Wächter.
4. **Server:** Ein abgelehnter Medien-Request kostet nur die Prüfung im Speicher (`ISessionLiveness`), keinen DB-Zugriff und kein Log je Request (WebKit stellt Tausende je Sekunde). Abgelehnte Medien-Requests einer Session loggt der Server höchstens einmal je Minute.
5. **Apps (M5):** ExoPlayer bekommt eine eigene `LoadErrorHandlingPolicy`, die 401, 403 und 429 sofort fatal macht, AVPlayer beobachtet das Fehlerprotokoll. Beides auf echten Geräten prüfen.

### Progress im Pausenzustand und Bildschirm wach

Aus Doku und Quellcode der Browser (Chromium, Gecko, WebKit), auf Geräten nicht geprüft.

| Plattform | Progress alle 10 s, Tab versteckt, spielend | … versteckt, pausiert | Hintergrund (mobil) | spielendes `<video>` hält den Bildschirm wach |
|---|---|---|---|---|
| Chrome Desktop | ~10 s (hörbar, nur 1-s-Raster) | erste 5 min ~10 s, danach höchstens 1×/min (Intensive Wake Up Throttling, ein pausiertes Video ist nicht hörbar) | – | ja, wenn es spielt, die Seite sichtbar ist und es Video und Ton hat oder zu mehr als 75 % sichtbar ist, oder im Bild-in-Bild |
| Firefox Desktop | ~10 s (hörbare Medien = aktiv) | ~10 s (mindestens 1 s, Budget-Drosselung höchstens 15 s Verzug) | – | ja, mit Video und Ton, nur im Vordergrund |
| Safari macOS | ~10 s (1-s-Raster) | 1-s-Raster, weitere Drosselung nicht belegt | – | ja, mit Ton, nicht bei `loop` |
| Chrome Android | ~10 s (hörbar wird nicht eingefroren) | 1 min nach dem Verstecken eingefroren, danach nichts mehr | wie versteckt | ja, wie Desktop |
| Safari iOS | Video mit Ton wird im Hintergrund und bei Sperre angehalten, dann wie pausiert | JS ohne hörbare Wiedergabe angehalten (nicht belegt) | angehalten | ja, inline und Vollbild, nicht bei `loop` |
| Firefox Android | nicht belegt | inaktive Tabs höchstens alle 15 min | wie versteckt | ja, mit Video und Ton, nur im Vordergrund |

`navigator.wakeLock` gibt es nur im Secure Context (Spezifikation `[SecureContext]`, MDN).

**Folgen:**
1. **Annahme ARCHITECTURE §8 bestätigt:** Ein spielendes `<video>` mit Ton hält den Bildschirm überall wach, auch ohne Secure Context. Bedingungen für den Player: kein `loop`, Ton nicht stumm, Video sichtbar. In der Pause hält nichts den Bildschirm wach, das ist gewollt. Die WebUI nutzt `navigator.wakeLock` deshalb gar nicht, auch nicht im Secure Context.
2. **Progress-Takt passt zu D30:** Desktop meldet versteckt und pausiert mindestens 1×/min, also innerhalb von `Playback:ActiveStreamSeconds` (120), die Pause bleibt aktiv bis `Playback:PausedActiveMinutes`. Mobil im Hintergrund (Chrome Android nach 1 min, Firefox Android, iOS) kommt kein Progress mehr, die Session wird nach 120 s ruhend, so wie für Apps im Hintergrund schon vorgesehen. Kein Web Worker und kein anderer Trick gegen das Einfrieren.
3. **Zusätzliche Meldungen außer dem Takt:** Die WebUI sendet Progress auch bei `visibilitychange` nach `hidden`, bei `pagehide` (`fetch` mit `keepalive: true`) und beim Wiedersichtbarwerden. So stehen Position und Pausenbeginn vor dem Einfrieren in der DB, und eine ruhende Session wird sofort wieder aktiv.
4. **Offen, von Hand auf Geräten:** iOS Safari (JS in der Pause im Hintergrund, PWA im Standalone-Modus), Chrome Android mit spielendem Video im Hintergrund, Firefox Android. Ein anderes Ergebnis ändert nur die Tabelle, nicht den Vertrag (Ruhen nach 120 s ist der ungünstige Fall, und der ist vorgesehen).

## Später

Trickplay-Vorschaubilder (BIF/Sprites per Hintergrundjob), Intro- und Abspann-Erkennung (Audio-Fingerprint über Episoden einer Staffel), Download für Apps (Offline-Kopie, ggf. vorab transkodiert), Chromecast/AirPlay, SyncPlay (gemeinsam schauen).
