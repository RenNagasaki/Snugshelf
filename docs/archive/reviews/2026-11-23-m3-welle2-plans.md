# Review M3 Welle 2: Pläne `m3-progress`, `m3-player-web` (2026-11-23)

**Geprüft:** `.claude/plans/m3-progress.md`, `.claude/plans/m3-player-web.md` (samt der vorgeschlagenen Welle 0d) gegen
`docs/ROADMAP.md` („Paralleles Arbeiten (Wellen)“, „M3: Wiedergabe“), `src/Snugshelf.Streaming/CLAUDE.md` mit den Unterdateien
`Sessions/`, `Decision/`, `Transcoding/`, `web/CLAUDE.md`, `web/src/player/CLAUDE.md`, `src/Snugshelf.Metadata/CLAUDE.md` (Home),
`docs/features/PLAYBACK.md`, `docs/features/DATA_MODEL.md` (PlayEvent, UserItemState, PlayCount), `docs/ARCHITECTURE.md` §7
(Ablauf nach einem Abspielfehler, D35), `docs/OPEN_QUESTIONS.md` D80 bis D83 und den Code auf `main` (`d1588b0`).

**Ziel:** Sind die beiden Pläne parallel ohne Konflikt umsetzbar? Blocker (B) = muss vor dem `claim` seriell auf `main`
gelöst werden (Welle 0d). H = hoch, M = mittel, N = niedrig. Je Befund steht dabei, ob er in die **Welle 0d** oder in einen
**Plan** gehört.

## Kurzfassung

- **Urteil: noch nicht bereit (not-ready).** Die `touches` beider Pläne überschneiden sich nicht, die Aufteilung trägt. Die
  vorgeschlagene Welle 0d ist aber unvollständig: Der Vertrag des Events `progress` passt nicht zum Plan (B-1), dem Player
  fehlen die Spuren für den Spurwechsel (B-2), die Wahl des Schreibwegs hängt an einer Datei der Welle 0 (B-3), und der
  gemeinsame Testhelfer kennt keine Serien (B-4).
- **Zählung:** 4 Blocker, 6 Hoch, 9 Mittel, 7 Niedrig.
- **Antworten auf die Fragen:**
  1. **`touches`:** disjunkt. `m3-progress` nennt mit `src/Snugshelf.Data/Items/UserStates.cs` die falsche Datei, das
     beschriebene Verhalten gibt es außerdem schon (H-2). `m3-player-web` fehlen ein E2E-Medienordner für eine Serie und
     `web/e2e/browse.spec.ts`. Zudem fängt das Muster `adminSpec` die neue Datei `playback-admin.spec.ts` ein (H-5). DI,
     Endpunkt-Verdrahtung und OpenAPI sind über 0d abgedeckt. `SnugshelfHost.cs` braucht nach 0d keiner der Pläne.
  2. **Welle 0d:** unvollständig. Dazu kommen B-1 (Event `progress` bzw. `item-state` beim Gesehen), B-2 (Spuren und gewählte
     Spuren in `DecideResponse`), B-3 (Schreibweg festlegen, ggf. ein Teilnehmer am Schreibpuffer), B-4 (`AddShowAsync`,
     SessionKit-Helfer in den Harness), H-6 (Vertrag von `/users/me/history` vollständig samt Fehlercodes und Texten),
     empfohlen H-1 (`PlaybackProgress.MediaVersionId`) und M-3 (`ActivityView` mit Serie/Staffel/Folge). **Die Nutzlast
     von `progress` reicht nicht:** Sie enthält kein `watched`, und Staffel und Serie, deren `unwatchedCount` sich ändert,
     fehlen. **`/activity`** reicht für die Liste. Folgen zeigen nur ihren eigenen Titel, und Positionen sind nicht live
     (M-3). **Für das Serien-Panel** reichen Slot `panels` (Props `{ item: ItemDetail }`, `kind`) und
     `GET/PUT /items/{id}/playback-prefs` samt `GET /playback/languages`. Neu braucht es nur den E2E-Medienordner (H-5).
  3. **Gesehen-Schwelle:** Der Unique-Index trägt. Offen sind die Erkennung der Verletzung ohne Raw SQL und ohne
     Provider-Typen, der Zustand der Postgres-Transaktion danach, „Überschreiten“ gegenüber „erste Meldung ≥ Schwelle“,
     `WatchedChangedAt`, eine unbekannte Laufzeit und Konflikte am Concurrency Token mit `m2-state` (H-1, H-2). Bei der
     Schreiblast unter SQLite selbst sehe ich kein Risiko (eine Transaktion je Session und 10 s). Riskant ist die Wartezeit
     im Request (M-9) und der Puffer-Weg (B-3).
  4. **Widersprüche:** Der Ablauf D35 im Plan weicht von ARCHITECTURE §7 ab (H-4). `progress` mit `watched` steht gegen
     `ProgressClientEvent` (B-1). PLAYBACK sagt „setzt nur `LastPlayedAt`“, der Plan „`LastResumedAt` und über den Rebuilder
     `LastPlayedAt`“. Das meint dasselbe, nur ist der PLAYBACK-Satz ungenau (N-4).
  5. **Prüfbarkeit:** Der Benchmark B1 als Fertig-Kriterium von `m3-progress` ist nicht umsetzbar (H-3). Die E2E des Players
     ohne echte Medien gehen, wenn sie über den HLS-Weg laufen (`fetch`/XHR über `page.route`). Ob Playwright die
     Medien-Requests eines `<video src>` abfängt, ist nicht belegt (M-6).
- **Die drei wichtigsten Befunde:**
  - B-2: Der Spurwechsel hat keine Datenquelle. `MediaVersionView` kennt keine Spuren, und `DecideResponse` sagt nicht,
    welche Audio- oder Untertitelspur gewählt bzw. eingebrannt ist.
  - B-1: Das Event `progress` trägt kein `watched`. Nach dem Gesehen fehlen dem Cache Staffel und Serie
    (`unwatchedCount`), und ein Home-Invalidieren je 10-s-Event erzeugt Last.
  - H-4: Der Plan behandelt `Timeout`/404 und `Revoked` anders als ARCHITECTURE §7. Die Stufe „`decide` mit `sessionId`
    für frische URLs“ und der Backoff fehlen.

## Blocker

### B-1: Event `progress` hat kein `watched`, und Staffel/Serie erfahren vom Gesehen nichts
- **Wo:** `.claude/plans/m3-progress.md` Z. 25 („Client-Event `progress` … `itemId`, `positionTicks`, `watched`“);
  `src/Snugshelf.Core/Events/PlaybackEvents.cs` Z. 21–26 (`ProgressClientEvent(UserId, SessionId, ItemId, PositionTicks,
  Paused)`, Nutzlast `sessionId, itemId, positionTicks, paused`); `web/src/ui/items.ts` Z. 146–154 (`item-state` verwirft
  Abfragen mit den IDs); `src/Snugshelf.Data/Items/UserItemStateService.cs` Z. 151–152 und Z. 50–51 (beim Gesehen meldet
  M2 auch Staffel und Serie, deren `UnwatchedCount` sich ändert); ROADMAP „Paralleles Arbeiten“ Z. 11 (Client-Event-Typen
  samt Nutzlast sind Welle 0). Gemeinsame Regel der Pläne: „Client-Events und `EventVisibility` bleiben“.
- **Befund:** Der Plan verspricht ein Feld, das der Vertrag nicht hat. Ändert `m3-progress` `PlaybackEvents.cs`, verstößt es
  gegen die eigene Regel. Selbst mit `watched` hilft das Event nur dem Item selbst. Staffel- und Serienkarten (Marke
  „gesehen“, `unwatchedCount`) bleiben im Cache alt. Und ein Event, das je 10-s-Meldung Home invalidiert, lässt jede offene
  Startseite des Users alle 10 s `GET /home` laden (M-2).
- **Vorschlag (Welle 0d):**
  - `ProgressClientEvent` + `bool Watched` (Nutzlast `watched`), Kommentar „gesendet von `m3-progress` nach dem Speichern“.
  - Satz in den Vertrag (`IPlaybackProgressSink`) und in PLAYBACK „Fortschritt“: „Beim Gesehen-Übergang sendet der Sink
    zusätzlich `ItemStateChangedEvent(userId, [item, staffel, serie])` (Event `item-state`, wie `m2-state`). `progress` pflegt
    nur die Position.“
  - Im Plan `m3-progress` (Z. 25): „`items.ts`: `progress` setzt `userState.positionTicks`/`watched` per `setQueriesData`
    (wie `applyUserState`, ohne Netz). Home wird nur invalidiert, wenn eine Karte die Schwelle `ResumeMinSeconds` kreuzt oder
    `watched` sich ändert. Das Gesehen selbst kommt über `item-state`.“
  - Bezug zu M-2.

### B-2: Der Spurwechsel im Player hat keine Datenquelle
- **Wo:** `.claude/plans/m3-player-web.md` Z. 24 („Audio- und Untertitelspuren der Version (aus der Item-Detail-API)“);
  `src/Snugshelf.Metadata/Items/ItemService.cs` Z. 25 (`MediaVersionView(Id, Name, Width, Height, VideoRange)`, keine
  Spuren); `src/Snugshelf.Core/Playback/PlaybackApi.cs` Z. 29–38 (`DecideResponse` nur mit `Subtitles` = Text-Untertitel als
  WebVTT, ohne gewählte Spuren und ohne Audio); `src/Snugshelf.Streaming/Decision/CLAUDE.md` Z. 9 („nur Spuren der
  abgespielten Datei (erste nach Pfad)“, Burn bei Bild-Untertiteln).
- **Befund:** Der Player kann weder ein Audio-Menü anbieten noch anzeigen, welche Spur der Server gewählt hat (Präferenz,
  Serie, Default). Bild-Untertitel (PGS), die nur per Einbrennen gehen, stehen nirgends in der Auswahl. Die Spuren gehören
  außerdem zur **abgespielten Datei**, nicht zur Version. Eine Liste aus der Item-API wäre bei mehrteiligen Versionen falsch.
  Beide DTOs sind Code der Welle 0 bzw. von M2 und liegen in keinen `touches`.
- **Vorschlag (Welle 0d):** `DecideResponse` ergänzen um
  `IReadOnlyList<TrackOption> AudioTracks`, `IReadOnlyList<TrackOption> SubtitleTracks` (alle der abgespielten Datei, auch
  Bild-Formate), `Guid? AudioStreamId`, `Guid? SubtitleStreamId`, `bool SubtitleBurned` mit
  `TrackOption(Guid StreamId, string? Language /* BCP 47 */, string Codec, int? Channels, bool Forced, bool Default, bool Image)`.
  `DecideFlow` füllt sie aus der Version und der Entscheidung. OpenAPI und `schema.gen.ts` neu erzeugen, Test in
  `PlaybackContractTests`. Satz in PLAYBACK „Spurwahl“: „Die Auswahl im Player kommt aus `decide`, nicht aus der Item-API.“
  `MediaVersionView` bleibt unverändert. Plantext `m3-player-web` Z. 24 entsprechend ändern.

### B-3: Der Schreibweg der Position ist offen, und die Puffer-Variante braucht eine Datei der Welle 0
- **Wo:** `.claude/plans/m3-progress.md` Z. 24 („Entweder je Meldung oder über einen Puffer je (User, Item) im Takt von
  `progress-flush`, je nachdem, was Benchmark B1 (SQLite) trägt“); `src/Snugshelf.Server/Playback/PlaybackWriteBuffer.cs`
  (Timer `progress-flush`, Shutdown 20, Host); `src/Snugshelf.Server/Timers/TimerScheduler.cs` Z. 10 (`IScheduledTimer` liegt
  im Host, `Snugshelf.Streaming` kann ihn nicht registrieren); `src/Snugshelf.Data/Lifecycle/IShutdownStep.cs`.
- **Befund:** Der Puffer „im Takt von `progress-flush`“ ist aus `Streaming/Progress/` nicht erreichbar. Es gäbe nur einen
  eigenen `BackgroundService` mit eigenem Takt und eigenem Shutdown-Schritt 20 (Reihenfolge zum Host-Puffer undefiniert) oder
  eine Änderung an `PlaybackWriteBuffer.cs`. Die Wahl soll erst nach einer Messung fallen (H-3), also im Plan. Damit steht vor
  dem `claim` nicht fest, ob der Plan eine Welle-0-Datei braucht.
- **Vorschlag (Welle 0d), eins von beiden festlegen:**
  (a) **Direkt je Meldung** (Empfehlung): eine kurze Transaktion je Progress (10 s je Session; B1 belegt p95 2 bis 3 ms für
  10 Schreiber je Sekunde unter SQLite, DEPLOYMENT „Benchmarks“ Z. 164), kein Puffer, keine Host-Änderung. Satz in den
  Plan: „Ein Puffer ist Nachzug, falls die Nachmessung (ROADMAP M3 Nachzug) ihn verlangt.“
  (b) **Puffer über den bestehenden Schreibpuffer:** Vertrag `IPlaybackFlushParticipant` (Core/Playback,
  `Task FlushAsync(SnugshelfDbContext db, CancellationToken ct)`), den `PlaybackWriteBuffer.FlushAsync` in derselben
  Transaktion nach den Session-Zeilen aufruft (Timer und Shutdown 20). Welle 0d registriert keinen, `m3-progress` einen.
  Mit beiden Varianten verschwindet „je nachdem, was B1 trägt“ aus dem Plan.

### B-4: Der gemeinsame Testhelfer kennt keine Serien, und die geplanten Helfer gibt es schon
- **Wo:** `.claude/plans/m3-progress.md` Z. 37 (Hubs: „Staffelwechsel, letzte Folge gesehen, Serie schon in
  Weiterschauen“) und Z. 54/58 (`PlaybackHarness` ergänzt nur 0d: `ProgressAsync`, `StopAsync`);
  `tests/Snugshelf.IntegrationTests/Playback/PlaybackHarness.cs` (nur `AddMovieAsync`, `AddGeneratedMovieAsync`, `NewMovie`);
  `tests/Snugshelf.IntegrationTests/Playback/Sessions/SessionKit.cs` Z. 16–36, 103 (`GetAsync`, `ProgressAsync`,
  `ProgressOkAsync`, `DecideAsync`, `NewDeviceAsync` gibt es dort schon); `Playback/Direct/DirectPlayTests.cs` Z. 340–347
  (privater Aufbau Serie → Staffel → Folge).
- **Befund:** Für Weiterschauen, Nächste Folge und die Historie braucht `m3-progress` Serien mit mehreren Staffeln und
  abspielbaren Folgen (Version, Datei, Laufzeit) sowie einen zweiten User mit eingeschränkter Sicht. Laut gemeinsamer Regel
  darf nur 0d den Harness erweitern. Ein dritter privater Serienaufbau und zweite `ProgressAsync`-Helfer neben `SessionKit`
  widersprechen der Regel gegen doppelten Code.
- **Vorschlag (Welle 0d):**
  - `PlaybackHarness.AddShowAsync(host, admin, seasons: [(nr, episodes)], runtime, ct)` → `PlaybackShow(ShowId,
    Seasons[], Episodes[(Id, Season, Number)])`, je Folge Version mit `Runtime` und Datei (Größe 1, wie `AddMovieAsync`),
    Staffel 0 optional.
  - `AddMovieAsync` setzt `MediaVersion.Runtime` (z. B. 100 min), sonst gibt es keine Schwelle (H-1).
  - `ProgressAsync`/`ProgressOkAsync`/`GetSessionAsync`/`StopAsync`/`NewDeviceAsync`/`AddUserAsync(libraryIds, maxAge)` aus
    `SessionKit` in den Harness verschieben, `SessionKit` ruft sie auf (nur verschieben, Tests von `m3-sessions` bleiben grün).

## Hoch

### H-1: Gesehen-Schwelle: Übergang, Indexverletzung, `WatchedChangedAt`, Laufzeit
- **Wo:** `.claude/plans/m3-progress.md` Z. 21–23; DATA_MODEL Z. 201 („Fortschritt von < Schwelle auf ≥ Schwelle …
  Wer ab 92 % fortsetzt, überschreitet die Schwelle nicht erneut“), Z. 212 (Lösch-Regeln: `watched` nur, wenn
  `WatchedChangedAt > ReactivatedAt`); `src/Snugshelf.Core/Playback/PlaybackModels.cs` Z. 285 (`PlaybackProgress` ohne
  `MediaVersionId` und ohne vorige Position); `Server/Api/ProgressEndpoints.cs` Z. 39–47 (Sinks nach dem Register, mit dem
  Request-Token); `Server/Api/SessionEndpoints.cs` Z. 48–57 (beim Stopp ist die Session danach nicht mehr im Register);
  `tests/Snugshelf.ArchitectureTests` (`RawSqlScanner`: kein `ON CONFLICT` in `Snugshelf.Streaming`); kein Helfer
  `IsUniqueViolation` im Code.
- **Befund und Vorschläge (Plan `m3-progress`, ein Punkt für 0d):**
  1. **Übergang festlegen.** Der Sink sieht nur die neue Position, das Register ist schon fortgeschrieben. Vorschlag für den
     Plan: „Ein Event entsteht bei der ersten Meldung einer Session mit Position ≥ Schwelle, für die noch kein Event existiert,
     **außer** die Session begann schon ≥ Schwelle (Startposition = `UserItemState.PositionTicks` bei der ersten Meldung, die
     der Sink je Session sieht).“ Scheitert das Schreiben (Abbruch, Sperre), holt die nächste Meldung das Event nach. Ein
     strenger Vergleich „vorige < Schwelle“ verlöre es.
  2. **Indexverletzung ohne Provider-Typen:** Den Insert in einem eigenen `SaveChanges` ohne äußere Transaktion schreiben (unter
     Postgres ist eine Transaktion nach 23505 abgebrochen). Bei `DbUpdateException` mit frischem Kontext
     `AnyAsync(e => e.PlaybackSessionId == id)` prüfen: `true` → schon erzeugt, sonst weiterwerfen (FK-Fehler nicht
     schlucken). Kein `ON CONFLICT` (Raw SQL nur in den Providern).
  3. **`Watched` wie `m2-state`:** `Watched = true`, `WatchedChangedAt = now`, `PositionTicks = 0`, dann `RebuildAsync`, ein
     `SaveChanges`. `WatchedChangedAt` fehlt im Plan, und ohne das Feld sehen die Lösch-Regeln (M4) das Gesehen nach einer
     Reaktivierung nicht.
  4. **Laufzeit:** Für die Schwelle die Laufzeit der **abgespielten Version** zuerst (`MediaVersion.Runtime`), sonst
     `Item.Runtime`. Der Plan hat es umgekehrt. Eine TMDB-Laufzeit von 120 min ließe einen 180-min-Director's-Cut bei 60 % als
     gesehen gelten. Ist keine bekannt, entsteht kein Event, die Position wird gespeichert (Test). Für 0d empfohlen:
     `PlaybackProgress.MediaVersionId` (füllt `ProgressEndpoints`/`SessionEndpoints` aus `registry.Find` vor dem Aufruf), sonst
     muss der Sink beim Stopp die DB-Zeile der Session lesen. Die gleiche Regel braucht `ItemCard.RuntimeSeconds` nicht: dort
     gibt es keine Session.
  5. **Abbruch:** Gesehen-Event, `Watched` und Rebuild mit `CancellationToken.None` (bzw. kurzem eigenen Timeout) schreiben,
     damit ein `pagehide`-Request, den der Client abbricht, das Event nicht halb schreibt.
  6. **Tests ergänzen:** Spurwechsel (`decide` mit `sessionId`) nach dem Event → kein zweites Event (§10); Laufzeit unbekannt →
     kein Event; Fortsetzen ab ≥ Schwelle → kein Event; Stopp nach Admin-`DELETE` → Position des fremden Users gespeichert.

### H-2: `m3-progress` nennt die falsche Datei, und „manuell gesehen setzt Position 0“ gibt es schon
- **Wo:** `.claude/plans/m3-progress.md` Z. 10 (`touches`: `src/Snugshelf.Data/Items/UserStates.cs`) und Z. 28;
  `src/Snugshelf.Data/Items/UserStates.cs` (nur DTOs und Lesen); `src/Snugshelf.Data/Items/UserItemStateService.cs` Z. 100–106
  (`row.PositionTicks = 0` beim Gesehen, Ungesehen lässt die Position) und Z. 38–49 (eine Wiederholung bei `DbUpdateException`);
  `UserItemState : IVersioned` (`Version` als Concurrency Token).
- **Befund:** Der Punkt „Manuell gesehen“ ist schon umgesetzt, und der Schreiber ist `UserItemStateService.cs`, nicht
  `UserStates.cs`. Neu ist eine echte Konkurrenz: Der Sink schreibt dieselbe Zeile alle 10 s. Ein Klick auf „gesehen“ während
  des Abspanns kollidiert am `Version`-Token, auf beiden Seiten.
- **Vorschlag (Plan):** Z. 28 streichen, `UserStates.cs` aus `touches` nehmen. In den Plan: „Der Sink wiederholt bei
  `DbUpdateConcurrencyException`/`DbUpdateException` einmal mit frischem Kontext (wie `UserItemStateService`).“ Test: `PUT
  /items/{id}/state watched=true` zwischen zwei Progress-Meldungen → beide erfolgreich, `Watched` bleibt. Muss doch etwas an
  `m2-state` geändert werden, kommen `UserItemStateService.cs` und `tests/Snugshelf.IntegrationTests/ItemState/ItemStateTests.cs`
  in die `touches` (Regel „Tests mitzählen“).

### H-3: Fertig-Kriterium „Benchmark B1 mit der gewählten Schreibweise“ ist im Plan nicht erfüllbar
- **Wo:** `.claude/plans/m3-progress.md` Z. 24 und Z. 40; `tests/Snugshelf.IntegrationTests/Benchmarks/ScanWritersBenchmark.cs`
  (synthetische Ströme `Job.Progress`, `User.LastActivityAt`, `Device.LastSeenAt`, nicht der Progress-Weg); DEPLOYMENT Z. 139
  („B1 gut 40 min“) und Z. 154 („der echte Fortschrittspuffer kommt mit M3 (Nachmessung ROADMAP M3)“); ROADMAP Z. 221
  (Nachzug: „SQLite-Benchmark aus M1 … mit dem echten Fortschrittspuffer nachmessen“).
- **Befund:** B1 misst den Weg des Plans nicht, die Datei steht in keinen `touches`, und die Nachmessung ist schon dem
  Nachzug zugeordnet.
- **Vorschlag (Plan):** Kriterium ersetzen durch „Integrationstest unter SQLite: 10 Sessions melden je 10 s über 2 min
  (Fake-Uhr) parallel zu einem `scan`, kein `SQLITE_BUSY`, p95 im Log“. Den Satz „je nachdem, was B1 trägt“ streichen (B-3),
  B1 bleibt im Nachzug.

### H-4: Ablauf nach einem Abspielfehler weicht von ARCHITECTURE §7 ab
- **Wo:** `.claude/plans/m3-player-web.md` Z. 23 („`active` → gleiche URL ab letzter Position …; `Revoked`/`Timeout`/`Stopped`
  → passende Meldung“); ARCHITECTURE Z. 185 (Ablauf D35).
- **Befund:** §7 verlangt:
  (a) bei `active`/nicht blockiert **einmal** dieselbe URL, scheitert das, `decide` mit `sessionId` (frische URLs, z. B. nach
  `keys/rotate` ohne Widerruf), erst danach Backoff bis 60 s;
  (b) schlägt `GET /sessions/{id}` selbst fehl → Backoff;
  (c) `Timeout` oder 404 → `decide` mit der letzten Position (automatisch, keine Meldung);
  (d) `Revoked` → Anmeldung;
  (e) `transcode_space` → erneut erst nach Aktion des Users;
  (f) ergänzend das SSE-Event `session` (beendet mit `endReason`), das die Meldung oft vor dem Fehler zeigt.
  Der Plan nennt (a) nur halb, (c) und (d) falsch, (b) und (f) gar nicht. Ein `dormant` ohne `blockedBy` (Pause über
  `PausedActiveMinutes`) fehlt ebenfalls (N-7).
- **Vorschlag (Plan):** Z. 23 an §7 angleichen, als Zustandsautomat in `web/src/player/` mit Vitest je Zweig (a)–(f). Fertig-
  Kriterium Z. 34 um „`Timeout` → `decide` mit Position“, „zweiter Fehler → `decide` mit `sessionId`“, „Backoff bis 60 s“,
  „SSE `session` beendet → Meldung ohne Fehler“ ergänzen.

### H-5: E2E-Projekte, Medienordner für die Serie und `browse.spec.ts`
- **Wo:** `.claude/plans/m3-player-web.md` Z. 10 und Z. 35; `web/playwright.config.ts` Z. 54–59 (`adminSpec =
  /admin\.spec\.ts$/` trifft auch `playback-admin.spec.ts`; `player.spec.ts` passt auf kein Muster und liefe in `prefix`/`lan`
  neben `onboarding.spec.ts`, also vor der Ersteinrichtung); `web/CLAUDE.md` Z. 25 und Z. 45 (Medien aus `e2e/fixtures/media/`,
  Bibliotheksordner überlappungsfrei, `browse.spec.ts` legt Bibliotheken auf `browse/{movies,shows}` an, Limit `auth`
  10/min je IP); `web/e2e/browse.spec.ts` Z. 105–107 (prüft „Play“ → Überschrift „Playing Beta Browse“ des Stubs).
- **Befund:**
  - `playback-admin.spec.ts` liefe in `<lauf>-admin` **parallel** zu `admin.spec.ts` (`workers: 2`). Den User `bob`, an dem
    die Limits gespeichert werden, gibt es dann womöglich noch nicht, und beide Dateien teilen sich das Limit `auth`.
  - Das Serien-Panel braucht eine Serie. In `<lauf>-items` gibt es nur „Movies“, und `browse/shows` ist an `browse.spec.ts`
    vergeben. Ein zweites Anlegen desselben Ordners scheitert an der Überlappungsprüfung.
  - Der echte Player ändert die Seite, die `browse.spec.ts` prüft (nicht in `touches`).
- **Vorschlag (Plan):** In `touches` aufnehmen: `web/e2e/fixtures/media/player/` (eigene Serie, leere `.mkv`, z. B.
  `Show/Season 01/Show - S01E01.mkv`), `web/e2e/browse.spec.ts` (nur falls die Überschrift sich ändert). In
  `playwright.config.ts` ein eigenes Muster `playbackSpec = /(player|playback-admin)\.spec\.ts$/`, von `adminSpec` ausgenommen
  (`/(^|\/)admin\.spec\.ts$/`), Projekte `<lauf>-playback` mit `dependencies: ['<lauf>-browse']` (zuletzt, eigene Bibliothek,
  eine Anmeldung je Datei mit `submitPastRateLimit`). Die Überschrift `player.title` bleibt, `browse.spec.ts` beendet die
  Session nicht. Die CI kopiert den neuen Ordner mit `…/.` schon mit.

### H-6: Vertrag von `GET /users/me/history` vollständig in 0d
- **Wo:** `.claude/plans/m3-progress.md` Z. 27 und Z. 54 („501-Stub samt DTOs“); ROADMAP Z. 11 („Texte für die eigenen
  Fehlercodes schreibt Welle 0 selbst“); `UserItemStateService.cs` Z. 96–97 (eine Serie als gesehen markieren = bis 5.000
  `Manual`-Events mit demselben `PlayedAt`).
- **Befund:** Der Stub legt nur die Antwort fest. Offen sind die Query-Parameter (`cursor`, `limit` mit Grenzen), das Format des
  Cursors, der Fehlercode bei kaputtem Cursor samt Text und die Frage, ob `Manual`-Events mitzählen. Mit ihnen flutet ein
  „Serie gesehen“ die Historie. Filtert der Endpunkt nicht sichtbare Items erst nach dem Laden, liefert er kurze oder leere
  Seiten mit `nextCursor`.
- **Vorschlag (Welle 0d):** DTO `HistoryPage(IReadOnlyList<HistoryEntry> Items, string? NextCursor)`, `HistoryEntry(Guid
  EventId, DateTimeOffset PlayedAt, PlayOrigin Origin, ItemCard Item)`; Parameter `cursor`, `limit` 1–100 (Standard 50),
  `origin` optional (Standard `session,import`, `manual` nur auf Wunsch); 400 `history.cursor_invalid` mit Text in einer
  Locale-Datei (z. B. `item.json` oder neuer Bereich, laut `web/CLAUDE.md` Z. 13 zuordnen). Satz für den Plan: „Sichtbarkeit
  per Join `PlayEvents` × `VisibleItemsFor(viewer)` in der Abfrage, nicht danach.“ Den Index `PlayEvent(UserId, PlayedAt)` aus
  der 0d-Migration in DATA_MODEL „Indexe für die heißen Pfade“ (Z. 214) nachtragen.

## Mittel

### M-1: Hubs: offene Fälle
- **Wo:** `.claude/plans/m3-progress.md` Z. 26; PLAYBACK Z. 66; DATA_MODEL Z. 206.
- **Vorschlag (Plan):** festlegen und testen:
  (a) Weiterschauen nur nach `LastPlayedAt` absteigend (enthält `LastResumedAt` schon, DATA_MODEL Z. 206), Index
  `UserItemState(UserId, LastPlayedAt)`;
  (b) ein gesehenes Item, das erneut angespielt wird (Position > 2 min, `Watched = true`), fällt nach dem Plan aus „Weiterschauen“
  heraus. Entscheiden (Plex zeigt es) und als Satz in PLAYBACK;
  (c) „Nächste Folge“: „zuletzt gesehen“ = Folge mit dem jüngsten Session- oder Manual-Event des Users je Serie. Bei Gleichstand
  (Staffel als gesehen markiert) die höchste (Staffel, Folge). Staffel 0 (Specials) überspringen, nur Folgen mit vorhandener
  Datei (`MissingSince == null`), Reihenfolge der Serien nach diesem Zeitpunkt absteigend;
  (d) Folgen ohne `IndexNumber`/`ParentIndexNumber` ans Ende, Gleichstand nach Id.

### M-2: `items.ts`: Event je 10 s darf keine Abfragen neu laden
- **Wo:** `.claude/plans/m3-progress.md` Z. 25 („invalidiert die Home-Hubs“); `web/src/ui/items.ts` Z. 83–87
  (`applyUserState` über `mapCards`), Z. 103–114.
- **Vorschlag (Plan, mit B-1):** `progress` → `setQueriesData` auf `positionTicks` (Karte, Detail, Hubs, Seiten), kein Netz.
  `invalidateQueries(itemKeys.home())` nur, wenn sich die Zugehörigkeit zu „Weiterschauen“ ändert, also beim ersten
  `positionTicks` ≥ `ResumeMinSeconds` (die Schwelle kommt nicht mit dem Event, also: Karte bisher mit `positionTicks == 0` und
  jetzt > 0). Vitest: zehn Events → höchstens ein Home-Invalidieren.

### M-3: Aktivität: Folgen ohne Serie, Positionen nicht live
- **Wo:** `.claude/plans/m3-player-web.md` Z. 26; `Server/Api/ActivityEndpoints.cs` Z. 49–50 (nur `Item.Title`);
  `PlaybackEvents.cs` Z. 10–15 (`session` ohne Position, `progress` nur für den eigenen User, EventVisibility Z. 38).
- **Befund:** Eine Folge erscheint als „Pilot“ ohne Serie und S/E. Die Position ändert sich nur, wenn ein `session`-Event die
  Liste neu lädt (Start, aktiv/ruhend, Ende).
- **Vorschlag:** Welle 0d (optional): `ActivityView` + `string? ShowTitle, int? SeasonNumber, int? EpisodeNumber`. Plan: „Liste
  zusätzlich alle 10 s neu laden, solange die Seite sichtbar ist (`refetchInterval`), oder Position als `Startzeit + verstrichene
  Zeit` anzeigen“, im Plan festhalten.

### M-4: Limits je User: „leer“ heißt in `PATCH` „unverändert“
- **Wo:** `.claude/plans/m3-player-web.md` Z. 27; `Server/Api/UserEndpoints.cs` Z. 18 („0 = unbegrenzt“) und Z. 181–194;
  `UserAdminService.cs` Z. 214 (`update.MaxStreams ?? user.MaxStreams`).
- **Vorschlag (Plan):** „Leeres Feld sendet `0` (unbegrenzt), nicht `null`. `maxRemoteBitrate` in Mbit/s eingeben, in bit/s
  senden.“ E2E: Limit setzen, leeren, neu laden → leer.

### M-5: Sicherheits- und Integrationsfälle aus §10 ohne Besitzer
- **Wo:** ARCHITECTURE §10; Review `2026-11-23-m3-welle1-plans` M-7 (Client-Teile an `m3-player-web`, PlayEvents an
  `m3-progress`).
- **Vorschlag:** In `m3-progress`: „zwei Devices → zwei PlayEvents“ (steht da), „Spurwechsel → kein zweites PlayEvent“ (fehlt,
  H-1 Punkt 6). In `m3-player-web`: „Admin beendet fremde Session → Player-Meldung“ (Vitest + E2E mit `Stopped`), „Neustart
  während Direct Play → gleiche URL, gleiche Position“ als Vitest des Automaten. Die 5-h-/4-h-Pause-E2E mit echten Medien
  ausdrücklich in den Nachzug schreiben.

### M-6: E2E ohne echte Medien: Abfangen von `<video src>` nicht belegt
- **Wo:** `.claude/plans/m3-player-web.md` Z. 35 („`page.route` für `decide`, Medien und `GET /sessions/{id}`“).
- **Befund:** hls.js lädt per XHR/`fetch`, das fängt `page.route` sicher ab. Ob Chromium bzw. Google Chrome (Lauf `lan`) die
  Range-Requests eines `<video src>` über `page.route` leitet, habe ich nicht belegt gefunden (Websuche ohne eindeutige Quelle).
- **Vorschlag (Plan):** Die E2E-Fälle 429 und `Replaced` über den HLS-Weg führen (`decide` gemockt mit `mode: remux`,
  `streamUrl` auf eine Route mit 429 bzw. 401). Den Direct-Play-Weg nur im Vitest. Als erste Aufgabe ein Probe-Test, ob
  `<video src>` abgefangen wird; das Ergebnis in `web/src/player/CLAUDE.md`.

### M-7: Manuell gesehen, dann Schwelle in derselben Wiedergabe → zwei Plays
- **Wo:** DATA_MODEL Z. 201–202; `UserItemStateService.cs` Z. 93–106.
- **Befund:** Wer bei 85 % „gesehen“ klickt und weiterschaut, bekommt ein `Manual`- und ein `Session`-Event, `PlayCount = 2`.
- **Vorschlag (Plan, Satz in DATA_MODEL):** entscheiden. Empfehlung: „Ein Session-Event entsteht nicht, wenn derselbe User für
  dasselbe Item seit Start der Session ein `Manual`-Event hat.“ Test.

### M-8: `stallSeconds` liegt in einer Seite eines anderen Bereichs
- **Wo:** `web/src/pages/auth.tsx` Z. 12 (Query `['system','info']` dort definiert); `web/CLAUDE.md` Z. 14 (gemeinsame Helfer
  in `src/ui/`).
- **Vorschlag (Welle 0d):** `useSystemInfo` wörtlich nach `web/src/ui/system.ts` verschieben, `pages/auth.tsx` importiert von
  dort. Sonst importiert der Player aus dem Bereich `auth` oder legt eine zweite Abfrage an.

### M-9: SQLite: Sink im Request wartet auf die Schreibsperre
- **Wo:** `ProgressEndpoints.cs` Z. 45–46 (Sinks im Request); D68 (SQLite wartet bis 30 s); `web/src/player/progress.ts`
  Z. 100–102 (Takt ohne Sperre gegen überlappende Meldungen).
- **Befund:** Hält ein anderer Schreiber die Sperre, hängt der Progress-Request, und der Takt stellt weitere Meldungen
  derselben Session dahinter.
- **Vorschlag (Plan):** Kurze Transaktion ohne Lesen davor unter der Sperre, Messung in H-3. Ein Schutz gegen Überlappung im
  Reporter wäre eine Änderung an `progress.ts`, die keiner der Pläne darf. Falls nötig, als Befund in den Nachzug.

## Niedrig

### N-1: Frontmatter `roadmap` von `m3-player-web`
- **Wo:** `.claude/plans/m3-player-web.md` Z. 14; gemeinsame Regel Z. 63 in `m3-progress.md`.
- **Vorschlag:** Die Zeilen „Untertitel (WebVTT, Einbrennen), Spurwahl-Präferenzen“ und „Fortschritt …, Admin ‚Aktivität‘“
  ergänzen (`plan-cli.js set m3-player-web roadmap …`), damit `done` an alle drei erinnert.

### N-2: Event-Typ `session` in der WebUI
- **Wo:** `web/src/events/eventHub.ts` Z. 7–12 (nicht in `touches`).
- **Vorschlag (Plan):** Konstante in `web/src/player/` anlegen (wie `ItemEventTypes` in `ui/items.ts`), `eventHub.ts` nicht
  ändern.

### N-3: hls.js in Vitest und im Bundle
- **Vorschlag (Plan):** hls.js über eine injizierbare Fabrik (Fake im Vitest, jsdom hat kein `MediaSource`) und per
  `import()` nur auf `/play/$id` laden.

### N-4: PLAYBACK Z. 67 „setzt nur `LastPlayedAt`“
- **Vorschlag (Plan, Doku-Zeile):** „setzt `LastResumedAt`, daraus `LastPlayedAt` über `IPlayCountRebuilder`“ (wie DATA_MODEL
  Z. 38 und der Plan).

### N-5: `PlayEvent.DurationTicks`
- **Vorschlag (Plan):** festlegen: Laufzeit der Version (H-1 Punkt 4) oder `null`.

### N-6: Doppelte Tests
- **Wo:** `.claude/plans/m3-progress.md` Z. 36 („Session per Aufbewahrung gelöscht → Event bleibt“, schon in
  `PlaybackDataTests`) und Z. 39 (Sichtbarkeit von `progress`, schon in `tests/Snugshelf.Server.Tests/EventHubTests.cs`
  Z. 269).
- **Vorschlag:** Im Plan nur prüfen, dass der Sink das Event über `IEventBus` sendet (wie `SessionLifecycleTests` Z. 193–194).

### N-7: `dormant` ohne `blockedBy`
- **Vorschlag (Plan, mit H-4):** wie `active` behandeln (Fortsetzen macht sie wieder aktiv, PLAYBACK Z. 63).

## Welle 0d: vollständige Liste (Vorschlag)

1. Wie im Plan: `ProgressModule.AddSnugshelfProgress()`, `HistoryEndpoints` (501), Migration Index `PlayEvent(UserId,
   PlayedAt)` beider Provider, Zeile in `src/Snugshelf.Streaming/CLAUDE.md`.
2. B-1: `ProgressClientEvent.Watched`, Satz zu `item-state` beim Gesehen.
3. B-2: Spuren und gewählte Spuren in `DecideResponse`, OpenAPI und `schema.gen.ts`.
4. B-3: Schreibweg festlegen (Empfehlung: direkt je Meldung), ggf. `IPlaybackFlushParticipant`.
5. B-4: `AddShowAsync`, Laufzeit in `AddMovieAsync`, SessionKit-Helfer in den Harness.
6. H-6: Parameter, DTOs, Fehlercode samt Texten von `/users/me/history`, Zeile in DATA_MODEL „Indexe“.
7. Empfohlen: `PlaybackProgress.MediaVersionId` (H-1), `ActivityView` mit Serie/S/E (M-3), `useSystemInfo` nach `ui/` (M-8).

## Prüfumfang

- **Gelesen:** beide Pläne; ROADMAP „Paralleles Arbeiten“ und „M3“; `src/Snugshelf.Streaming/CLAUDE.md`, `Sessions/`,
  `Decision/`, `Transcoding/CLAUDE.md`; `src/Snugshelf.Server/CLAUDE.md`, `Server/Api/CLAUDE.md`, `src/Snugshelf.Metadata/CLAUDE.md`,
  `web/CLAUDE.md`, `web/src/player/CLAUDE.md`; PLAYBACK Z. 44–128; DATA_MODEL (PlaybackSession, PlayEvent, UserItemState,
  D28/D31, Indexe); ARCHITECTURE Z. 185 (D35) und Z. 293; OPEN_QUESTIONS D80–D83; DEPLOYMENT „Benchmarks“ (Ausschnitt).
  Code: `Core/Playback/PlaybackContracts.cs`, `PlaybackApi.cs`, `PlaybackModels.cs` (Ausschnitt), `Core/Events/PlaybackEvents.cs`,
  `Core/Entities/History.cs`, `Media.cs`, `Item.cs` (Ausschnitt), `Server/Api/{Progress,Session,Activity,Home}Endpoints.cs`,
  `UserEndpoints.cs`/`PlaybackEndpoints.cs`/`EventVisibility.cs` (Treffer), `Data/Home/IHomeHub.cs`,
  `Data/History/PlayCountRebuilder.cs`, `Data/Items/UserStates.cs`, `UserItemStateService.cs`, `Configurations/HistoryConfigurations.cs`
  (Indexe), `Streaming/StreamingModule.cs`, `Metadata/Items/ItemService.cs` (Ausschnitt), `PlaybackHarness.cs`, `SessionKit.cs`
  (Signaturen); WebUI `pages/player.tsx`, `pages/activity.tsx`, `routes/player.tsx`, `item/slots.ts`, `ui/items.ts`,
  `player/progress.ts`, `events/eventHub.ts` (Kopf), `playwright.config.ts`, `e2e/helpers.ts` (Signaturen), E2E-Treffer zu
  „Play“.
- **Nicht gelesen:** `pages/users.tsx` und `pages/account.tsx` im Ganzen, `DecideFlow.cs`, `SessionRegistry.cs`,
  `PlaybackWriteBuffer.cs` im Ganzen, `e2e/serve.mjs`. Die Befunde hängen nicht davon ab, außer B-2 (welche Felder `DecideFlow`
  schon kennt, beim Umsetzen prüfen).
- **Websuche:** eine Abfrage zum Abfangen von Medien-Requests eines `<video>` über Playwright `page.route` (M-6), ohne
  eindeutige Quelle.
- **Sicherheit der Aussagen:** hoch für B-1, B-2, B-4, H-2, H-5, H-6, M-4 (am Code belegt); hoch für B-3 (Ort von
  `IScheduledTimer`), die Empfehlung (a) stützt sich auf B1-Werte synthetischer Schreiber; mittel für H-1 Punkt 2 (Verhalten
  von EF Core nach einer Unique-Verletzung, beim Umsetzen prüfen) und M-6.
