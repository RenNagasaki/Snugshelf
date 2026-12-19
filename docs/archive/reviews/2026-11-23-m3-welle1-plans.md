# Review M3 Welle 1: Pläne `m3-sessions`, `m3-direct`, `m3-transcode` (2026-11-23)

**Geprüft:** `.claude/plans/m3-sessions.md`, `.claude/plans/m3-direct.md`, `.claude/plans/m3-transcode.md` gegen
`docs/ROADMAP.md` („Paralleles Arbeiten (Wellen)“, „M3: Wiedergabe“), `src/Snugshelf.Streaming/CLAUDE.md`,
`web/src/player/CLAUDE.md`, `web/CLAUDE.md`, `docs/features/PLAYBACK.md`, `docs/ARCHITECTURE.md` §7, §9, §10,
`docs/OPEN_QUESTIONS.md` D30, D32, D35, D39, D80, D81, `docs/reviews/2026-11-22-m3-welle0.md` und den Code der Welle 0
(`src/Snugshelf.Core/Playback/`, `src/Snugshelf.Data/Playback/`, `src/Snugshelf.Streaming/`, `src/Snugshelf.Server/Playback/`,
`src/Snugshelf.Server/Api/*Endpoints.cs` der Wiedergabe, `tests/Snugshelf.IntegrationTests/Playback/`).

**Ziel:** Sind die drei Pläne parallel ohne Konflikt umsetzbar? Blocker = muss vor dem `claim` in einer Welle 0b auf
`main` gelöst werden.

## Kurzfassung

- **Urteil: noch nicht bereit (not-ready).** Die `touches` sind disjunkt, und die Aufteilung trägt. Es fehlen aber
  Verträge, die zwei Pläne gleichzeitig brauchen (Felder der Entscheidung, Grenzen im Register, Shutdown-Schritt aus dem
  Modul, Hinweis-Codes samt Texten, DTO-Felder), dazu ein gemeinsamer Test-Harness. Ohne sie ändert jeder Plan Dateien
  außerhalb seiner `touches` oder baut dieselben Helfer dreimal.
- **Zählung:** 9 Blocker, 10 Hoch, 9 Mittel, 7 Niedrig.
- **Antworten auf die vier Fragen:**
  1. **Fehlende Verträge in Welle 0:** ja, siehe B-1 bis B-8. Die **UI-Sprache** für Forced-Subs hat keine Quelle
     (B-5). Der **Abspielpunkt** für die Drossel ist vorhanden (N-6, kein Blocker). Die **Hinweis-Codes** des
     Encoder-Fallbacks fehlen samt Texten (B-7). In **`TranscodingStatus`** fehlt das Ergebnis des Selbsttests, in
     **`ActivityView`** fehlen Namen (B-8). Den **Takt aktiv → ruhend** kann `m3-sessions` allein festlegen, aber nur
     über den vorhandenen Timer (H-9).
  2. **`touches`:** disjunkt, aber unvollständig. Es fehlen u. a. `src/Snugshelf.Streaming/Snugshelf.Streaming.csproj`,
     `tests/Snugshelf.Streaming.Tests/Snugshelf.Streaming.Tests.csproj`, `web/playwright.config.ts`,
     `web/src/i18n/locales/*/player.json`, `src/Snugshelf.Server/Users/UserAdminService.cs`,
     `src/Snugshelf.Data/Playback/PlaybackSteps.cs` (`ShowPrefsWriter`) und `src/Snugshelf.Streaming/Playback/DecideFlow.cs`
     (B-1, B-2, B-7, B-9, H-6, H-8). Eine Welle 0b mit gemeinsamem Test-Harness und einer Modul-Methode je Plan ist
     sinnvoll (B-9, H-10).
  3. **Abhängigkeiten:** Kein Plan braucht das *Verhalten* eines anderen, wenn Welle 0b Test-Doubles liefert (B-9).
     Ohne sie kann `m3-transcode` keine Remux-/Transcode-Session über `decide` erzeugen, und `m3-sessions` kann das
     Transcode-Limit nicht über `decide` testen (H-4). Für den Merge gilt: `m3-transcode` vor `m3-direct` (H-4).
  4. **Lücken und Widersprüche:** Keyframes beim Remux (H-5), „Untertitel aus“ je Serie (H-6), mehrteilige Versionen
     (M-5), §10-Tests ohne Besitzer (M-7), Client-IP in der Aktivität gegen D80 (M-1), `Replaced` in `m3-transcode`
     gegen H-2 der Welle 0 (H-1).
- **Die drei wichtigsten Befunde:**
  - B-3: `PlaybackDecision` beschreibt das Ziel nicht vollständig (Audio-Kanäle, Tonemapping, Kopieren oder Umkodieren je
    Spur). `m3-direct` schreibt sie, `m3-transcode` liest sie, und beide laufen gleichzeitig.
  - B-1: Das Register kennt `MaxStreams`/`MaxTranscodes` nicht. `ISessionLiveness` darf nur im Speicher prüfen, und
    `PATCH /users/{id}` meldet eine Änderung nirgends.
  - B-2: `IShutdownStep` liegt im Host (`Snugshelf.Server`), `Snugshelf.Streaming` darf ihn nicht referenzieren, und dem
    Modul fehlt die Hosting-Abhängigkeit für einen Hosted Service. Der Shutdown-Schritt 3 aus §9 ist so nicht
    registrierbar.

## Blocker

### B-1: Grenzen je User fehlen im Register, und eine Änderung über `PATCH /users/{id}` meldet niemand
- **Wo:** `.claude/plans/m3-sessions.md` Z. 22 (Limits auch „beim Übergang ruhend → aktiv“, `ISessionLiveness` liefert
  `Blocked`); `src/Snugshelf.Core/Playback/PlaybackModels.cs` Z. 188–196 (`PlaybackStart` ohne Grenzen);
  `src/Snugshelf.Streaming/Sessions/SessionRegistry.cs` Z. 207–218 (`OpenSession` ohne Grenzen);
  `src/Snugshelf.Server/Users/UserAdminService.cs` Z. 196–197 (nach dem Commit wird nur `visibility.InvalidateUser`
  aufgerufen); `docs/features/PLAYBACK.md` „Spikes M3“, Folge 4 („Ein abgelehnter Medien-Request kostet nur die Prüfung
  im Speicher …, keinen DB-Zugriff“).
- **Befund:** `ISessionLiveness.CheckAsync` und `Touch` laufen im heißen Pfad jedes Segment- und Range-Abrufs und dürfen
  nicht in die DB. Für „ruhend → aktiv nur, wenn das Limit es zulässt“ braucht das Register dort `User.MaxStreams` und
  `User.MaxTranscodes`. Die bekommt es weder über `PlaybackStart` noch über einen Cache, und `UserAdminService.UpdateAsync`
  (nicht in den `touches` von `m3-sessions`) benachrichtigt nach einer Änderung keine Komponente der Wiedergabe.
- **Folge:** `m3-sessions` liest die Grenzen entweder bei jedem Medien-Request aus der DB (verletzt den Spike) oder
  hält sie als Kopie vom Start fest. Dann wirkt eine Senkung von `MaxStreams` erst bei der nächsten Session. Will der
  Plan das ändern, muss er `UserAdminService.cs` anfassen.
- **Vorschlag (Welle 0b):** Entscheiden und als Vertrag festhalten:
  (a) `PlaybackStart` bekommt `int? MaxStreams, int? MaxTranscodes` (lädt `DecideFlow`, wo der User ohnehin frisch
  gelesen wird), und das Register hält sie je offener Session; dazu (b) ein Vertrag `IPlaybackLimitsChanged`
  (Core/Playback, z. B. `void UserLimitsChanged(Guid userId, int? maxStreams, int? maxTranscodes)`), den
  `UserAdminService` in derselben `committed`-Aktion wie `InvalidateUser` aufruft. Welle 0 registriert eine leere
  Umsetzung, `m3-sessions` ersetzt sie. Satz für D81/PLAYBACK: „Grenzen je User hält das Register im Speicher, Stand des
  letzten `decide` oder der letzten Änderung über `PATCH /users/{id}` (nach dem Commit), nie aus der DB im Medien-Request.“

### B-2: Shutdown-Schritt und Hosted Service sind aus `Snugshelf.Streaming` nicht registrierbar
- **Wo:** `src/Snugshelf.Server/Startup/IShutdownStep.cs` Z. 1–8 („Fachmodule registrieren ihre Schritte per DI“, liegt
  aber im Namespace `Snugshelf.Server.Startup`); `tests/Snugshelf.ArchitectureTests/Layering.cs` Z. 47–50 (Module dürfen
  nur Data und Core referenzieren); `src/Snugshelf.Streaming/Snugshelf.Streaming.csproj` (nur `ProjectReference` auf Data,
  kein `FrameworkReference Microsoft.AspNetCore.App` wie bei Scanning, Metadata und Integrations);
  `.claude/plans/m3-transcode.md` Z. 26 („Shutdown beendet alle Prozesse (ARCHITECTURE §9)“) und Z. 44 („Hosted Service für
  Aufräumen“); `docs/ARCHITECTURE.md` §9 „Graceful Shutdown“ (Schritt 3 nach dem Fortschrittspuffer, Schritt 2).
- **Befund:** `m3-transcode` darf DI nur in `StreamingModule` eintragen, `IShutdownStep` ist von dort nicht sichtbar, und
  `SnugshelfHost.cs` ist Welle 0. Ein `IHostedService.StopAsync` als Ausweg hat keine definierte Reihenfolge gegenüber dem
  Schritt 20 (Puffer) und braucht `Microsoft.Extensions.Hosting.Abstractions`, die das Modul heute nicht hat (bitte beim
  Umsetzen prüfen: transitiv über EF Core kommt sie nach meinem Stand nicht). Die Projektdatei steht in keinen `touches`.
- **Folge:** Entweder ändert `m3-transcode` `Snugshelf.Streaming.csproj` und `packages.lock.json` (fremd), oder §9
  Schritt 3 bleibt unerfüllt (FFmpeg-Prozesse überleben den Stop bis `SIGKILL` des Containers, `/transcode` bleibt voll).
- **Vorschlag (Welle 0b):** `IShutdownStep` nach `src/Snugshelf.Data/Lifecycle/` verschieben (wie `IStartupStep`, D63),
  Namespace `Snugshelf.Data.Lifecycle`, samt Konstanten `ShutdownOrder.Progress = 20`, `Transcode = 30`, `Jobs = 40`. In
  `Snugshelf.Streaming.csproj` `<FrameworkReference Include="Microsoft.AspNetCore.App" />` ergänzen (wie
  `Snugshelf.Scanning`), Lock-Datei neu erzeugen. Damit kann `m3-transcode` Shutdown-Schritt und Aufräum-Dienst im Modul
  registrieren.

### B-3: `PlaybackDecision` beschreibt das Ziel für `m3-transcode` nicht vollständig
- **Wo:** `src/Snugshelf.Core/Playback/PlaybackModels.cs` Z. 61–72; `.claude/plans/m3-direct.md` Z. 21 („Remux, wenn nur
  der Container nicht passt (Audio ggf. umkodieren)“, „HDR→SDR“) und Z. 30 („Neue Felder in der Entscheidung wären ein
  Vertragsbruch → Befund Welle 0b“); `.claude/plans/m3-transcode.md` Z. 22 („Audio nur umkodieren, wenn die Entscheidung es
  verlangt“, „HDR→SDR per Tonemapping“); `PlaybackReasons.AudioChannelsExceeded` (`PlaybackVocabulary.cs` Z. 164).
- **Befund:** Die Entscheidung trägt Ziel-Container, -Codecs, `MaxBitrate` und `Resolution`, aber nicht:
  - die **Kanalzahl** des Ziel-Audios (TrueHD 7.1 → AAC mit wie vielen Kanälen? Das Profil kennt `MaxChannels`, die
    Entscheidung nicht; `audio_channels_exceeded` ist nicht umsetzbar);
  - ob **Tonemapping** nötig ist (Ziel-`VideoRange`). Heute bliebe nur, `Reasons` nach `hdr_tonemap` zu durchsuchen. Das
    koppelt das Verhalten an Anzeige-Codes;
  - ob Video und Audio **kopiert oder umkodiert** werden. Abgeleitet aus „Ziel-Codec ≠ Quell-Codec“ ist es mehrdeutig,
    etwa wenn die Bitrate über `MaxBitrate` liegt und der Codec gleich bleibt.
  Dazu kennt `TranscodeCapabilities.VideoEncoders` FFmpeg-Encoder-Namen (`libx264`, Z. 103–107), der Decider braucht aber
  Ziel-Codecs aus dem Vokabular (`VideoCodecs`).
- **Folge:** Beide Pläne erfinden gleichzeitig eine Auslegung oder ändern `PlaybackModels.cs` (Welle-0-Code, in keinen
  `touches`): ein sicherer Merge-Konflikt oder ein stiller Bruch des Vertrags.
- **Vorschlag (Welle 0b):** `PlaybackDecision` ergänzen um `bool VideoCopy`, `bool AudioCopy`, `int? AudioChannels`,
  `string? VideoRange` (Ziel, `sdr` bei Tonemapping) und den Satz „Bei `Mode=Remux` ist `VideoCopy=true`; `m3-transcode`
  liest nur diese Felder, nie `Reasons`“. `TranscodeCapabilities` um `IReadOnlyList<string> TargetVideoCodecs` (Vokabular)
  ergänzen, Welle 0 `[h264]`. Fixture `tests/fixtures/playback/codecs.tsv` bleibt. JSON bleibt rückwärtskompatibel, weil
  `PlaybackJson.ReadDecision` fehlende Felder mit Standardwerten liest.

### B-4: Für „Video (Codec, Level, HDR)“ fehlen Profil, Level und Bit-Tiefe in den Daten
- **Wo:** `.claude/plans/m3-direct.md` Z. 21 („Direct Play, wenn Container, Video (Codec, Level, HDR) …“);
  `src/Snugshelf.Core/Entities/Media.cs` Z. 59–82 (`MediaStream` ohne Profile/Level/BitDepth);
  `src/Snugshelf.Scanning/Probing/IMediaProbe.cs` Z. 23–31 (`ProbedStream` ebenso); `VideoCodecProfile.MaxLevel`
  (`PlaybackModels.cs` Z. 47).
- **Befund:** Das Geräteprofil kann `maxLevel` senden, die Quelle hat keinen Wert zum Vergleichen. Ohne Profil und
  Bit-Tiefe hält der Decider H.264 High 10 (10 Bit) für Direct-Play-fähig, die gängigen Browser dekodieren es nicht. Der
  Player bleibt dann schwarz, und es kommt kein HTTP-Fehler, den der Ablauf D35 sehen könnte. Die Felder nachzuziehen
  braucht eine Migration und eine Änderung des Scanners, und die Pläne verbieten Migrationen.
- **Folge:** Entweder ist die Testtabelle („HEVC ohne Profil-Unterstützung“, Level) nicht erfüllbar, oder ein Plan baut
  heimlich eine Migration.
- **Vorschlag (Welle 0b), eins von beiden:**
  (a) Migration `AddStreamVideoDetails` für beide Provider (`MediaStream.Profile`, `Level`, `BitDepth`), `FfprobeOutput`
  liest `profile`, `level`, `bits_per_raw_sample`/`pix_fmt`, ein Rescan füllt den Bestand, Zeile in DATA_MODEL; oder
  (b) im Plan ausdrücklich streichen: „M3 vergleicht kein Level/Profil; 10-Bit-H.264 wird über `pix_fmt` nicht erkannt und
  gilt als Direct Play“, Folgepunkt in ROADMAP M5. Empfehlung: (a), weil Hi10P-Anime sonst stumm scheitert.

### B-5: Die UI-Sprache für Forced-Subs hat keine Quelle
- **Wo:** `.claude/plans/m3-direct.md` Z. 22 und Z. 45 („Offen: … `Accept-Language` des `decide`-Requests, sonst
  Server-Standard“); `docs/features/PLAYBACK.md` „Untertitel“ (Forced-Subs „an, wenn die Audiosprache der UI-Sprache
  entspricht“); `src/Snugshelf.Core/Entities/User.cs` Z. 27 (`Locale = "en"`); `src/Snugshelf.Server` (kein Treffer für
  `Locale`, das Feld ist über `GET/PUT /users/me` nicht erreichbar, obwohl ARCHITECTURE §7 „Eigenes Konto“ „Sprache“ nennt).
- **Befund:** `PlaybackContext.User.Locale` steht dem Decider zur Verfügung, wird aber nie gesetzt (immer `en`).
  `DecideRequest` und `DeviceProfile` haben kein Sprachfeld. `Accept-Language` stünde nicht im `PlaybackContext`, den
  `DecideFlow` (unveränderlich) baut, und eine App schickt ihn nicht verlässlich.
- **Folge:** `m3-direct` kann die Regel nicht API-first umsetzen, ohne `DecideFlow` oder `DecideRequest` zu ändern.
- **Vorschlag (Welle 0b):** `DecideRequest.UiLanguage` (BCP 47, optional) einführen. `DecideFlow` normalisiert über
  `PlaybackLanguages.Normalize` und legt den Wert in den `PlaybackContext` (`string? UiLanguage`, ISO 639-2/B), ohne Wert
  `User.Locale`. Die WebUI (`m3-player-web`) schickt `i18n.language`. Satz für PLAYBACK „Untertitel“: „UI-Sprache =
  `uiLanguage` aus `decide`, sonst `User.Locale`.“ Ob `User.Locale` über `/users/me` setzbar wird, ist eine eigene Frage
  (Nachzug).

### B-6: `playback.transcode_space` hat weder Prüfstelle noch eine Antwort in `GET /sessions/{id}`
- **Wo:** `src/Snugshelf.Streaming/Transcoding/ITranscodeManager.cs` Z. 15 (`HasSpaceForNewProcessAsync` wird nirgends
  aufgerufen, auch nicht in `DecideFlow.cs` Z. 94–102); `src/Snugshelf.Core/Playback/PlaybackModels.cs` Z. 167–170
  (`SessionView.BlockedBy` kennt nur `limit`); `.claude/plans/m3-transcode.md` Z. 24 und Z. 34 („429
  `playback.transcode_space` über `GET /sessions/{id}`“); `docs/features/PLAYBACK.md` „Spikes M3“, Folge 3 („bekommt ein
  **neuer** Remux oder Transcode 429“); D35.
- **Befund:** Prozesse starten erst beim Segment-Abruf, also käme der 429 nur aus `/stream`. Der Ablauf D35 fragt danach
  `GET /sessions/{id}`, bekommt `active` ohne `blockedBy`, versucht dieselbe URL, holt per `decide` neue URLs und geht in
  den Backoff. Die Meldung „kein Platz“ erscheint nie, die Last wiederholt sich. `decide` selbst kann nicht ablehnen, weil
  `DecideFlow` nicht geändert werden darf und `ITranscodeManager` nicht in Core liegt.
- **Vorschlag (Welle 0b):** (1) `SessionView.BlockedByTranscodeSpace = "transcode_space"` ergänzen, das Register setzt es
  über eine neue Methode `ISessionRegistry.MarkBlocked(Guid sessionId, string? blockedBy)` (Aufrufer: `m3-transcode`, beim
  Ablehnen eines Prozesses; zurückgesetzt beim nächsten erfolgreichen Start). (2) `DecideFlow` fragt bei `Mode` Remux oder
  Transcode vor `StartOrReplaceAsync` einen Core-Vertrag `ITranscodeSpace.HasSpaceAsync` (Umsetzung `m3-transcode`, Welle 0
  immer `true`) und antwortet 429 `playback.transcode_space`. (3) Texte in `player.json` (vorhanden). Satz in ARCHITECTURE §7
  „Ablauf nach einem Abspielfehler“: „… bei `blockedBy=transcode_space` die Platz-Meldung, Retry erst nach Nutzer-Aktion“.

### B-7: Hinweis-Codes (Admin-Hinweise) für „keine GPU“ und „Encoder-Fallback je Session“ fehlen samt Texten
- **Wo:** `.claude/plans/m3-transcode.md` Z. 28 („keine GPU → Software mit Admin-Hinweis (`IAdminNotices`) …, Hinweis
  dedupliziert über Code und Encoder“); `src/Snugshelf.Core/Notices/IAdminNotices.cs` Z. 10 (`code`, `scope`);
  `web/src/i18n/locales/en/player.json` (nur `transcode_space` aus dem Transcode-Bereich); `web/CLAUDE.md` „Bereiche“
  (Hinweise zeigen `errors.<code>`, `playback.*` gehören in `player.json`); ROADMAP „Ablauf“ Punkt 1 („Texte für die
  eigenen Fehlercodes schreibt Welle 0 selbst“).
- **Befund:** Es gibt keine Konstanten und keine Texte. `player.json` steht in keinen `touches`.
- **Vorschlag (Welle 0b):** In `Core/Playback` eine Klasse `PlaybackNotices` mit `HardwareUnavailable =
  "playback.hardware_unavailable"` (Scope = konfigurierte Hardware, z. B. `nvenc`), `EncoderFallback =
  "playback.encoder_fallback"` (Scope = Encoder, z. B. `h264_nvenc`) und `SelfTestFailed = "playback.selftest_failed"`,
  Texte `errors.playback.*` in `player.json` de/en, `PlaybackTextsTests` auf `PlaybackNotices` ausdehnen.

### B-8: DTO-Lücken in `TranscodingStatus` und `ActivityView`
- **Wo:** `src/Snugshelf.Core/Playback/PlaybackApi.cs` Z. 40–60 (`ActivityView` nur mit IDs) und Z. 66–72
  (`TranscodingStatus`); `src/Snugshelf.Server/Api/TranscodingEndpoints.cs` Z. 21–28 (Selbsttest liefert
  `TranscodingStatus`); `docs/features/PLAYBACK.md` „Hardware“ und ARCHITECTURE §9 `Transcode:Hardware` („der Selbsttest
  schlägt einen Wert vor“); `.claude/plans/m3-sessions.md` Z. 29 („`ActivityView` mit User, Device, Item …“).
- **Befund:**
  - `TranscodingStatus` hat kein Feld für das Ergebnis des Selbsttests: je Encoder ok/Fehler, Zeitpunkt, vorgeschlagenes
    `Transcode:Hardware`. Der Admin sieht nach `POST …/selftest` nicht, warum NVENC fehlt.
  - `ActivityView` liefert nur `UserId`, `DeviceId`, `ItemId`. Die Seite „Aktivität“ (`m3-player-web`) müsste je Zeile
    `/users/{id}`, Devices und `/items/{id}` nachladen (N+1). Ein Feld für Encoder bzw. Hardware/Software-Fallback der
    Session fehlt auch, obwohl der Fallback je Session (B-7) dort sichtbar sein sollte.
  - Beide DTOs liegen in Welle-0-Code, den kein Plan ändern darf.
- **Vorschlag (Welle 0b):** `TranscodingStatus` + `SelfTest(DateTimeOffset? TestedAt, string? SuggestedHardware,
  IReadOnlyList<EncoderTest> Encoders)` mit `EncoderTest(string Encoder, bool Ok, string? Error)`. `ActivityView` + `string
  UserName`, `string DeviceName`, `string ItemTitle`, `string? Encoder` (leer bei Direct Play/Remux). Die Namen lädt der
  Endpunkt in einer Abfrage je Liste. `OpenAPI`/`schema.gen.ts` neu erzeugen. Die Client-IP bleibt draußen (M-1).

### B-9: Gemeinsamer Test-Harness, Test-Doubles und FFmpeg-Helfer fehlen; alle drei Pläne bauen sie sonst selbst
- **Wo:** `tests/Snugshelf.IntegrationTests/Playback/PlaybackFlowTests.cs` Z. 35–78 (`Profile`, `StartAsync`,
  `AddMovieAsync`, `DecideAsync`, `GetAnonymousAsync` sind `private`); `tests/Snugshelf.Streaming.Tests/` (leer, csproj ohne
  `Microsoft.Extensions.TimeProvider.Testing`, das `m3-sessions` Z. 37 braucht); FFmpeg-Pfad nur in
  `src/Snugshelf.Scanning/Probing/FfprobeMediaProbe.cs` Z. 12–24 (Module kennen einander nicht); Gemeinsame Regel „Testmedien
  erzeugt der Test zur Laufzeit mit dem installierten ffmpeg (`lavfi`)“ in allen drei Plänen.
- **Befund:** Jeder Plan braucht (a) einen Host mit echter Anmeldung, Bibliothek, Item, Version und Datei, (b) ein per
  `lavfi` erzeugtes Testmedium samt passender `MediaStream`-Zeilen, (c) einen FFmpeg-Locator und einen Prozess-Helfer
  (Start, Abbruch per CancellationToken, stderr-Puffer, Prozessbaum beenden; `m3-direct` für `/subtitles`, `m3-transcode`
  für HLS, beide für ffprobe-Prüfungen) und (d) für `m3-sessions`/`m3-transcode` einen Decider, der Remux oder Transcode
  liefert, samt einer HLS-URL-Fabrik (sonst H-4). Drei Kopien widersprechen der globalen Regel gegen doppelten Code, und
  die Projektdateien liegen in keinen `touches`.
- **Vorschlag (Welle 0b):**
  - `tests/Snugshelf.IntegrationTests/Playback/PlaybackHarness.cs` (öffentlich: `StartAsync`, `AddMovieAsync(…, TestMedia?)`,
    `DecideAsync`, `GetAnonymousAsync`, `Profiles.Browser`/`Profiles.Mkv`), `PlaybackFlowTests` darauf umstellen.
  - `tests/Snugshelf.IntegrationTests/Playback/TestMedia.cs` (lavfi: h264/aac in MP4 und MKV, zwei Audiospuren, SRT
    eingebettet und extern, wenige Sekunden, Ausgabe in den Temp-Ordner der Test-DB).
  - `tests/Snugshelf.IntegrationTests/Playback/TestDoubles.cs`: `FixedDecider(PlaybackDecision)`, `FakeHlsUrlFactory`
    (Modes Remux/Transcode).
  - `src/Snugshelf.Streaming/Ffmpeg/FfmpegTools.cs` (Pfade für ffmpeg/ffprobe wie beim Scanner, Prozess-Helfer).
    Langfristig sollte der Scanner denselben Locator nutzen (Nachzug, er liegt in einem anderen Modul).
  - `Snugshelf.Streaming.Tests.csproj` + `Microsoft.Extensions.TimeProvider.Testing`, Fixtures per `CopyToOutputDirectory`
    für `tests/fixtures/playback/**`.

## Hoch

### H-1: `m3-transcode` will bei `Replaced` neu starten; `Replaced` heißt aber „diese Session ist zu Ende“
- **Wo:** `.claude/plans/m3-transcode.md` Z. 26 („`Replaced`/`DecisionChanged` → neu starten“);
  `src/Snugshelf.Core/Events/DomainEvents.cs` Z. 22–26 („ersetzt (Ende `Replaced` durch eine neue des Devices)“);
  `SessionRegistry.cs` Z. 53–54 (die alte Session endet mit `Kind=Replaced`, die neue meldet `Started`).
- **Vorschlag:** Plantext ändern auf „`Ended` und `Replaced` → Prozess beenden, Ordner löschen; `DecisionChanged` → neu
  starten (Version, Spuren oder Modus neu); `Started` → nichts (Prozess startet beim ersten Abruf)“. Test: zweites `decide`
  desselben Devices → Prozess der ersten Session weg, Ordner weg.

### H-2: Das server-weite Transcode-Limit ist mit der Sperre je User nicht serialisiert
- **Wo:** `.claude/plans/m3-sessions.md` Z. 22 und Z. 38 („Gleichzeitige Starts unter Limit 1 → genau einer gewinnt“);
  `SessionRegistry.cs` Z. 43–47 (`_userLocks` je User).
- **Befund:** Zwei verschiedene User können gleichzeitig den letzten Platz von `Playback:ServerMaxTranscodes` belegen.
  Dasselbe gilt für den Übergang ruhend → aktiv über `Touch` (synchron, ohne Sperre).
- **Vorschlag:** In den Plan schreiben: „Prüfung und Belegung von `ServerMaxTranscodes` unter einer zweiten, globalen
  Sperre (nach der Sperre je User, feste Reihenfolge); der Übergang über `Touch`/`CheckAsync` prüft unter derselben Sperre
  (synchron, `lock`)“. Test: zwei User, `ServerMaxTranscodes=1`, gleichzeitiger Start → genau ein 429.

### H-3: Eine neue Session auf demselben Device darf die ersetzte nicht mitzählen
- **Wo:** `.claude/plans/m3-sessions.md` Z. 22 („die eigene Session zählt beim Ersetzen nicht doppelt“ nur für
  `sessionId`); `PlaybackSessionStore.cs` Z. 36–44 (neuer Start beendet die offene Session des Devices).
- **Befund:** Mit `MaxStreams=1` würde „Nächste Folge“ (neuer `decide` ohne `sessionId`, gleiches Device) mit 429
  abgelehnt, weil die Vorgänger-Session noch aktiv ist.
- **Vorschlag:** Plantext: „Beim Start zählt eine offene Session desselben Devices nicht mit (sie endet mit `Replaced`)“.
  Test: `MaxStreams=1`, Folge 1 läuft, `decide` Folge 2 auf demselben Device → 200, Folge 1 `Replaced`.

### H-4: `DecideFlow` antwortet 501 vor der Limit-Prüfung; Tests und Merge-Reihenfolge hängen daran
- **Wo:** `src/Snugshelf.Streaming/Playback/DecideFlow.cs` Z. 95–100 (Fabrik-Prüfung vor `StartOrReplaceAsync`);
  `.claude/plans/m3-sessions.md` Z. 36 („Wechsel auf Transcode bei vollem `MaxTranscodes` → 429“);
  `.claude/plans/m3-transcode.md` Z. 37 (Remux/Transcode-Integration); ROADMAP „Ablauf“ Punkt 4.
- **Befund:** Im Worktree von `m3-sessions` gibt es weder Transcode-Entscheidungen noch eine HLS-Fabrik, `decide` endet
  mit 501, bevor das Limit greift. `m3-transcode` bekommt mit `DirectPlayDecider` nie eine Remux-Session. Nach dem Merge
  von `m3-direct` ohne `m3-transcode` antwortet `decide` für jede MKV im Browser 501.
- **Vorschlag:** Test-Doubles aus B-9 (`FixedDecider`, `FakeHlsUrlFactory`) per `extra`-DI in den Plan-Tests. Merge-Reihenfolge
  in ROADMAP M3 festhalten: `m3-sessions` → `m3-transcode` → `m3-direct` (`m3-direct` hat die meisten Engpass-Änderungen:
  `PlaybackFlowTests`, `web/CLAUDE.md`).

### H-5: Remux mit `-c copy` und eine VOD-Playlist mit festen 6-s-Segmenten passen ohne Keyframe-Index nicht zusammen
- **Wo:** `.claude/plans/m3-transcode.md` Z. 21–25 („VOD-Playlist mit allen Segmenten (Segmente entstehen bei Bedarf)“,
  „Seek: FFmpeg mit `-ss` neu, Segmentnummer passend“); `docs/features/PLAYBACK.md` „Transcoding“ und „Spikes M3“
  (gemessen: Durchsatz und CPU, nicht Seek oder Segmentgrenzen beim Kopieren).
- **Befund:** Beim Kopieren schneidet FFmpeg nur an Keyframes. Segmentdauern weichen deshalb von 6 s ab, und ein Neustart
  mit `-ss` landet auf dem vorigen Keyframe. Eine vorab geschriebene Playlist mit `N × 6 s` stimmt dann nicht mit den
  Segmenten überein: Sprünge, doppelte oder fehlende Sekunden, hls.js-Fehler bei `#EXTINF`-Abweichungen. Andere
  Medienserver lösen das, soweit bekannt, über eine Keyframe-Liste der Quelle. Das ist hier nicht geprüft.
- **Vorschlag:** Vor dem `claim` im Plan entscheiden und mit einem Test belegen: (a) Keyframe-Liste per ffprobe
  (`-skip_frame nokey -show_entries packet=pts_time,flags`) je Datei, Cache unter `/cache/keyframes/{fileId}-{mtime}`,
  Segmentgrenzen = Keyframes ≥ 6 s; oder (b) bei Remux `EVENT`-Playlist ohne Vorab-Länge. Prüfung: Seek in einer
  Remux-Session mit 2-s-GOP und 10-s-GOP, `ffprobe` über die Segmente lückenlos.

### H-6: „Untertitel aus“ je Serie ist nicht ausdrückbar, und die Regel „wann“ liegt außerhalb der `touches`
- **Wo:** `src/Snugshelf.Streaming/Playback/DecideFlow.cs` Z. 104–108 (Schreiben nur bei gewählter Spur, Modus nur
  `Forced`/`Always`); `src/Snugshelf.Core/Playback/PlaybackContracts.cs` Z. 94–101 („die Regel ‚wann‘ verfeinert
  `m3-direct`“); `src/Snugshelf.Data/Playback/PlaybackSteps.cs` Z. 29 (`ShowPrefsWriter`); `PlaybackApi.cs` Z. 11–19
  (`SubtitleStreamId = null` heißt „keine Wahl“); `.claude/plans/m3-direct.md` Z. 22 und Z. 35.
- **Befund:** Wer bei einer Serie Untertitel ausschaltet, kann das nicht übermitteln, und es wird nicht gemerkt
  (`plexautolanguages`-Ersatz, PLAYBACK „Spurwahl“). Die Verfeinerung „wann“ verlangt eine Änderung von `DecideFlow` oder
  `ShowPrefsWriter`, beide nicht in den `touches`.
- **Vorschlag (Welle 0b, empfohlen vor dem `claim`):** `DecideRequest.SubtitleOff` (bool) ergänzen; `DecideFlow` schreibt
  dann `SubtitleMode.Off` an die Serie und gibt `SubtitleOff` als `PlaybackDecisionInput.SubtitleOff` an den Decider. Die
  Regel „wann“ als Methode des Deciders (`ShowPrefsChange? ShowPrefsFor(input, decision)`) in den Vertrag, damit
  `m3-direct` sie in `Decision/` umsetzt und `DecideFlow` nur noch schreibt.

### H-7: Die Sprachliste auf `/account` braucht die Abbildung ISO 639-2/B ↔ BCP 47 im Browser
- **Wo:** `.claude/plans/m3-direct.md` Z. 22 („Sprachen nur über `PlaybackLanguages`“) und Z. 27 („Sprachliste mit Namen
  über `Intl.DisplayNames`“); `PlaybackVocabulary.cs` Z. 204–251 (die Tabelle gibt es nur in C#).
- **Befund:** `GET /users/me` liefert `ger`, `Intl.DisplayNames` braucht `de`. Die WebUI müsste die Tabelle in TypeScript
  nachbauen, eine zweite Abbildung neben „der einzigen“.
- **Vorschlag (Welle 0b):** `GET /playback/languages` (angemeldet) mit `[{ code: "ger", bcp47: "de" }, …]` aus
  `PlaybackLanguages`, DTO in `PlaybackApi.cs`, Endpunkt in `PlaybackEndpoints.cs`. Die WebUI zeigt den Namen über
  `Intl.DisplayNames` zu `bcp47`.

### H-8: `account.spec.ts` liefe parallel zur Ersteinrichtung; `playwright.config.ts` steht in keinen `touches`
- **Wo:** `.claude/plans/m3-direct.md` Z. 10 und Z. 37; `web/playwright.config.ts` Z. 54–80 (neue Specs ohne Muster
  landen in `prefix`/`lan`, neben `onboarding.spec.ts`, das erst den Admin anlegt); `web/CLAUDE.md` „Admin-Seiten“
  (Limit `auth` 10/min je IP, je Datei eine Anmeldung).
- **Vorschlag:** `web/playwright.config.ts` in die `touches` von `m3-direct` (sonst niemand in Welle 1) und
  `account.spec.ts` in `itemSpec` aufnehmen bzw. ein Projekt `<lauf>-account` mit `dependencies: ['<lauf>-admin']`
  anlegen. Anmeldung einmal je Datei, `submitPastRateLimit`.

### H-9: Takt aktiv ↔ ruhend: `session-timeout` läuft alle 5 min, ein neuer Timer ist aus dem Plan nicht registrierbar
- **Wo:** `.claude/plans/m3-sessions.md` Z. 26 und Z. 46 („Vorschlag 30 s, wie `progress-flush`“);
  `src/Snugshelf.Server/Playback/PlaybackWriteBuffer.cs` Z. 92–100 (`Cron => "*/5 * * * *"`, ruft nur `CloseIdleAsync`);
  `src/Snugshelf.Server/SnugshelfHost.cs` Z. 94 (Registrierung im Host, Welle 0); PLAYBACK „Aktiv oder ruhend“ („SSE meldet
  beide Übergänge“).
- **Befund:** Weil die Datei in den `touches` liegt, kann `m3-sessions` den Cron von `SessionTimeoutTimer` auf
  `*/30 * * * * *` setzen. `ISessionRegistry` hat aber keine Methode für die Übergänge, `CloseIdleAsync` müsste sie
  nebenbei erledigen. Ein Übergang wird so frühestens nach 30 s gemeldet, ein Tab ohne Stop belegt `MaxStreams` also bis
  zu 2 min 30 s statt der zugesagten 2 min (PLAYBACK).
- **Vorschlag:** Im Plan festlegen: `SessionTimeoutTimer` alle 30 s, `CloseIdleAsync` prüft zuerst Übergänge (Event
  `session`), dann Idle. Die Grenze „höchstens 2 min“ in PLAYBACK auf „höchstens `ActiveStreamSeconds` + 30 s“ ändern, oder
  den Zustand beim Limit-Check ohnehin live rechnen (macht `StateOf` schon). Der Takt betrifft dann nur die Meldung, nicht
  das Limit. Das ausdrücklich in den Plan schreiben. Einen eigenen Vertrag braucht es dafür nicht.

### H-10: Je Plan eine eigene Modul-Methode statt Blöcken in `StreamingModule.cs`
- **Wo:** `src/Snugshelf.Streaming/StreamingModule.cs` Z. 19–36; Gemeinsame Regel „DI“ in allen drei Plänen;
  ROADMAP-Regel „Einsortieren statt anhängen“.
- **Befund:** Drei Blöcke am selben Ende von `AddSnugshelfStreaming` kollidieren beim Merge sicher. Die Reihenfolge ist
  dabei Verhalten: „letzte Registrierung gewinnt“, und `IStreamUrlFactory` wird per `FirstOrDefault` gewählt.
- **Vorschlag (Welle 0b):** In `AddSnugshelfStreaming` nach den Welle-0-Registrierungen fest aufrufen:
  `services.AddSnugshelfSessions(); services.AddSnugshelfDirectPlay(); services.AddSnugshelfTranscoding();`, je eine leere
  Methode in `Sessions/SessionsModule.cs`, `Direct/DirectModule.cs` und `Transcoding/TranscodingModule.cs` (in den
  `touches` des jeweiligen Plans). `AddSnugshelfGenerationSteps` ruft `SessionsModule.AddGenerationSteps` (CLI). Dann
  verschwindet `StreamingModule.cs` aus allen `shared`.

## Mittel

### M-1: Client-IP in der Aktivität widerspricht D80 und dem DTO
- **Wo:** `.claude/plans/m3-sessions.md` Z. 29 („Client-IP nur aus dem Speicher (M-8)“); `PlaybackApi.cs` Z. 39 („Keine
  Client-IP (D80)“); `ActivityEndpoints.cs` Z. 17 („without client addresses“); D80 (1).
- **Vorschlag:** Aus dem Plan streichen („keine Client-IP, nur `IsRemote`, D80“). Soll die IP doch kommen, ist das eine
  neue Entscheidung (Nachzug) samt DTO-Feld in Welle 0b.

### M-2: `Timeout` muss überall `EndedAt = LastStreamedAt` setzen, `CloseAsync` setzt `now`
- **Wo:** `PlaybackSessionStore.cs` Z. 84–92; `PlaybackParticipants.cs` Z. 162 (`CloseOpenAsync`); ARCHITECTURE §7
  („beide Wege setzen `EndReason=Timeout` und `EndedAt = LastStreamedAt` wie der Start“), §9 Schritt 11;
  `.claude/plans/m3-sessions.md` Z. 23 und Z. 25.
- **Vorschlag:** Plantext ergänzen: „`CloseAsync(…, Timeout)` setzt `EndedAt = LastStreamedAt` (`SetProperty(s => s.EndedAt,
  s => s.LastStreamedAt)`), auch in `LoadAsync` und im Timer“. Test: idle Session schließen → `EndedAt` = letzte Aktivität.

### M-3: `IEventBus.Publish` ist synchron und läuft im Register unter der Sperre je User
- **Wo:** `src/Snugshelf.Core/Events/IEventBus.cs` Z. 13–16; `SessionRegistry.cs` Z. 58–61 (Publish innerhalb von
  `gate`); `.claude/plans/m3-transcode.md` Z. 26.
- **Befund:** Beendet der Transcode-Handler FFmpeg und löscht den Ordner synchron, blockiert er den Start der nächsten
  Session desselben Users und den Aufrufer von `ApplyEnded` (`AuthChange.Committed`, synchron).
- **Vorschlag:** In den Plan: „Der Handler legt nur einen Auftrag in einen `Channel<…>`, ein Hintergrunddienst beendet
  Prozesse (SIGTERM, 5 s, SIGKILL) und löscht Ordner; Ausnahmen bleiben im Dienst“.

### M-4: `DirectPlayDecider.cs` enthält auch `DirectFileUrlFactory` und `SoftwareTranscodeCapabilities`
- **Wo:** `src/Snugshelf.Streaming/Playback/DirectPlayDecider.cs` Z. 36–52; `StreamingModule.cs` Z. 26–28;
  `.claude/plans/m3-direct.md` Z. 10 und Z. 24 („`DirectFileUrlFactory` bleibt bzw. wandert nach `Direct/`“).
- **Befund:** Löscht oder verschiebt `m3-direct` die Datei, brechen Registrierungen in `StreamingModule.cs`. Registriert
  `m3-direct` eine verschobene Fabrik zusätzlich, gibt es zwei Fabriken für Direct Play, und `FirstOrDefault` nimmt die alte.
  `SoftwareTranscodeCapabilities` gehört fachlich `m3-transcode`, liegt aber in den `touches` von `m3-direct`.
- **Vorschlag:** In beide Pläne: „`DirectPlayDecider.cs` wird nicht gelöscht oder verschoben. `m3-direct` ersetzt nur
  per Registrierung, Änderungen an `DirectFileUrlFactory` direkt dort. `m3-transcode` ersetzt `ITranscodeCapabilities`
  per Registrierung und ändert die Datei nicht.“

### M-5: Versionen mit mehreren Dateien sind keinem Plan zugeordnet
- **Wo:** `DirectPlayDecider.cs` Z. 43 (`DirectFileUrlFactory` nimmt die erste Datei nach Pfad); `MediaVersion.Files`
  (`Media.cs` Z. 29); PLAYBACK nennt den Fall nicht.
- **Befund:** Ein zweiteiliger Film (CD1/CD2) spielt als Direct Play nur Teil 1, Remux/Transcode haben keinen Plan
  für ein Zusammenfügen.
- **Vorschlag:** Entscheiden (Nachzug oder `m3-direct`): „Versionen mit mehr als einer Datei → Remux/Transcode über das
  FFmpeg-Concat-Demuxer-Format“ oder „nur die erste Datei, Begründung `multi_file_unsupported`“ (dann neuer Code in
  `PlaybackReasons` samt Texten in Welle 0b).

### M-6: `/subtitles`: Aufräumen des Caches, Nebenläufigkeit, Kosten eingebetteter Spuren, externe Pfade
- **Wo:** `.claude/plans/m3-direct.md` Z. 25 und Z. 46; `Media.cs` Z. 80–81 (`ExternalPath`, vom Scanner gefüllt:
  `src/Snugshelf.Scanning/Discovery/ExternalSubtitles.cs`, `LibraryScanner.cs` Z. 452–502).
- **Befund:** Die Frage im Plan ist beantwortet: Externe `.srt` sind `MediaStream`s mit `ExternalPath`. Offen bleiben:
  (a) Wer räumt `/cache` auf (kein `IHousekeepingStep`)? (b) Zwei gleichzeitige Abrufe derselben Spur (atomar schreiben,
  temp + `rename`)? (c) Eingebettete Spuren in einer 50-GB-MKV muss FFmpeg über die ganze Datei demuxen, das ist nicht
  „gestreamt“ und kann Minuten dauern. (d) `ExternalPath` muss wie `/files` unterhalb der Bibliotheksordner liegen.
- **Vorschlag:** In den Plan: `IHousekeepingStep` `subtitle-cache` (Einträge ohne Zugriff seit 30 Tagen, im Modul
  registriert), Schreiben über temp + `rename`, ein Prozess je Spur zugleich (`SemaphoreSlim` je Schlüssel), Timeout und
  Test mit einer eingebetteten Spur am Dateiende, Prüfung „unter einem Bibliotheksordner“ auch für `ExternalPath`.

### M-7: Sicherheitstests aus §10 ohne Besitzer
- **Wo:** `docs/ARCHITECTURE.md` §10 „Sicherheitstests“ und „Integration“.
- **Befund:** Keinem Welle-1-Plan zugeordnet sind: „Direct Play 5 h am Stück, eine Pause von 4 h und ein Server-Neustart
  während Direct Play → keine 401, gleiche URL, gleiche Position (E2E)“, „`keys/rotate` mit `revokeLogins=false` während
  Direct Play → `decide` mit `sessionId`, gleiche `SessionId`“, „Admin beendet fremde Session → Player-Meldung“, „zwei
  Devices → zwei PlayEvents“, „Spurwechsel → kein zweites PlayEvent“ und der Durchlauf „Scan → Match → Decide →
  HLS-Segment“.
- **Vorschlag:** Serverseitige Teile mit Fake-Uhr in `m3-sessions` (5 h, 4 h Pause, Neustart via `AuthHost.StopAsync`/
  `StartAgainAsync` → dieselbe `/files`-URL 206), Client-Teile ausdrücklich in `m3-player-web`, PlayEvents in
  `m3-progress`, „Scan → … → HLS“ in den Nachzug. Je Zeile ein Satz in den Plänen.

### M-8: Der Generation-Schritt läuft auch im CLI
- **Wo:** `StreamingModule.cs` Z. 38–42; `src/Snugshelf.Server/Cli/KeysCommand.cs` Z. 58; `.claude/plans/m3-sessions.md`
  Z. 27.
- **Vorschlag:** In den Plan: „Der Schritt hängt nur von Data ab (kein `ISessionRegistry`, kein Host-Dienst), nutzt
  `PlaybackSessionCleanup.RevokeOpenAsync` (meldet schon an `db.SessionEndings`); Test über
  `Cli_rotation_runs_the_steps_in_the_database_part` mit dem echten Schritt“.

### M-9: `smoke:image` prüft NVENC auch für arm64, dort fehlt es vermutlich
- **Wo:** `.claude/plans/m3-transcode.md` Z. 30 („NVENC-Encoder vorhanden … amd64 und arm64“).
- **Befund:** Nicht belegt. Eine kurze Suche fand keinen Beleg, dass der arm64-Build von jellyfin-ffmpeg `h264_nvenc`
  enthält, ein vergleichbares arm64-Image hat ihn nicht.
- **Vorschlag:** Vor dem Festschreiben `ffmpeg -hide_banner -encoders | grep nvenc` im arm64-Image prüfen. Die NVENC-Prüfung
  vermutlich nur für amd64, für arm64 nur Software-Encoder, Overlay, Tonemap (`tonemapx` bzw. `zscale`) und den HLS-Muxer.

## Niedrig

### N-1: Verwaiste `/transcode`-Ordner löscht der Start schon
- **Wo:** `.claude/plans/m3-transcode.md` Z. 26; `src/Snugshelf.Server/Startup/StartupSequence.cs` Z. 134–135,
  `TranscodeCleanup.cs` (nur Ordner mit GUID-Namen).
- **Vorschlag:** Den Satz streichen, dafür: „Ordner heißen genau `{sessionId:D}`, sonst räumt Schritt 3 sie nicht auf.“

### N-2: Roadmap-Zeilen und Frontmatter
- **Wo:** Frontmatter `roadmap` der drei Pläne; ROADMAP M3 Z. 222–227.
- **Befund:** „NVENC-Unterstützung + Software-Fallback“ steht in keinem `roadmap`-Feld, sie gehört allein `m3-transcode`.
  „Fortschritt …, Admin ‚Aktivität‘“ bleibt für Welle 2, auch wenn `GET /activity` in `m3-sessions` fertig wird.
- **Vorschlag:** `m3-transcode` `--roadmap` um die NVENC-Zeile ergänzen (`plan-cli.js set m3-transcode roadmap …`).

### N-3: Doku zu `deviceProfile.ts` gehört nach `web/src/player/CLAUDE.md`
- **Wo:** `.claude/plans/m3-direct.md` Z. 11 und Z. 42 (nur `web/CLAUDE.md` in `shared`).
- **Vorschlag:** `web/src/player/CLAUDE.md` in `shared` von `m3-direct` aufnehmen.

### N-4: `/activity` zeigt heute aktive und ruhende Sessions
- **Wo:** `ActivityEndpoints.cs` Z. 14–17 („Open playback sessions (active and dormant)“); D30 (ruhende zählen nicht für
  „Aktivität“); `.claude/plans/m3-sessions.md` Z. 29 („nur aktive“).
- **Vorschlag:** Beim Umsetzen auch die Summary in OpenAPI angleichen, Test „ruhende Session fehlt in `/activity`“.

### N-5: „Request-Log ohne `st`“ auch für `/stream` und FFmpeg-Ausgaben prüfen
- **Wo:** `.claude/plans/m3-transcode.md` Z. 39; `src/Snugshelf.Server/CLAUDE.md` (`MaskingEnricher` maskiert das
  `/stream/`-Segment).
- **Vorschlag:** Test in `m3-transcode`: ein Playlist- und ein Segment-Abruf, dann `CapturingSink` ohne Token. FFmpeg-stderr
  nur mit Session-ID loggen, nie die Kommandozeile mit URLs.

### N-6: Der Abspielpunkt für die Drossel ist vorhanden, kein Blocker
- **Wo:** `.claude/plans/m3-transcode.md` Z. 23; `IActiveSessions.Find` (`PlaybackContracts.cs` Z. 110) mit
  `ActiveSession.PositionTicks` (Progress alle 10 s, `PlaybackModels.cs` Z. 181); die Segment-Abrufe sieht `StreamEndpoints`
  (eigene `touches`).
- **Vorschlag:** Im Plan festhalten: „Abspielpunkt = höchste angefragte Segmentnummer, abgeglichen mit
  `IActiveSessions.Find(id).PositionTicks`; bei Pause (`PausedSince`) keine neuen Segmente über `SegmentsAhead`.“

### N-7: Abschnitte in `src/Snugshelf.Streaming/CLAUDE.md` vorab anlegen
- **Wo:** Gemeinsame Regel „Doku“ in allen drei Plänen.
- **Vorschlag:** Welle 0b legt die drei Überschriften („Sessions (m3-sessions)“, „Direct Play und Entscheidung
  (m3-direct)“, „Transcode (m3-transcode)“) mit Abstand an, damit die Änderungen in getrennten Hunks landen.

## Prüfumfang

- **Gelesen:** die drei Pläne; ROADMAP „Paralleles Arbeiten“ und „M3“; `src/Snugshelf.Streaming/CLAUDE.md`,
  `src/Snugshelf.Server/CLAUDE.md`, `web/CLAUDE.md`, `web/src/player/CLAUDE.md`, `src/Snugshelf.Scanning/CLAUDE.md`;
  PLAYBACK vollständig; ARCHITECTURE §6, §7, §9 (Einstellungen, Shutdown, Startreihenfolge), §10; OPEN_QUESTIONS D30, D32,
  D35, D39, D80, D81; Review `2026-11-22-m3-welle0` (Treffer zu M-6, M-8, H-2, H-7). Code:
  `Core/Playback/*`, `Core/Entities/Media.cs`, `Core/Entities/User.cs`, `Core/Events/DomainEvents.cs`/`IEventBus.cs`,
  `Core/Notices/IAdminNotices.cs`, `Core/Configuration/SnugshelfSettings.cs`, `Data/Playback/PlaybackSessionStore.cs`,
  `Data/Lifecycle/IStartupStep.cs`/`IGenerationRaisedStep.cs`, `Streaming/*` (alle Dateien), `Server/Playback/*`,
  `Server/Api/{Stream,MediaFile,Session,Activity,Transcoding}Endpoints.cs`, `Server/Startup/IShutdownStep.cs`,
  `Server/Users/UserAdminService.cs` (Ausschnitt), `Scanning/Probing/IMediaProbe.cs`, `ArchitectureTests/Layering.cs`,
  `PlaybackFlowTests.cs` (Helfer und Testliste), `web/playwright.config.ts` (Projekte), Projektdateien der Tests.
- **Nicht gelesen:** `PlaybackEndpoints.cs`, `ProgressEndpoints.cs`, `MediaUrlSigner`, die WebUI-Seiten außer der Dateiliste.
  Die Befunde hängen nicht davon ab.
- **Websuche:** eine Abfrage zu NVENC im arm64-Build von jellyfin-ffmpeg (M-9), ohne eindeutigen Beleg.
- **Sicherheit der Aussagen:** hoch für B-1, B-2, B-3, B-6, B-7, B-9, H-1, H-4 (am Code belegt); mittel für H-5 (fachliche
  Annahme zu FFmpeg beim Kopieren, nicht im Repo gemessen) und M-9; B-2: bitte beim Umsetzen prüfen, ob
  `Microsoft.Extensions.Hosting.Abstractions` transitiv in `Snugshelf.Streaming` ankommt.
