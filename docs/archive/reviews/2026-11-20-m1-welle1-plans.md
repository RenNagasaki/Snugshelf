# Plan Review — 2026-11-20 (M1 Welle 1, vier parallele Pläne)

**Reviewed documents:**
- `.claude/plans/m1-scan.md` (48 Zeilen)
- `.claude/plans/m1-metadata.md` (50 Zeilen)
- `.claude/plans/m1-backup.md` (44 Zeilen)
- `.claude/plans/m1-arr.md` (44 Zeilen)
- `.claude/plans/INDEX.md`
- Bezugsdokumente: `CLAUDE.md` (Abschnitt „M1 Welle 0“), `docs/OPEN_QUESTIONS.md` (D12, D20, D48, D52 bis D62), `docs/ROADMAP.md` (M1), `docs/ARCHITECTURE.md` §5, §7, §9, §10, §11, §12, `docs/features/DATA_MODEL.md` (Item, Job, Purger, Altersfreigabe), `docs/features/DATABASE.md` (Backup)
- Welle-0-Code (Arbeitsbaum, nicht committet): `Core/Jobs/JobContracts.cs`, `Core/Data/JobLockKeys.cs`, `Core/Items/ItemPurge.cs`, `Core/Libraries/ILibraryTypeHandler.cs`, `Core/Paths/PathMapping.cs`, `Core/Integrations/IArrDateAdded.cs`, `Core/Events/DomainEvents.cs`, `Data/Items/IItemPurgeParticipant.cs`, `Server/Jobs/JobScheduler.cs`, `Server/Jobs/JobStartup.cs`, `Server/Libraries/LibraryService.cs`, `Server/Startup/StartupSequence.cs`, `Server/Timers/TimerScheduler.cs`, `Server/Http/RateLimiting.cs`, alle Andock-Stubs (`*Module.cs`, `BackupServices.cs`, `LibraryScanEndpoints.cs`, `LibraryDeleteEndpoints.cs`, `ItemEndpoints.cs`, `ArrEndpoints.cs`), `Core/Entities/{Item,Library,ArrInstance}.cs`, `Core/Configuration/SnugshelfSettings.cs`, `Data/Configurations/LibraryConfigurations.cs`, `tests/Snugshelf.ArchitectureTests/Layering.cs`, `.gitlab-ci.yml` (Test-Jobs), `tools/licenses/*`

**Reviewer:** plan-reviewer agent (opus)
**Scope note:** gezielte Prüfung der vier Welle-1-Pläne auf (1) Ausführbarkeit innerhalb `touches` + `shared`, (2) versteckte Abhängigkeiten, (3) Abdeckung der M1-Roadmap und der „Bei der Umsetzung klären“-Punkte, (4) Widersprüche zu D60 bis D62 und den Docs.

Schweregrade: **Hoch** = vor dem ersten `claim` klären (sonst Fremdänderung, Merge-Konflikt oder fachlicher Fehler), **Mittel** = vor dem Merge des betroffenen Plans klären, **Niedrig** = Nachtrag/Klarstellung.

## Summary

- **Verdict:** not-ready (vier Hoch-Befunde lassen sich mit einem kurzen seriellen „Welle 0b“-Schritt und Frontmatter-Korrekturen beheben, danach ready-with-reservations)
- **Blocking issues:** 4
- **Gaps:** 11
- **Contradictions:** 7
- **Unaddressed edge cases:** 12
- **Untested assumptions:** 7
- **Decision-propagation misses:** 7
- **Terminology drift issues:** 5
- **Top 3 highest-impact findings:**
  - BLK-1: `ILibraryTypeHandler.cs` und `LibraryTypes.Video/` brauchen Scan **und** Metadaten, stehen aber nur in `m1-scan`; der Metadaten-Plan weicht deshalb auf „eigenes Interface“ aus und widerspricht D48/ARCHITECTURE §12.
  - BLK-2: Die Deduplizierung `OnePerTarget` für `scan` (auch gegen `Running`) verschluckt Teil-Scans aus Webhook/`DeleteViaArr` und macht aus einem manuellen Voll-Scan still einen wartenden Teil-Scan; keiner der Pläne besitzt `JobScheduler.cs`.
  - BLK-3: Altersfreigabe (`AgeRating` aus `ContentRating`, `VisibleItemsFor` samt Architekturtest) ist keinem Plan zugeordnet, `EffectiveAgeRating` liegt beim Scan, die Quelle `AgeRating` entsteht aber erst danach im Metadaten-Plan.

## Blocking issues

### BLK-1: Typ-Handler-Vertrag gehört zwei Plänen, steht aber nur in `m1-scan` [Hoch]
- **Where:** `.claude/plans/m1-scan.md` Frontmatter `touches` (`src/Snugshelf.Core/Libraries/ILibraryTypeHandler.cs`, `src/Snugshelf.LibraryTypes.Video/`); `.claude/plans/m1-metadata.md` § Schnittstellen: „`m1-metadata` prüft Episodenordnungen über ein eigenes Interface, nicht hier“ (gleichlautend in `m1-scan.md` § Schnittstellen).
- **Finding:** D48 (OPEN_QUESTIONS Z. 62) und ARCHITECTURE §12 (Z. 353 bis 363) legen `SettingsAffectIdentity`/`ItemSettingsAffectIdentity` (→ `IdentityImpact`), `Providers` und die Prüfung von Typ-Einstellungen (`item.ordering_unavailable` bei `PUT /libraries/{id}`, ARCHITECTURE §7 Z. 151; `PATCH /items/{id}` „vom Typ-Handler geprüft“, Z. 152) **auf `ILibraryTypeHandler`**. „Je Serie überschreibbar in `Item.ExtraJson`, vom Serien-Handler verwaltet“ (D48) heißt: Code in `ShowsHandler` (`LibraryTypes.Video/VideoLibrariesModule.cs`). Beides liegt exklusiv in `m1-scan`. `Layering.cs` verbietet außerdem `Metadata → LibraryTypes.Video` (Fachmodule kennen einander nicht), der Metadaten-Plan kann den Serien-Handler also nur über einen Core-Vertrag erreichen.
- **Impact:** Entweder bricht `m1-metadata` den `plan-guard` (fremde `touches`) bzw. `claim` lehnt ab, wenn man die Datei nachträgt, oder es entsteht ein zweites Handler-Interface neben §12, das D48 widerspricht und in M3.5 (Import-Quell-Handler bildet Ordnungen ab) doppelt gepflegt werden muss.
- **Suggested fix:** Vor dem ersten `claim` einen seriellen Vertragsschritt („Welle 0b“) auf `main`: `ILibraryTypeHandler` um alle in Welle 1 gebrauchten Mitglieder erweitern (Signaturen ohne Logik, Default-Implementierung `IdentityImpact.None` bzw. `NotSupported` in `MoviesHandler`/`ShowsHandler`): `IReadOnlyList<ItemKind> Kinds`, `IPathParser Parser`, `ValidateSettings(...)`, `SettingsAffectIdentity(...)`, `ItemSettingsAffectIdentity(...)`. Danach in beiden Plänen ersetzen: `m1-scan` § Schnittstellen „dieser Plan erweitert ihn (Parser, Hierarchie)“ → „füllt Parser und Hierarchie aus (Vertrag aus Welle 0b)“; `m1-metadata` „über ein eigenes Interface, nicht hier“ → „implementiert `SettingsAffectIdentity`/`ItemSettingsAffectIdentity` in `ShowsHandler` (Datei `src/Snugshelf.LibraryTypes.Video/ShowsOrdering.cs` in `touches` von `m1-metadata`)“. Alternativ `m1-metadata` `depends_on: [m1-scan]` setzen (dann aber nicht parallel).

### BLK-2: Teil-Scans gehen durch `OnePerTarget` verloren, niemand besitzt den Scheduler [Hoch]
- **Where:** `src/Snugshelf.Server/Jobs/JobScheduler.cs` Z. 93 bis 101 (Dedupe über `Queued`, `WaitingForApproval`, **`Running`**); `src/Snugshelf.Core/Jobs/JobContracts.cs` Z. 40 bis 43; DATA_MODEL Z. 149 f. („Ein zweiter Auftrag desselben Ziels legt keinen Job an und antwortet mit der `jobId` des vorhandenen“); `m1-arr.md` § Fertig („20 Aufrufe → ein Teil-Scan-Job“); ARCHITECTURE §9 Z. 326 (`cleanup-run` stellt Teil-Scan ein).
- **Finding:** Dedupliziert wird nur nach `(Kind, TargetType, TargetId)`, `Parameters.Folders` werden nicht verglichen oder zusammengeführt. Folgen: (a) Ein Webhook während eines laufenden Voll-Scans, der den Ordner schon passiert hat, bekommt die `jobId` des laufenden Jobs, die neue Datei wird erst beim nächsten Zeitplan gefunden. (b) Ein manueller oder geplanter **Voll-Scan**, während ein Teil-Scan `Queued` ist, bekommt die `jobId` des Teil-Scans, der Voll-Scan entfällt (und damit `InitialScanCompletedAt`, Missing-Grace, Massenverlust-Prüfung). (c) Zwei entprellte Teil-Scans verschiedener Ordner: der zweite wird verworfen. (d) Der spätere `DeleteViaArr`-Teil-Scan (M4) hat dasselbe Problem.
- **Impact:** Stille Datenverluste in der Scan-Aktualität; der Test „20 Aufrufe → ein Teil-Scan-Job“ wird grün, obwohl Ordner fehlen. `JobScheduler.cs` steht in keinem `touches`/`shared`, weder `m1-scan` noch `m1-arr` kann es korrigieren.
- **Suggested fix:** In Welle 0b festlegen und umsetzen (Datei `JobScheduler.cs` dort ändern): „`scan`: Ein neuer Auftrag mit `Folders` gegen einen `Queued`-Scan derselben Bibliothek vereinigt die Ordnerlisten (Voll-Scan schluckt Teil-Scan). Ein Voll-Scan gegen einen `Queued`-Teil-Scan macht ihn zum Voll-Scan. Gegen einen `Running`-Scan wird **ein** Folge-Job `Queued` angelegt (Unique-Index nur über `Queued`, nicht über `Running`).“ Dazu Zeile in DATA_MODEL „Job“ und D62 ergänzen. Alternativ `JobScheduler.cs` in `shared` von `m1-scan` und `m1-arr` aufnehmen und `m1-arr` `depends_on: [m1-scan]`.

### BLK-3: Altersfreigabe ist keinem Plan zugeordnet, die Materialisierung liegt am falschen Ende [Hoch]
- **Where:** ROADMAP Z. 33 („Altersfreigabe: `AgeRating`, `EffectiveAgeRating`, `MaxAge`, `UnratedPolicy`, zentraler Filter `VisibleItemsFor(user)` mit Architekturtest“); DATA_MODEL Z. 200 („Der Scan materialisiert die wirksame Stufe in `Item.EffectiveAgeRating`“); `m1-scan.md` § Ziel („`EffectiveAgeRating` materialisieren“); `m1-metadata.md` (kein Wort zu `ContentRating`/`AgeRating`); ARCHITECTURE §10 Z. 330, §11 Z. 346.
- **Finding:** `ContentRating` und damit `AgeRating` (Tabelle je Land über `Library.RatingCountry`) liefern NFO und TMDB, also der Metadaten-Plan, und zwar **nach** dem Scan (Abonnent von `ItemsScanned`). Der Scan materialisiert dann einen Wert, den es noch nicht gibt; nach dem Match bleibt `EffectiveAgeRating` bis zum nächsten Scan leer bzw. veraltet. Bei `UnratedPolicy=Hide` (Standard, `User.cs` Z. 35) sind neue Items für User mit `MaxAge` unsichtbar, bei einer Herabstufung durch einen Fix-Match bleibt ein zu hoher Wert sichtbar. `VisibleItemsFor` und der NetArchTest stehen in keinem Plan (`grep VisibleItemsFor src/` = 0 Treffer), obwohl `ItemEndpoints` („/items lesen“, `m1-metadata`) und `GET /images` (§11: „gilt für … Bilder“) ihn brauchen. Ein Wechsel von `RatingCountry` per `PUT /libraries/{id}` (Welle 0) rechnet nichts neu.
- **Impact:** Sicherheitsrelevant (§11: Filter in der Query), und ein Roadmap-Punkt von M1 fällt durch das Raster.
- **Suggested fix:** Zuordnung explizit machen, z. B. in `m1-metadata.md` § Ziel ergänzen: „Altersfreigabe: Tabelle `ContentRating` → `AgeRating` je Land (Core), `AgeRating` beim Match setzen, `EffectiveAgeRating` für das Item und seine Nachkommen in derselben Transaktion neu berechnen (gemeinsamer Helfer in `Data/Items/AgeRatings.cs`, den auch der Scan für neue Kinder nutzt), Neuberechnung bei Wechsel von `RatingCountry`; `VisibleItemsFor(user)` in `Data/Items` samt NetArchTest in `tests/Snugshelf.ArchitectureTests/VisibleItemsTests.cs`.“ Dafür `tests/Snugshelf.ArchitectureTests/VisibleItemsTests.cs` in `touches` von `m1-metadata`. In `m1-scan.md` § Ziel „`EffectiveAgeRating` materialisieren“ ersetzen durch „`EffectiveAgeRating` neuer Kinder über den Helfer aus `m1-metadata` erben (Fake bis zum Merge)“ und DATA_MODEL Z. 200 entsprechend: „Scan und Match materialisieren …“.

### BLK-4: Nicht zugeordnete Dateien, die mindestens ein Plan zwingend ändern muss [Hoch]
- **Where:** Frontmatter aller vier Pläne; Regel „Fertig heißt … CLAUDE.md-Abschnitt ergänzt“ und Projekt-CLAUDE.md „Neue Entity: … Zeile in DATA_MODEL“, „Neuer Schlüssel … Zeile in ARCHITECTURE §9 ‚Lock-Katalog‘“ (`JobLockKeys.cs` Z. 9).
- **Finding:** Folgende Dateien stehen in keinem `touches`/`shared`, werden aber nach den Projektregeln oder dem Planziel gebraucht:

| Datei | Wer braucht sie | Wofür |
|---|---|---|
| `docs/ARCHITECTURE.md` | alle vier | Routen-Tabelle §7 (siehe CON-3, CON-4), „Umsetzung (M1 …)“-Abschnitte wie in M0, §5 Scan-Details, §9 Lock-Katalog bei neuem Schlüssel |
| `docs/features/DATA_MODEL.md` | `m1-metadata` (Genre, Tag, Person/Credit, Collection), `m1-scan` (BLK-2-Regel), `m1-backup` (Restore-Marke steht nur in §9) | Projektregel „Neue Entity → Zeile in DATA_MODEL“ |
| `src/Snugshelf.Core/Data/JobLockKeys.cs` | `m1-metadata` | `metadata-refresh` hat keinen Lock im Katalog (siehe Edge Cases E-3) |
| `src/Snugshelf.Core/Events/DomainEvents.cs` | `m1-scan`/`m1-metadata` | z. B. `LibrarySettingsChanged` (Zeitplan, Ordnung), `ItemsRemoved` |
| `src/Snugshelf.Server/Jobs/JobScheduler.cs` (`JobErrors`) | `m1-backup` (`db.restored`), `m1-metadata` (Wiederaufnahme prüft `db.restored`), BLK-2 | gemeinsame Konstante, Dedupe |
| `src/Snugshelf.Server/Timers/` | `m1-scan` | `Library.ScanSchedule` (siehe GAP-1) |
| `Dockerfile`, `tools/install-postgresql-client.sh` | `m1-backup` | „Offen: `postgresql-client` je Major“ |
| `tools/licenses/exceptions.json`, `THIRD-PARTY-NOTICES.md` | `m1-metadata` | ImageSharp trägt keine SPDX-Lizenz (Six Labors Split License), `license:check` wird rot |
| `tests/Snugshelf.ArchitectureTests/` | `m1-metadata` | `VisibleItemsFor`-Architekturtest (BLK-3) |

- **Impact:** `plan-guard` sperrt die Edits, `merge-check` meldet Fremddateien, oder die Doku bleibt hinter dem Code zurück (Drift, den die bisherigen Reviews gerade abgebaut haben).
- **Suggested fix:** `docs/ARCHITECTURE.md` und `docs/features/DATA_MODEL.md` in `shared` aller vier Pläne aufnehmen (Regel: nur eigene Abschnitte/Zeilen anfügen, wie Locales). `JobLockKeys.cs`, `DomainEvents.cs` und `JobErrors` in Welle 0b vorab ergänzen (`MetadataRefresh`-Lock bzw. Entscheidung „kein eigener Lock, nimmt `scan:{lib}`“; Konstante `JobErrors.Restored = "db.restored"`; benötigte Events). `Dockerfile` und `tools/install-postgresql-client.sh` in `touches` von `m1-backup`, `tools/licenses/` und `THIRD-PARTY-NOTICES.md` in `touches` von `m1-metadata`, `src/Snugshelf.Server/Timers/` in `shared` von `m1-scan` (oder GAP-1 anders lösen).

## Gaps

### GAP-1: `Library.ScanSchedule` ist im Rahmen von `m1-scan` nicht umsetzbar [Mittel]
- **Where:** `m1-scan.md` § Ziel („Zeitplan `Library.ScanSchedule`“); `Server/Timers/TimerScheduler.cs` Z. 10 bis 19 (feste `Cron` je Singleton); `Layering.cs` (Module dürfen `Server` nicht referenzieren).
- **Missing:** `IScheduledTimer` liegt in `Snugshelf.Server` und kennt nur feste Cron-Ausdrücke. Ein Zeitplan je Bibliothek, der sich per `PUT /libraries/{id}` (Datei von `m1-metadata`) ändert, braucht dynamische Planung und eine Benachrichtigung bei Änderung. `Snugshelf.Scanning` kann weder `IScheduledTimer` implementieren noch `CronSchedule` (DST-Logik, Server) nutzen, ohne sie zu duplizieren.
- **Why it matters:** Ohne Lösung entweder Fremdänderung in `Server/Timers` + `Server/Libraries` oder kopierte Zeitzonen-Logik (Verstoß gegen „Avoid duplicate code“).
- **Suggested addition:** In `m1-scan.md` § Schnittstellen: „Zeitplan: Timer `library-scan-schedule` (jede Minute) in `src/Snugshelf.Server/Libraries/ScanScheduleTimer.cs` stellt fällige Voll-Scans ein, liest `ScanSchedule` frisch aus der DB (keine Benachrichtigung nötig)“, und die Datei in `touches` von `m1-scan` (aus dem Ordner `Server/Libraries/` von `m1-metadata` ausnehmen: dort einzelne Dateien statt des ganzen Ordners listen).

### GAP-2: `GET /libraries/{id}/unmatched` (Fix-Match-Liste) hat keinen Besitzer [Mittel]
- **Where:** `Server/Api/LibraryScanEndpoints.cs` Z. 4 (Stub nennt `GET /libraries/{id}/unmatched` für den Plan `scan`); ARCHITECTURE §7 Z. 151 („Liste für Fix-Match“), §5 Z. 111; `m1-scan.md`/`m1-metadata.md` nennen die Route nicht.
- **Missing:** Die Route ist fachlich Metadaten (unsichere Treffer, Fix-Match), ihre Andockstelle liegt aber in der Datei von `m1-scan`.
- **Suggested addition:** In `m1-metadata.md` § Ziel: „`GET /libraries/{id}/unmatched` (in `ItemEndpoints.cs`, nicht in `LibraryScanEndpoints`)“, und den Kommentar des Stubs in Welle 0b korrigieren.

### GAP-3: `GET /images/{id}` und das `st`-Token haben keine Andockstelle [Mittel]
- **Where:** `m1-metadata.md` § Ziel („Bilder-Cache mit festen Breiten“); ARCHITECTURE §7 Z. 158, Z. 171 (Medien-URLs nur mit `st`); CLAUDE.md T13 („`IMediaUrlSigner` … Noch nicht im DI“); `grep IMediaUrlSigner src/Snugshelf.Server` = 0.
- **Missing:** Kein Endpunkt-Stub für `/images`, keine Prüfung von `st` im Host, keine DI-Registrierung des Signierers, Rate-Limit-Policy `media`. `SnugshelfHost.cs` darf der Plan nicht anfassen.
- **Suggested addition:** In `m1-metadata.md`: „`GET /images/{id}` in `ItemEndpoints.cs` (eigene Gruppe ohne Bearer, `RequireRateLimiting(Media)`), Prüfung von `st` als Endpunktfilter in `src/Snugshelf.Server/Images/` (in `touches`), `IMediaUrlSigner` im Metadaten-Modul registrieren, Sichtbarkeit über `VisibleItemsFor`.“

### GAP-4: TMDB-Key „per WebUI verschlüsselt in der DB“ ohne Tabelle und Route [Mittel]
- **Where:** ARCHITECTURE §9 Z. 278 („`Metadata:TmdbApiKey_FILE` … sonst per WebUI (Ersteinrichtung) verschlüsselt in der DB“), Z. 246; `m1-metadata.md` § Offen; `SnugshelfDbContext` hat keine Einstellungs-Tabelle.
- **Missing:** `MetadataSettings.TmdbApiKey` und `SettingsValidator` existieren schon (`SnugshelfSettings.cs` Z. 110 bis 113), der Offen-Punkt ist also halb erledigt. Offen ist die DB-Ablage (Tabelle, `/settings`-Route, Data Protection) und ob sie M1 oder Welle 2 ist.
- **Suggested addition:** In `m1-metadata.md` § Offen ersetzen durch: „Einstellung `Metadata:TmdbApiKey(_FILE)` existiert. DB-Ablage per WebUI: Welle 2 (mit `/settings`), bis dahin nur Env/Datei.“ und dies in ROADMAP M1 vermerken.

### GAP-5: Ablauf „Backup vor Migration scheitert“ ist undefiniert [Mittel]
- **Where:** `m1-backup.md` § Ziel („Backup vor jeder Migration (Startschritt 8 und `db upgrade`)“); DATABASE Z. 81; ARCHITECTURE §9 Schritt 8.
- **Missing:** Was passiert, wenn das Vorab-Backup scheitert (kein passender `pg_dump` für PG 19, Platte voll, `VACUUM INTO` ohne Platz)? Abbruch mit Exit-Code (welcher?), Warnung, Override-Schalter? Leere DB (erster Start) überspringen?
- **Suggested addition:** In `m1-backup.md` § Fertig: „Vorab-Backup scheitert → Start und `db upgrade` brechen mit eigenem Exit-Code ab, Meldung nennt Ursache, `Backup:Path` und den Weg ohne Backup (`--no-backup` nur für `db upgrade`). Leere DB ohne Snugshelf-Schema: kein Backup. Test je Provider.“ Exit-Code in DATABASE „Start-Lock“-Tabelle.

### GAP-6: `IPathMapper.ToLocal` verspricht eine Prüfung, die die Signatur nicht leisten kann [Mittel]
- **Where:** `Core/Paths/PathMapping.cs` Z. 12 („`null`, wenn kein Mapping passt und der Pfad auch so unter keinem Bibliotheksordner liegt“) bei Signatur `ToLocal(string, IReadOnlyList<PathMapping>)`; `m1-arr.md` § Ziel („Pfade außerhalb aller Bibliotheksordner ignoriert“).
- **Missing:** Die Bibliotheksordner kennt die synchrone Methode nicht. Entweder ist die Doku falsch oder die Signatur unvollständig; M3.5 (Import) und M4 (`DeleteViaArr`) bauen auf denselben Vertrag.
- **Suggested addition:** Doc-Kommentar in Welle 0b ändern zu „`null`, wenn kein Mapping passt (Pfad unverändert zurück, wenn er schon lokal ist). Ob der Pfad unter einem Bibliotheksordner liegt, prüft der Aufrufer über `LibraryPaths.Contains`.“ und das in `m1-arr.md` § Schnittstellen so übernehmen.

### GAP-7: `IArrDateAdded` ist für Sonarr kein Massenabruf und kennt keinen Umfang [Mittel]
- **Where:** `Core/Integrations/IArrDateAdded.cs` (`GetByPathAsync(Guid arrInstanceId, …)`); ROADMAP Z. 36 („per Massenabruf je Scan (kein Aufruf pro Datei, im Benchmark messen)“).
- **Missing:** Sonarr `GET /api/v3/episodefile` verlangt `seriesId` oder `episodeFileIds` (sonst 400, „seriesId or episodeFileIds must be provided“, `Sonarr.Api.V3/EpisodeFiles/EpisodeFileController.cs`). Ein Abruf je Instanz bedeutet also 1 + N Serien Requests. Radarr `GET /api/v3/moviefile` verlangt ebenfalls `movieId` (Liste erlaubt) oder `movieFileIds`. Ein Webhook-Teil-Scan eines Ordners löst so den Abruf der ganzen Instanz aus.
- **Suggested addition:** Vertrag in Welle 0b um einen optionalen Umfang erweitern: `GetByPathAsync(Guid arrInstanceId, IReadOnlyList<string>? folders, CancellationToken)`; in `m1-arr.md` § Fertig: „Sonarr: Serien über `GET /api/v3/series`, Dateien je Serie nur für Serien, deren Pfad (gemappt) in `folders` liegt; Radarr: `GET /api/v3/movie` (enthält `movieFile`) bzw. `moviefile?movieId=` gebündelt. Zahl der Requests im Test festhalten.“

### GAP-8: Reaktivierung „mit derselben externen ID“ hat keinen Besitzer [Mittel]
- **Where:** DATA_MODEL Z. 202 („Ein späterer Scan mit derselben externen ID … reaktiviert das Item samt Historie und setzt `ReactivatedAt`“); `m1-scan.md` § Ziel („`ReactivatedAt`“); `m1-metadata.md` (kein Wort).
- **Missing:** Beim Scan kennt man die externe ID nur aus `{tmdb-…}`-Tags oder NFO. Ein neu geladener Film mit anderem Dateinamen wird zuerst als neues Item angelegt; erst der Match (Metadaten) findet die gleiche TMDB-ID an einem Item mit `RemovedAt`. Wer führt dann zusammen (neues Item verwerfen, altes reaktivieren, Dateien umhängen), in welcher Transaktion, unter welchem Lock?
- **Suggested addition:** Entscheidung (neue D63) und Zuordnung: „Reaktivierung über externe ID: der Match in `m1-metadata` hängt `MediaVersion`s des neuen Items an das entfernte Item mit gleicher (Provider, Value) und Kind, setzt `ReactivatedAt`, löscht das neue Item über `IItemPurger`-freie Kern-Löschung (keine Historie), unter `scan:{lib}`. `m1-scan` reaktiviert nur über Pfad oder Tag-ID.“

### GAP-9: `m1-backup` deckt die nächtliche Kette nicht ab, die Roadmap nennt keinen Besitzer [Niedrig]
- **Where:** ROADMAP Z. 34 (Job-System-Zeile inkl. `housekeeping`, nächtliche Kette, Admin-Seite „Aufgaben“); `m1-backup.md` § Gehört nicht dazu („Nächtliche Kette und `housekeeping` (Welle 2)“); DATABASE Z. 108 („Nächtliches Backup“).
- **Missing:** Bis Welle 2 gibt es kein automatisches Backup außer vor Migrationen. Die Roadmap sagt nirgends, was Welle 2 ist.
- **Suggested addition:** Unter ROADMAP M1 einen Absatz „**Welle 2 (nach den vier Plänen):** WebUI Bibliotheken (Z. 32), Aufgaben-Seite, `housekeeping` und nächtliche Kette (Z. 34), Metadaten-UI (Teil von Z. 38), Benchmark der Ausstiegskriterien (50.000 Dateien SQLite, `/images`-Cache, Refresh-Pfad 1 Mio.)“.

### GAP-10: Webhook-Entprellung im Speicher übersteht keinen Neustart [Niedrig]
- **Where:** `m1-arr.md` § Ziel („Teil-Scan je Ordner 30 s entprellt“).
- **Missing:** Aufrufe in den letzten 30 s vor einem Neustart gehen verloren (Sonarr wiederholt erfolgreiche Webhooks nicht).
- **Suggested addition:** „Beim Herunterfahren (`IShutdownStep`) stellt der Entpreller ausstehende Ordner sofort als Teil-Scan ein“ in `m1-arr.md` § Fertig.

### GAP-11: Webhook-Secret: Erneuern, Prüfung und Drosselung nicht beschrieben [Niedrig]
- **Where:** `m1-arr.md` § Ziel („Webhook-Secret nur als Hash, Klartext nur in der Antwort“).
- **Missing:** Route zum Neu-Erzeugen des Secrets, Entropie, Hash-Verfahren, zeitkonstanter Vergleich, ob `IFailedAttemptThrottle` greift (siehe CON-6).
- **Suggested addition:** „Secret 256 Bit Zufall, gespeichert als SHA-256 (wie `RefreshToken`), Vergleich mit `CryptographicOperations.FixedTimeEquals`, `POST /…/{id}/webhook-secret` erzeugt ein neues (Admin, Audit-`Kind`?).“

## Contradictions

### CON-1: `FileSystemWatcher` Standard an oder aus? [Mittel]
- **Document A** (`docs/ARCHITECTURE.md` §9 Z. 280): „`Library:FileWatcher` | true“, ebenso `SnugshelfSettings.cs` Z. 117 (`FileWatcher = true`).
- **Document B** (`.claude/plans/m1-scan.md` § Offen): „Vorschlag: hier, abschaltbar, Standard aus.“ Zusätzlich plan-intern: § Gehört nicht dazu nennt „Watcher über Netzwerk-Dateisysteme nur abschaltbar vorsehen“.
- **Resolution needed:** Entscheiden (Watcher in Welle 1 ja/nein, Standard). Bei „aus“: §9-Zeile und Default ändern (Datei liegt in keinem Plan, siehe BLK-4). Den Satz in § Gehört nicht dazu auflösen.

### CON-2: Episodenordnung über eigenes Interface vs. D48/§12 [Hoch, Teil von BLK-1]
- **Document A** (`m1-metadata.md`/`m1-scan.md` § Schnittstellen): „`m1-metadata` prüft Episodenordnungen über ein eigenes Interface, nicht hier.“
- **Document B** (D48; ARCHITECTURE §12 Z. 362 f.): „Ob eine Einstellung die Identität betrifft, sagt `ILibraryTypeHandler.SettingsAffectIdentity`“, dazu `ItemSettingsAffectIdentity`.
- **Resolution needed:** siehe BLK-1.

### CON-3: Routen der *arr-Instanzen [Mittel]
- **Document A** (`m1-arr.md` § Ziel, `Server/Api/ArrEndpoints.cs` Z. 4): „`/arr/instances` (Anlegen, Ändern, Löschen, Verbindungstest …)“.
- **Document B** (ARCHITECTURE §7 Z. 161): „`GET/POST/PUT/DELETE /integrations/arr`, `POST /integrations/arr/{id}/test`“.
- **Resolution needed:** Eine Form festlegen (Vorschlag: §7 behalten, `/integrations/arr`, weil „Integrationen“ der Begriff in DATA_MODEL Z. 198 ist) und Stub-Kommentar bzw. Plantext angleichen. Wird `/arr/instances` gewählt, braucht `m1-arr` ARCHITECTURE in `shared` (BLK-4).

### CON-4: `GET /libraries/{id}/unmatched` beim Scan-Plan [Mittel]
- **Document A** (`Server/Api/LibraryScanEndpoints.cs` Z. 4): Andockstelle „für den Plan `scan`: POST /libraries/{id}/scan, GET /libraries/{id}/unmatched“.
- **Document B** (ARCHITECTURE §5 Z. 111, §7 Z. 151): „Unsichere Treffer kommen auf die Liste ‚Ungematcht‘ … Fix-Match“; Fix-Match gehört laut `m1-metadata.md` § Ziel zum Metadaten-Plan.
- **Resolution needed:** siehe GAP-2.

### CON-5: Wer materialisiert `EffectiveAgeRating`? [Hoch, Teil von BLK-3]
- **Document A** (DATA_MODEL Z. 200, `Item.cs` Z. 52): „Der Scan materialisiert die wirksame Stufe“.
- **Document B** (ARCHITECTURE §5 Z. 111, Ablauf): Match und Metadaten (Schritt 4) laufen nach dem Scan; `m1-metadata.md` setzt die Quelle (`ContentRating`).
- **Resolution needed:** siehe BLK-3.

### CON-6: Webhook-Secret-Prüfung und die Regel für Passwort-Prüfungen [Mittel]
- **Document A** (CLAUDE.md T9/T10): „Login/Passwort/Code-Prüfung braucht `RequireRateLimiting(RateLimitPolicies.Auth)` plus `IFailedAttemptThrottle`“.
- **Document B** (`m1-arr.md`, ARCHITECTURE §5 Z. 118): HTTP Basic gegen das Secret, Rate-Limit-Policy `hooks` (60/min je IP, `RateLimiting.cs` Z. 50).
- **Resolution needed:** Ausnahme ausdrücklich festhalten (Secret mit ≥ 128 Bit ist nicht ratbar, `hooks` statt `auth`, kein Throttle) oder Throttle zusätzlich verlangen. Gehört als Satz in ARCHITECTURE §11 oder D20.

### CON-7: Plan-IDs in Roadmap und Stubs [Niedrig]
- **Document A** (ROADMAP Z. 44, Stub-Kommentare): „Plan `backup` bzw. `metadata`“, „Plan `scan`“, „Plan `arr`“.
- **Document B** (`.claude/plans/INDEX.md`): IDs `m1-backup`, `m1-metadata`, `m1-scan`, `m1-arr`.
- **Resolution needed:** In ROADMAP Z. 44 die IDs aus dem Register verwenden, damit `plan-cli.js`-Suchen und Leser dieselben Namen sehen.

## Unaddressed edge cases

| # | Fall | Komponente | Folge | Wo adressieren |
|---|---|---|---|---|
| E-1 | Teil-Scan während laufendem Scan, Voll-Scan gegen wartenden Teil-Scan | `JobScheduler` / `scan` | Dateien werden nicht gefunden, Voll-Scan fällt aus | BLK-2 |
| E-2 | Scan-Job startet, nachdem `library-delete` die Bibliothek gelöscht hat (wartete auf `scan:{lib}`) | `m1-scan` | Handler findet keine Bibliothek, `jobs.unexpected_error` statt sauberem Ende | `m1-scan.md` § Fertig: „Bibliothek fehlt oder `DeletingAt` → Job endet `Failed` mit `library.deleting`/`library.not_found`“ |
| E-3 | `metadata-refresh` (inkl. Neuzuordnung der Episoden bei Ordnungswechsel) parallel zu `scan` oder `library-delete` derselben Bibliothek | `m1-metadata` | `DbUpdateConcurrencyException` (`IVersioned`), FK-Fehler, Episoden in halber Ordnung | Lock festlegen: `metadata-refresh` hält `scan:{lib}` (D60-Nachtrag), siehe BLK-4 |
| E-4 | Gleichzeitige Schreiber Scan ↔ Match auf dasselbe `Item` ohne Job-Lock (z. B. `ItemsScanned`-Abonnent schreibt synchron) | `m1-metadata` | Konflikte durch `Version` | Abonnent stellt nur Jobs ein (IEventBus-Regel „nur Kurzes“), in `m1-metadata.md` ausdrücklich nennen |
| E-5 | Wiederaufnahme nach Restore: `library-delete`/`metadata-refresh` mit `Error = db.restored` | `m1-metadata` ↔ `m1-backup` | Recovery stellt Jobs neu ein, die D52/D53 verbieten, wenn die Konstante unterschiedlich geschrieben wird | gemeinsame Konstante (BLK-4), Test in `m1-metadata` mit von Hand gesetzter `db.restored`-Zeile |
| E-6 | `pg_dump` älter als der Server (PG 19 mit Client 18) beim Vorab-Backup | `m1-backup` | Start bricht ab oder läuft ohne Backup | GAP-5, Offen-Punkt entscheiden (Client der höchsten unterstützten Major genügt laut PostgreSQL-Doku für ältere Server) |
| E-7 | Massenverlust-Schutz und Grace bei Bibliotheken ohne Zeitplan und ohne Watcher | `m1-scan` | `RemovedAt` wird nie gesetzt, wenn nie ein Voll-Scan läuft | `m1-scan.md` § Ziel: „Grace läuft nur im Voll-Scan“ dokumentieren oder Timer |
| E-8 | Wechsel von `Library.ArrInstanceId` oder `RatingCountry` per `PUT` | `LibraryService` (Welle 0) | `AddedAt` (Quelle `MTime`/`Scan` → `Arr`) bzw. `AgeRating` erst beim nächsten Voll-Scan/Refresh korrigiert | in `m1-scan` („jeder Voll-Scan wendet die Rangfolge neu an“) bzw. BLK-3 festhalten |
| E-9 | NFO `<dateadded>` als belastbare `AddedAt`-Quelle (ARCHITECTURE §5 Z. 121) | `m1-scan` ↔ `m1-metadata` | Scan setzt `MTime`/`Scan`, NFO-Wert kommt erst mit dem Metadaten-Lauf, niemand überschreibt | NFO-Lesen für `dateadded` dem Scan zuordnen oder Match setzt `AddedAt` nach Rangfolge (gemeinsamer Helfer in Core) |
| E-10 | *arr-Instanz löschen, während Bibliotheken auf sie zeigen (`SET NULL`) | `m1-arr` | Bibliothek gilt still als „ohne *arr“; ab M4 widerspricht das D12 („nie stiller Rückfall auf direktes Löschen“) | `m1-arr.md` § Offen entscheiden: 409 `arr.instance_in_use` oder `AdminNotice` + Lösch-Regeln der Bibliothek in DryRun (M4) |
| E-11 | Teil-Scan-Pfad ist eine Datei, kein Ordner (Sonarr liefert `episodeFile.relativePath`) | `m1-arr` ↔ `m1-scan` | Scanner erwartet Ordner, scannt zu viel oder nichts | Terminologie T-1, `ScanJobParameters`-Doc präzisieren |
| E-12 | Neue Indexe für Scan-Leistung (2.000 Dateien < 5 min) nötig, aber `m1-scan` hat `migrations: false` | `m1-scan` | Leistungsziel nur über Umweg über `m1-metadata` erreichbar | Regel ergänzen: „Index-Bedarf aus `m1-scan` meldet der Plan an `m1-metadata` (deren Migration) oder Welle 2“ |

## Untested assumptions

| Zitat | Datei:Stelle | Was würde es belegen |
|---|---|---|
| „*arr-`dateAdded` per Massenabruf“ | `m1-scan.md` § Ziel, `m1-arr.md` § Ziel, ROADMAP Z. 36 | Sonarr erlaubt keinen instanzweiten Dateiabruf (400 ohne `seriesId`, geprüft im Quellcode `EpisodeFileController.cs`), Request-Zahl im Test messen (GAP-7) |
| „2.000 Dateien < 5 min (… Messung festhalten)“ | `m1-scan.md` § Fertig | auf welcher Hardware? Ausstiegskriterien gelten für die Referenz-Hardware (ROADMAP Z. 5), Messung auf dem Mac ist kein Beleg; ffprobe-Laufzeit je Datei einzeln ausweisen |
| „ggf. Paket für ffprobe-JSON nicht nötig“ | `m1-scan.md` § Engpass | Spike: `ffprobe -print_format json` aus jellyfin-ffmpeg in CI und lokal (macOS hat es nicht automatisch; `verify.js` lokal) |
| „Vorschlag: hier, abschaltbar, Standard aus“ (Watcher) | `m1-scan.md` § Offen | Messung `FileSystemWatcher` auf virtiofs/NFS/SMB (inotify-Limits, `max_user_watches` bei 50.000 Dateien) |
| „A-1: Batch-Größe festgelegt“ | `m1-metadata.md` § Fertig | Zahl und Messung beider Provider (Transaktionsdauer, SQLite-Sperrzeit gegenüber parallelen Lesern) |
| „prüfen, ob 18 und 19 nebeneinander nötig sind“ | `m1-backup.md` § Offen | PostgreSQL-Doku `pg_dump`: dumpt auch ältere Server-Majors; `pg_restore` liest Archive nur bis zur eigenen Version. Test: Client 19 gegen Server 18 (Backup und Restore) |
| „Instanz löschen: … Admin-Hinweis dazu?“ | `m1-arr.md` § Offen | Entscheidung gegen D12 (E-10) |

## Decision-propagation misses

| Entscheidung | Wo entschieden | Fehlt in | Vorschlag |
|---|---|---|---|
| `ILibraryTypeHandler.SettingsAffectIdentity`/`ItemSettingsAffectIdentity` | D48, ARCHITECTURE §12 | `m1-metadata.md`, `m1-scan.md`, `ILibraryTypeHandler.cs` | BLK-1 |
| „Der Scan materialisiert `EffectiveAgeRating`“, `VisibleItemsFor` mit Architekturtest | DATA_MODEL Z. 200, ARCHITECTURE §10/§11, ROADMAP Z. 33 | allen Plänen | BLK-3 |
| Startschritt 15: `metadata-refresh` aus `Interrupted` (außer `db.restored`) mit gleichen `Parameters` neu einstellen | ARCHITECTURE §9 Z. 311, DATA_MODEL Z. 152 | `m1-metadata.md` nennt nur `library-delete` über `IJobStartupRecovery` | in § Ziel: „… und `metadata-refresh` aus `Interrupted` (außer `db.restored`), Recovery in `Server/Libraries/` (Module können `IJobStartupRecovery` aus `Server.Jobs` nicht implementieren)“ |
| D53: `cancel-delete` stellt einen Scan ein | DATA_MODEL Z. 102 | `m1-metadata.md` nennt `cancel-delete`, nicht den Scan | „`cancel-delete` stellt `scan` mit `ScanTriggers.CancelDelete` ein (Vertrag aus Welle 0, kein Bezug auf `m1-scan`)“ |
| D53: Bilddateien in `/cache/images` nach dem Commit löschen | DATA_MODEL Z. 87 | `m1-metadata.md` | Satz in § Ziel bei `IItemPurger` |
| D52: Nachlauf nennt Bibliotheken mit `DeletingAt` und warnt vor Massenverlust-Abbruch | D52 | `m1-backup.md` § Ziel | „`AdminNotice` nennt Bibliotheken mit `DeletingAt` (D53) und den zu erwartenden Massenverlust-Abbruch (E-5)“ |
| ROADMAP-Zeilen „Missing-Handling“ (Z. 37) und „Webhook“ (Z. 40) | ROADMAP | Frontmatter `roadmap` von `m1-scan` und `m1-arr` (nur eine Zeile je Plan verknüpft) | `plan-cli.js set m1-scan roadmap …` um die zweite Zeile ergänzen bzw. in § Fertig „Zeilen Z. 36 und 37 abhaken“ (analog `m1-arr` Z. 39 und 40) |

## Terminology drift

| Begriff | Fundstellen | Vorschlag |
|---|---|---|
| Teil-Scan-Ziel: „Ordner“ / „Pfade“ / „Folders“ | `JobContracts.cs` Z. 117 f. („Teil-Scan dieser Pfade“, Feld `Folders`), `m1-arr.md` („Teil-Scan je Ordner“), DATA_MODEL Z. 148 („Teil-Scan-Ordner“) | „Teil-Scan-Ordner“ (immer Ordner; Dateipfade aus Webhooks auf ihren Ordner kürzen) |
| *arr-Bereich: „`/arr/instances`“ / „Integrationen `/integrations/arr`“ | `m1-arr.md`, `ArrEndpoints.cs` Z. 4 vs. ARCHITECTURE §7 Z. 161, DATA_MODEL Z. 198 | „*arr-Instanz“ als Entität, Route nach CON-3 |
| „Ungematcht“ / „unmatched“ / „unsichere Treffer“ | ARCHITECTURE §5 Z. 111, §7 Z. 151, Glossar Z. 50 („Match“ für die Import-Seite, „Fix-Match“ für Snugshelf) | Glossar-Zeile „Ungematcht (Snugshelf-Seite) = Item ohne externe ID oder mit unsicherem Treffer, Liste für Fix-Match“ ergänzen, damit es nicht mit `ImportSourceItem.Status=Unmatched` verwechselt wird |
| Plan-Namen `backup`/`metadata`/`scan`/`arr` vs. `m1-*` | ROADMAP Z. 44, Stub-Kommentare | Register-IDs (CON-7) |
| „Massenabruf“ | ROADMAP Z. 36, `IArrDateAdded.cs` | „Abruf je Scan (gebündelt)“, weil Sonarr je Serie abfragt (GAP-7) |

## Suggestions (non-blocking)

- Welle 0b als eigenen kleinen Plan im Register anlegen (`m1-contracts`, seriell, vor allen vier `claim`s): BLK-1, BLK-2, die Konstanten/Locks/Events aus BLK-4, GAP-6, GAP-7, Stub-Kommentar GAP-2. Das entspricht der globalen Regel „Verträge (Schnittstellen) zuerst seriell“.
- `depends_on` ist überall leer, faktisch gilt aber eine Merge-Reihenfolge: `m1-metadata` zuletzt (Migration nach Rebase neu erzeugen, `m1-metadata.md` § Migration). In `m1-metadata.md` ausdrücklich „merge als letzter der vier“ notieren.
- Snapshots stehen in `shared` aller vier Pläne, gebraucht werden sie nur von `m1-metadata`. Bei den drei anderen streichen, dann meldet `merge-check` eine versehentliche Modelländerung als Fremddatei.
- `m1-metadata` listet `src/Snugshelf.Server/Libraries/` als ganzen Ordner; für GAP-1 (Zeitplan-Timer) und mögliche Scan-Prüfungen besser einzelne Dateien listen (`LibraryService.cs`, `LibraryDelete*.cs`, `LibraryRecovery.cs`).
- `m1-arr.md` § Engpass: Die Policy `hooks` existiert schon (`RateLimiting.cs` Z. 21, 50, 83). `Http/RateLimiting.cs` kann aus `touches` raus, es sei denn, das Limit ändert sich.
- Root-`CLAUDE.md` ist nach Welle 0 nahe am 25k-Zeichen-Budget; vier weitere Abschnitte aus parallelen Plänen konfligieren dort sicher. Vorschlag: jeder Plan schreibt seine Notizen in eine Unterdatei im eigenen `touches` (`src/Snugshelf.Scanning/CLAUDE.md`, `src/Snugshelf.Metadata/CLAUDE.md`, `src/Snugshelf.Integrations/CLAUDE.md`, `src/Snugshelf.Server/Backup/CLAUDE.md`), Root nur eine Verweis-Zeile.
- `LibraryService.UpdateAsync` (Welle 0, Z. 119 bis 122) holt `scan:{id}` per `TryAcquireAsync` und `trash` per `AcquireAsync` einzeln; Reihenfolge stimmt, widerspricht aber dem Wortlaut „mehrere Locks nur über `AcquireAllAsync`“ (D60). Ausnahme für `Try` dokumentieren oder `TryAcquireAllAsync` ergänzen.
- `m1-metadata.md` § Fertig „Je Anlass (… `FolderRemove`) Test ‚harte Löschung ohne FK-Fehler‘“: `FolderRemove` läuft nicht über `IItemPurger`, sondern in `LibraryService` (Welle 0), und in M1 gibt es noch keinen Teilnehmer. Test präzisieren: „Ordner-Entfernung mit Items samt `ExternalId`, `ItemImage`, Versionen auf beiden Providern“.
- TMDB-Nutzungsbedingungen verlangen eine Quellenangabe in der App; Platz auf der „Über“-Seite (Welle 2) vormerken.
- Neue Fehlercodes (`scan.*`, `arr.*`, `item.*`) erscheinen in der WebUI über `errors.<code>`; die Pläne sagen „Locales: keine“. Für Welle 2 eine Liste der neuen Codes im jeweiligen CLAUDE-Abschnitt hinterlassen.

## Scope of this review

- Documents read: 4 Pläne + INDEX, CLAUDE.md, ROADMAP, OPEN_QUESTIONS (D12, D19 bis D20, D46 bis D62), ARCHITECTURE §1 (Glossar-Ausschnitte), §5, §7, §9 bis §12, DATA_MODEL (Hierarchie, Altersfreigabe, Purger, Job), DATABASE (Backup-Zeilen), dazu der Welle-0-Code und Testgerüst-Dateien (Liste oben).
- Documents explicitly skipped: `docs/features/PLAYBACK.md`, `IMPORT.md`, `DELETION_RULES.md` (nur per Suche geprüft, für Welle 1 nur über D-Einträge relevant), `docs/DEPLOYMENT.md` (Inhalt gehört `m1-backup`), frühere Reviews.
- Web checks performed: Sonarr `src/Sonarr.Api.V3/EpisodeFiles/EpisodeFileController.cs` (GET ohne `seriesId`/`episodeFileIds` → BadRequest), Radarr `src/Radarr.Api.V3/MovieFiles/MovieFileController.cs` (GET ohne `movieId`/`movieFileIds` → BadRequest), Six Labors ImageSharp `LICENSE` (Split License, Apache 2.0 für Open-Source-Nutzung).
- Confidence: Ausführbarkeit/`touches` hoch (gegen Code und Layering geprüft); versteckte Abhängigkeiten hoch; Roadmap-Abdeckung hoch; Aussage zu `pg_dump`-Versionen mittel (aus der PostgreSQL-Doku bekannt, in diesem Durchgang nicht neu abgerufen); CLAUDE.md-Zeichenbudget mittel (nicht gezählt, nur abgeschätzt).
