# Plan Re-Review — 2026-11-20 (M1 Welle 2.1 nach Welle 0b: `m1-age`, `m1-web-admin`, `m1-nightly`)

**Reviewed documents:**
- `.claude/plans/m1-age.md`, `.claude/plans/m1-web-admin.md`, `.claude/plans/m1-nightly.md` (Stand Arbeitsbaum 2026-11-20)
- Voriges Review `docs/reviews/2026-11-20-m1-welle21-plans.md` (B-1 bis N-9)
- `docs/OPEN_QUESTIONS.md` D62 bis D66, `docs/features/DATA_MODEL.md` (Block `Job`, `SecurityAudit`, „Altersfreigabe“, „Entfernte Items“), `docs/features/DATABASE.md` („Fähigkeiten“), `docs/ARCHITECTURE.md` §7 (Z. 165, 172–173, 183), §9 (Z. 300, 318), `docs/ROADMAP.md` („Paralleles Arbeiten“, M1 Z. 75–100)
- `CLAUDE.md` (Root), `src/Snugshelf.Server/CLAUDE.md`, `src/Snugshelf.Metadata/CLAUDE.md`, `web/CLAUDE.md`
- Code Welle 0b und Umfeld: `Core/Security/ISecurityAudit.cs`, `Core/Jobs/JobContracts.cs`, `Core/Entities/Job.cs`, `Core/Items/ItemVisibility.cs`, `Core/Data/{IJobLock,JobLockKeys}.cs`, `Core/Metadata/MetadataContracts.cs`, `Data/Configurations/JobConfiguration.cs`, `Data/Lifecycle/{IHousekeepingStep,IAfterCommit}.cs`, `Data/Items/{VisibleItems,ItemVisibilityCache}.cs`, `Data/Notices/AdminNoticeService.cs`, `Server/Jobs/{JobScheduler,JobViews}.cs`, `Server/Api/{ItemEndpoints,JobEndpoints,UserEndpoints}.cs`, `Server/Libraries/{LibraryAccessService,LibraryService}.cs`, `Server/Users/UserAdminService.cs`, `Server/Timers/TimerScheduler.cs`, `Metadata/Items/ItemService.cs`, `Metadata/Providers/TmdbClient.cs`, `Metadata/Refresh/{MetadataRefreshJob,MetadataRefresher}.cs`, `Scanning/LibraryScanner.cs`, `Scanning/Probing/*`, `tests/Snugshelf.ArchitectureTests/ItemVisibilityTests.cs`, `tests/Snugshelf.Server.Tests/EventHubTests.cs`, `tests/Snugshelf.IntegrationTests/Libraries/LibraryTests.cs`, `web/src/i18n/locales/{de,en}/{jobs,libraries,metadata}.json`, `web/src/pages/notices.tsx`, `web/e2e/serve.mjs`, `.gitlab-ci.yml` (Job `e2e`), `docs/api/openapi.json` (`JobView`)

**Reviewer:** plan-reviewer agent (opus)
**Scope note:** gezieltes Re-Review vor `plan-cli claim` (Prüffragen 1 bis 4 des Auftrags). `git diff` war ohne Shell nicht verfügbar, die geänderten Dateien wurden direkt gelesen.

## Summary

- **Verdict:** not-ready — formal nur wegen B-1 (Welle 0b liegt nicht auf `main`). Nach Commit und grüner Pipeline: ready, sobald H-1 und H-2 als Plantext (bzw. ein `touches`-Eintrag) vor dem `claim` nachgezogen sind. Beides braucht keine Welle-0-Änderung.
- **Blocker:** 1 · **Hoch:** 2 · **Mittel:** 4 · **Niedrig:** 12
- **Voriges Review:** 25 von 29 Befunden erledigt, 1 bewusst anders entschieden (B-3 → `Job.Result` statt nur Log), 3 teilweise (B-1, H-2, N-4).
- **Überschneidung der `touches`:** keine (inhaltlich geprüft, Tabelle „Prüffrage 3“).
- **Top 3:**
  - Welle 0b (D64 bis D66, Migration `AddJobResult`) liegt nur im Arbeitsbaum, die Pläne verlangen sie auf `main` und `git status --porcelain` leer (B-1).
  - Die Locks der `housekeeping`-Schritte gelten nicht bis zum Commit: Der Schritt speichert nicht selbst, der Host committet nach seiner Rückkehr. Ohne `ExecuteDeleteAsync` unter dem Lock kommt der stille Datenverlust aus dem vorigen H-2 zurück (H-1).
  - Ein Wechsel von `RatingCountry` lässt den Rohwert des alten Landes stehen, wenn TMDB für das neue Land keine Freigabe hat oder nicht erreichbar ist (`MetadataRefresher.cs` Z. 251 überschreibt nur mit einem Wert). Dann hat das Item keine Stufe, und mit `UnratedPolicy=Hide` verschwindet es (H-2).

## Prüffrage 1: Status der Befunde des vorigen Reviews

| ID | Status | Fundstelle / Bemerkung |
|---|---|---|
| B-1 Welle 2.0 nicht auf `main` | **teilweise** | Welle 2.0 ist committet (`026a325`, CI-Pipeline vom 2026-11-20 grün). Welle 0b ist es nicht: `git status` zeigt 31 geänderte und 4 neue Dateien (Migrationen `AddJobResult`). Die Regel „`git status --porcelain` leer“ steht jetzt in ROADMAP Z. 18 und in allen drei Plänen › „Gemeinsame Regeln“. Weiter als B-1 unten |
| B-2 Fix-Match ohne API | erledigt | D64; `ItemEndpoints.cs` Z. 62–68, `ItemService.MatchCandidatesAsync` Z. 346–378, `MatchCandidate` Z. 84. Abweichend vom Vorschlag 503 statt 409, durchgängig in D64, ARCHITECTURE Z. 165, OpenAPI Z. 2869, `m1-web-admin.md` Z. 22 |
| B-3 Kein Ort für Zähler | erledigt, **bewusst anders entschieden** | D65: `Job.Result` mit Migration, `IJobContext.SetResult` (`JobContracts.cs` Z. 125–130), `JobResults` Z. 134–152, Scheduler `JobScheduler.cs` Z. 327, `JobView.Result` (`JobViews.cs` Z. 22). Rest: Doc-Kommentar `IHousekeepingStep.cs` Z. 7 ist veraltet (N-1 unten) |
| H-1 Reihenfolge der Kette | erledigt | D66 (1), `m1-nightly.md` Z. 22, DATA_MODEL Z. 166–169, ARCHITECTURE Z. 300 |
| H-2 Locks im `housekeeping` | **teilweise** | D66 (2), `m1-nightly.md` › „Locks“. Offen: Die Locks decken den Commit des Hosts nicht ab (H-1 unten), der Device-Teil „Login legt neues Device an“ fehlt (N-8) |
| H-3 Job-Aufbewahrung gegen D53 | erledigt | D66 (3), DATA_MODEL Z. 161, `m1-nightly.md` Z. 21 und Test in Z. 35 |
| H-4 `RatingCountry` braucht Refresh | erledigt, mit Rest | D66 (4), DATA_MODEL Z. 203, `m1-age.md` Z. 19. Der Rest ist ein neuer Befund: H-2 unten |
| H-5 `touches` von `m1-age` | erledigt | `MetadataRefreshJob.cs` in `touches`, `ISecurityAudit.cs` braucht der Plan nicht mehr (Welle 0b), `ItemVisibilityTests` „Liste nicht erweitern“ (`m1-age.md` Z. 25). Dazu passt der Item-Teil des Caches nur über `VisibleItemsFor` (M-3 unten) |
| H-6 E2E ohne Medienordner | erledigt, mit Rest | D66 (9), `m1-web-admin.md` Z. 31, `.gitlab-ci.yml` in `touches`. Leere `.mkv` reichen: `IMediaProbe.cs` Z. 8 („Der Scan legt sie trotzdem an“), `LibraryScanner.cs` Z. 337/494 mit `probed = null`. Rest: Wie der Test den lokalen Pfad erfährt (M-2), Besitzer bei `docker cp` (N-9) |
| H-7 Audit `MaxAge`/Zugriff | erledigt | `ISecurityAudit.cs` Z. 33–37, `LibraryAccessService.cs` Z. 45–52, DATA_MODEL Z. 173, D66 (6), `m1-age.md` Z. 19 |
| M-1 `rating_country_*` | erledigt | `libraries.json` (de/en) Z. 37, `m1-age.md` Z. 19 und 40. Neuer Rest: Altbestand an Bibliotheken (M-1 unten) |
| M-2 `PATCH maxAge` zurücksetzen | erledigt | D66 (5) `clearMaxAge`, ARCHITECTURE Z. 173, `m1-age.md` Z. 19 |
| M-3 Hinweis ausgesetzte Nächte | erledigt | D66 (1), DATA_MODEL Z. 168, `jobs.json` `errors.nightly.housekeeping_skipped`. Rest zur Zählweise: N-5 |
| M-4 `db-maintenance` | erledigt | DATABASE.md Z. 60, D66 (8), `m1-nightly.md` Z. 23 und `touches` (`Data/Maintenance/`, beide Provider-Dateien) |
| M-5 Item-Cache je Item | erledigt | D66 (7), `m1-age.md` Z. 23 |
| M-6 Codes von `m1-nightly` ohne Text | erledigt | `jobs.json` (de/en): `housekeeping.step_failed`, `db.maintenance_failed`, `nightly.housekeeping_skipped` |
| M-7 Reaktivierung | erledigt | ROADMAP Z. 81 (Welle 2.2) und Z. 91 (neue Checkbox), `m1-age.md` › Offen, `Metadata/CLAUDE.md` › Offen |
| M-8 DATA_MODEL „Der Scan materialisiert“ | erledigt | DATA_MODEL Z. 203. Der Scanner erbt schon (`LibraryScanner.cs` Z. 404 `EffectiveAgeRating = parent?.EffectiveAgeRating`) |
| M-9 Offene Entscheidungen `m1-web-admin` | erledigt | D66 (10), `m1-web-admin.md` Z. 20 und 28 |
| M-10 `Server/CLAUDE.md` | erledigt | in `shared` beider Pläne, je ein eigener Abschnitt |
| N-1 Roadmap-Verknüpfung | erledigt | `m1-nightly` `roadmap` = ROADMAP Z. 86 wörtlich, ROADMAP Z. 87 trägt „(Plan `m1-web-admin`)“, `m1-web-admin.md` › Offen |
| N-2 Verweis „Aufbewahrung“ | erledigt | Plan verweist auf Block `Job`, Zeile `housekeeping` (DATA_MODEL Z. 161 „**Aufbewahrung, vollständig**“) |
| N-3 Timer wartet stundenlang | erledigt | `m1-nightly.md` Z. 22. Je Timer läuft eine eigene Schleife (`TimerScheduler.cs` Z. 60), andere Timer warten also nicht mit. Rest: M-4 |
| N-4 Rohwerte, `R`/`NR` | **teilweise** | `m1-age.md` Z. 32 nennt beide Quellen, die Zuordnung von `R` und `NR` bleibt „im Plan festhalten“. Jetzt gegen TMDB geprüft (N-11) |
| N-5 TMDB-Quellenangabe | erledigt | `m1-web-admin.md` Z. 24 |
| N-6 Starten von Hand | erledigt | `m1-web-admin.md` Z. 21 (`JobKinds.StartableByAdmin`) |
| N-7 `FakeItemVisibilityCache` | erledigt | `m1-age.md` Z. 23: Interface bleibt unverändert |
| N-8 Tests der Provider-Pflege | erledigt | `m1-nightly.md` Z. 35 |
| N-9 „Speicher je User“ | erledigt | `m1-age.md` Z. 23 „Speicher je Item“. Rest in ROADMAP Z. 98 (N-3 unten) |

## Blocker

### B-1: Welle 0b ist nicht auf `main`
- **Where:** `git status` (Arbeitsbaum): `Core/Entities/Job.cs`, `Core/Jobs/JobContracts.cs`, `Core/Security/ISecurityAudit.cs`, `Server/Jobs/*`, `Metadata/Items/ItemService.cs`, Locales, alle Planungsdokumente geändert, `src/Snugshelf.Data.{Postgres,Sqlite}/Migrations/2026112015345{3,4}_AddJobResult*.cs` untracked. Dagegen alle drei Pläne › „Gemeinsame Regeln“: „Basis: Welle 2.0 und Welle 0b auf `main` … `git status --porcelain` im Haupt-Checkout leer“.
- **Finding:** Ein Worktree von `main` hat weder `Job.Result` noch `SetResult`, `match/candidates`, die Audit-Arten oder die Texte in `jobs.json`/`libraries.json`, auf die alle drei Pläne verweisen. Die Migration `AddJobResult` lief noch in keiner Pipeline (`check-migrations.sh`, `test:server:pg18`, `e2e`).
- **Impact:** `m1-nightly` (`SetResult`) und `m1-age` (`UserRestrictionsChanged`, `library.rating_country_unsupported`) bauen nicht. `m1-web-admin` erzeugt `schema.gen.ts` ohne `result` und ohne `listMatchCandidates`.
- **Suggested fix:** `node .claude/verify.js` auf dem Arbeitsbaum, Welle 0b samt dieser Review-Datei committen (sonst ist `git status --porcelain` nicht leer), pushen, Pipeline abwarten. Vorher H-1 und H-2 unten in die Plandateien übernehmen. Die liegen in `.claude/plans/` und damit in `.git/info/exclude`, sie ändern den Commit nicht.

## Hoch

### H-1: Die Locks der `housekeeping`-Schritte gelten nicht bis zum Commit
- **Where:** `m1-nightly.md` › „Locks“ („`IHousekeepingStep` bleibt unverändert, ein Schritt holt seine Locks selbst“); D66 (2); `Data/Lifecycle/IHousekeepingStep.cs` Z. 16–17 („Ein Schritt arbeitet nur im übergebenen Kontext, speichert nicht selbst“); `IAfterCommit.cs` Z. 6 („Bei einem Rollback ruft der Aufrufer `Committed` nicht“); `JobLockKeys.cs` Z. 72–90 (`AcquireAllAsync` wartet ohne Zeitgrenze).
- **Finding:** Der Schritt holt `scan:{lib}` in `RunAsync` und gibt den Lock beim Verlassen frei (`await using`). Der Host ruft `SaveChanges` und `Commit` erst danach auf.
  1. Löscht der Schritt über den Change-Tracker (`db.Genres.RemoveRange(...)`, auch das naheliegende Muster bei „speichert nicht selbst“), läuft der `DELETE` erst nach der Freigabe. Ein `metadata-refresh`, der in diesem Moment ein Item mit diesem `Genre` verknüpft, verliert die Zuordnung still über die Kaskade. Das ist genau der Fall, den H-2 des vorigen Reviews schließen sollte.
  2. Mit `ExecuteDeleteAsync` innerhalb von `RunAsync` sind die Zeilen schon gelöscht (gesperrt, aber noch nicht committet), wenn der Lock frei wird. Ein Refresh in diesem kurzen Fenster scheitert unter Postgres am FK (das Insert wartet auf die Zeilensperre und findet dann keine Zeile mehr) bzw. unter SQLite an `SQLITE_BUSY_SNAPSHOT`. `MetadataRefreshJob.cs` Z. 92–96 wiederholt bei `DbUpdateException` einmal mit frischem Kontext und legt die Stammzeile neu an. Es geht also nichts still verloren.
  3. „`AcquireAllAsync` mit kurzer Wartezeit“ geht nur über ein eigenes `CancellationTokenSource` mit Zeitgrenze. Dessen `OperationCanceledException` fängt `JobScheduler.cs` Z. 295 nicht (nur `when stoppingToken.IsCancellationRequested`), der Job endete als `Failed` mit `jobs.unexpected_error` statt mit `<schritt>.skipped`.
- **Impact:** Bei Variante 1 verlieren Items still Genre-, Tag-, Credit- und Sammlungs-Zuordnungen (bzw. Grabsteine gegen einen Scan). Bei Punkt 3 scheitert der Job statt auszusetzen.
- **Suggested fix:** In `m1-nightly.md` › „Locks“ ergänzen (ohne Vertragsänderung):
  > „Schritte mit Lock löschen innerhalb des Locks per `ExecuteDeleteAsync` (mengenbasiert, Bedingung `NOT EXISTS` im selben Statement), nie über den Change-Tracker. Damit sind die Zeilen vor der Freigabe gelöscht und gesperrt; ein Refresh im Fenster bis zum Commit scheitert am FK und wiederholt einmal (`MetadataRefreshJob`, Retry bei `DbUpdateException`). Die kurze Wartezeit ist ein eigenes `CancellationTokenSource` (z. B. 5 s), dessen `OperationCanceledException` der Schritt selbst fängt und als `<schritt>.skipped` zählt. Test je Provider: Stammzeilen-Schritt und Refresh verknüpfen dasselbe Genre parallel → die Zuordnung existiert danach (wie Fertig-Kriterium Z. 35), und ein belegter Lock ergibt `Succeeded` mit `…skipped = 1`.“

  Die Alternative (Lock bis nach dem Commit halten, z. B. `HousekeepingStepResult.Hold : IAsyncDisposable?`, vom Host nach Commit **oder** Rollback freigegeben) ändert `Data/Lifecycle` und wäre eine Welle 0b vor dem Start. Empfehlung: die Variante ohne Vertragsänderung.

### H-2: Wechsel von `RatingCountry`: Der Rohwert des alten Landes bleibt stehen
- **Where:** `m1-age.md` Z. 19 („Der Refresh holt die Zertifizierung des neuen Landes. Ohne TMDB (nur NFO) bleibt der Rohwert, die Tabelle des neuen Landes bewertet ihn“); D66 (4); `Metadata/Providers/TmdbClient.cs` Z. 136, 248–256 (nur die Freigabe des Landes der Bibliothek, sonst `null`); `Metadata/Refresh/MetadataRefresher.cs` Z. 251–252 (`if (Free(ContentRating) && Clip(record.ContentRating, 64) is { } contentRating) item.ContentRating = contentRating;` überschreibt nur mit einem Wert); `MetadataRefreshJob.cs` Z. 114 (bei Ausfall von TMDB: „local metadata was kept“).
- **Finding:** Der Refresh nach einem Wechsel US → DE überschreibt `ContentRating` nur, wenn TMDB für DE eine Freigabe liefert. Das fehlt für viele Titel, ebenso bei einem Ausfall von TMDB oder ohne Key. Dann bleibt `PG-13` stehen, die DE-Tabelle kennt den Wert nicht, das Item hat keine Stufe. Gleiches gilt für NFO-`mpaa` ohne Länderpräfix (`Rated PG-13`) in einer DE-Bibliothek: Das Fertig-Kriterium Z. 32 verlangt die Zuordnung, sagt aber nicht, welche Tabelle sie trägt. Die `AdminNotice` meldet das, verhindert aber nicht, dass die Items für User mit `MaxAge` und `UnratedPolicy=Hide` (Standard) verschwinden. Damit bleibt H-4 des vorigen Reviews für die Fälle ohne neue Freigabe offen.
- **Impact:** Nach einem Länderwechsel fehlt für Kinder-Accounts ein Großteil der Bibliothek, bis zu jedem einzelnen Titel ohne DE-Freigabe bei TMDB.
- **Suggested fix:** Den Rohwert mit Land speichern, so wie Kodi-NFOs es schon tun (`DE:FSK 12`):
  - `TmdbClient` liefert `ContentRating` als `"<CC>:<Wert>"` (z. B. `US:PG-13`). Die Datei steht in keinem `touches` und kommt in die `touches` von `m1-age`, vor dem `claim` per `plan-cli.js set m1-age touches …`.
  - Die Tabelle bewertet einen Rohwert mit Präfix über die Tabelle des Präfix-Landes, einen ohne Präfix über die Tabelle des Bibliothekslandes, danach über eine kleine Alias-Liste (`Rated PG-13` → US, `FSK 12` → DE).
  - Ein Wechsel von `RatingCountry` stellt weiter den Refresh ein (holt, wenn vorhanden, die Freigabe des neuen Landes), aber ein alter Wert ergibt dann immer noch eine Stufe.
  - Die `AdminNotice` zählt nur noch Rohwerte, die keine Tabelle kennt.

  Plantext in `m1-age.md` Z. 19 entsprechend, Test: Wechsel US → DE, TMDB-Fake ohne DE-Freigabe → `AgeRating` bleibt aus `US:PG-13` (12), Item für `MaxAge=12` sichtbar. Ein Satz in DATA_MODEL „Altersfreigabe“ (Rohwert mit Länderpräfix).

## Mittel

### M-1: Altbestand: Bibliotheken mit einem Land ohne Tabelle lassen sich nicht mehr bearbeiten
- **Where:** `Server/Libraries/LibraryService.cs` Z. 298 (`var country = (input.RatingCountry ?? (isNew ? "US" : library.RatingCountry))…`, geprüft wird bei jedem `PUT`); `m1-age.md` Z. 19 („`POST`/`PUT /libraries` lehnen ein Land ohne Tabelle … ab“); `m1-web-admin.md` Z. 28 („bei leerer Liste nur Anzeige des aktuellen Werts“).
- **Finding:** Bis `m1-age` nimmt die API jeden ISO-Code an (z. B. `AT`). Wird die neue Prüfung in `ApplyAsync` an derselben Stelle eingebaut, scheitert danach jedes `PUT` einer solchen Bibliothek (auch ein reiner Ordnerwechsel) mit `library.rating_country_unsupported`. In der WebUI setzt ein `<select>` mit nicht-leerer Liste, die den aktuellen Wert nicht enthält, beim Speichern still das erste Land.
- **Suggested fix:** `m1-age.md`: „Abgelehnt wird nur ein **gesendetes** Land ohne Tabelle (`input.RatingCountry` gesetzt und ≠ bisheriger Wert); ein gespeichertes Land ohne Tabelle bleibt erhalten, seine Items bekommen keine Stufe, eine `AdminNotice` (Scope = Bibliothek) nennt das.“ `m1-web-admin.md` Z. 28: „Fehlt der aktuelle Wert in der Liste, steht er als zusätzliche Option (markiert als ‚ohne Tabelle‘) in der Auswahl; `ratingCountry` wird nur gesendet, wenn der Admin ihn geändert hat.“

### M-2: E2E: Der lokale Medienpfad erreicht den Test nicht, `playwright.config.ts` fehlt in `touches`
- **Where:** `m1-web-admin.md` Z. 31 („lokal von `e2e/serve.mjs` in den Temp-Ordner kopiert … Pfad im Test aus `E2E_MEDIA_PATH`“); `web/e2e/serve.mjs` Z. 18 (`mkdtempSync` im Server-Prozess, Pfad nur dort bekannt); `web/playwright.config.ts` (startet `serve.mjs` als `webServer`, nicht in `touches`); `.gitlab-ci.yml` Z. 360–362 (Runner ohne `E2E_MEDIA_PATH`).
- **Finding:** Den Temp-Ordner legt `serve.mjs` im Kindprozess an, die Testprozesse erfahren seinen Pfad nicht. Setzt ihn `verify.js`, liegt die Änderung in `.claude/verify.js` (nicht in `touches`).
- **Suggested fix:** `web/playwright.config.ts` in die `touches` von `m1-web-admin` (kein anderer Plan nennt die Datei). Plantext: „`playwright.config.ts` legt ohne `E2E_MEDIA_PATH` einen Temp-Ordner an, kopiert `e2e/fixtures/media/` hinein und setzt `process.env.E2E_MEDIA_PATH` (erben `webServer` und Worker); beide Läufe teilen ihn (getrennte DBs, kein `folder_overlap`). In der CI: `docker cp` nach `/media` in beide App-Container vor `npx playwright test`, Runner mit `-e E2E_MEDIA_PATH=/media`.“

### M-3: Item-Teil des Caches: Er darf nur über `VisibleItemsFor` lesen, sonst wird `ItemVisibilityTests` rot
- **Where:** `m1-age.md` Z. 23 (Item-Teil als „eigene Klasse in `ItemVisibilityCache.cs`“) und Z. 25 („Liste nicht erweitern“); `ItemVisibilityTests.cs` Z. 12–22 (`ItemVisibilityCache` steht nicht auf der Liste, die Testdatei nicht in `touches`); `VisibleItems.cs` Z. 26 (filtert `RemovedAt` und `DeletingAt` auch für Admins); `ItemVisibilityCache.cs` Z. 80–87 (`InvalidateAll` leert heute nur die User-Sicht).
- **Finding:** Der Item-Teil braucht je Item `LibraryId` und `EffectiveAgeRating`, dazu `Hidden` aus `RemovedAt`/`DeletingAt`. Liest die neue Klasse dafür `db.Items`, findet der Scanner sie. Der Plan sagt nicht, wie es ohne direkten Zugriff geht.
- **Suggested fix:** `m1-age.md` Z. 23 ergänzen: „Der Item-Teil liest über `db.VisibleItemsFor(ItemViewer.Admin(…))` (Admins sehen keine entfernten Items und keine Bibliotheken im Löschen, also gilt ‚nicht gefunden‘ = `Hidden`), damit bleibt `ItemVisibilityTests` unverändert. `InvalidateAll` und `InvalidateItems` verwerfen auch den Item-Teil (mit Zähler wie bei `Store`, D45-Muster: kein Schreiben nach einem Verwerfen während des Lesens).“

### M-4: Kette: Das Ende eines Glieds kann vor dem Abo eintreffen
- **Where:** `m1-nightly.md` Z. 22 („Der Timer stellt nur ein und wartet über `JobChanged` (Abo am `IEventBus`)“); `JobScheduler.cs` Z. 141 und 334 (`Publish` synchron, kein Puffer).
- **Finding:** Wer erst nach `EnqueueAsync` abonniert, verpasst ein Glied, das schneller endet (z. B. `db-maintenance` auf einer kleinen SQLite-DB oder `jobs.no_handler`), und die Kette wartet bis zum Herunterfahren. Offen ist auch, wie lange die Kette auf ein Glied wartet und ob ein `Failed`-`housekeeping` die folgenden Glieder anhält (D57 regelt nur `backup`).
- **Suggested fix:** Plantext: „Abo vor `EnqueueAsync`, nach dem Einstellen einmal den Zustand der Job-Zeile lesen (verpasstes Ende). Ein gescheitertes Glied außer `backup` hält die Kette nicht an. Beim Herunterfahren endet die Kette ohne Nachlauf (D57). Test: Glied, das vor dem Abo endet → Kette läuft weiter.“

## Niedrig

- **N-1 (Widerspruch D65):** `Data/Lifecycle/IHousekeepingStep.cs` Z. 7 sagt noch „(Log, `Job` hat kein Ergebnisfeld)“, Z. 23 „Name der Zähler im Log“. Vorschlag (im Commit von Welle 0b, Datei in keinem `touches`): „`Deleted` zählt die Zeilen (`Job.Result` unter `Name`, D65, und Log)“.
- **N-2 (Schlüssel in `Job.Result`):** `m1-nightly.md` zählt unter `Name` (z. B. `genres`) **und** `<schritt>.skipped` (`genres.skipped`). In i18next mit Punkt als Trenner sind `jobs.result.genres` (Text) und `jobs.result.genres.skipped` (Objekt) nicht beide möglich (`m1-web-admin.md` Z. 21). Vorschlag: `<schritt>-skipped` (kebab-case nach D65) in `m1-nightly.md`.
- **N-3 (ROADMAP Z. 98):** „Speicher des `VisibleItemsFor`-Caches von `/images` (50.000 Items × N User)“ widerspricht D66 (7) (je Item). Vorschlag: „(50.000 Items, je Item ein Eintrag)“.
- **N-4 (D65 „auch bei `Interrupted`“):** Gilt nur beim Herunterfahren. Nach einem Absturz setzt Startschritt 10 `Running` → `Interrupted` (`jobs.restarted`), die Zähler im Speicher sind weg. Satz in DATA_MODEL Z. 148 ergänzen: „nach einem Absturz leer“.
- **N-5 (Zählweise `nightly.housekeeping_skipped`):** `AdminNoticeService.cs` Z. 42–47 erhöht `Count` bei jedem Auftreten und setzt ihn nie zurück, auch nicht beim Bestätigen. „Ab `Count >= 7`“ heißt also 7 ausgesetzte Nächte insgesamt, nicht in Folge. Für die Severity muss die Kette `Count` vorher lesen. Im Plan festlegen (Empfehlung: insgesamt, Text sagt „seit <CreatedAt>“).
- **N-6 (Invite `maxAge`):** `UserAdminService.InviteAsync` Z. 84 nimmt 0 bis 99, `PATCH` nach D66 (5) nur 0/6/12/16/18. In `m1-age` angleichen (Datei in `touches`), Test.
- **N-7 (`metadata.provider_unavailable` als Fehler):** D64 fasst „kein Key“ und „Ausfall“ in einem Code zusammen, der Text in `metadata.json` sagt „nicht erreichbar“. Ohne Key ist das für den Admin irreführend. `m1-web-admin` kann im Rückfall-Dialog einen Hinweis auf `Metadata:TmdbApiKey` zeigen. Optional später ein eigener Code.
- **N-8 (Device-Schritt, Rest H-2 alt):** Ein Login mit `deviceId` eines Devices, das der Schritt gerade löscht, scheitert am FK (500). Sehr selten (`LastSeenAt` älter als `Auth:RefreshDays`). Vorschlag aus dem vorigen Review übernehmen oder bewusst in M3 schieben (Plan › Offen).
- **N-9 (`docker cp`):** Kopierte Dateien gehören im Container root (ohne `-a`). Für den Scan reicht Lesen (644/755). „Besitzer 1000“ in `m1-web-admin.md` Z. 31 streichen oder `docker exec -u 0 … chown -R 1000:1000 /media` nennen.
- **N-10 (`web/CLAUDE.md` veraltet):** › Bausteine „Texte in `src/i18n/locales/{de,en}.json`“ widerspricht › Bereiche (`<sprache>/<bereich>.json`). `m1-web-admin` hat die Datei in `touches` und kann die Zeile richtigstellen.
- **N-11 (Zuordnung `R`/`NR`, gegen TMDB geprüft):** `GET /3/certification/movie/list` liefert für US `NR` („No rating information“, order 0), `G`, `PG`, `PG-13`, `R` (unter 17 nur mit Begleitung), `NC-17`; DE `0`/`6`/`12`/`16`/`18`; GB `U`, `PG`, `12A`, `12`, `15`, `18`, `R18`. Vorschlag für den Plan: `NR` → keine Stufe; Regel „Mindestalter der Quelle, auf die nächste Stufe aufgerundet“ (`R` → 18, `PG-13` → 16 oder bewusst 12, `15` → 16, `12A` → 12). Die Entscheidung je Wert gehört in die Tabellendatei mit Quelle.
- **N-12 (Zugriff pro User auf der Bibliotheks-Seite):** `PUT /users/{id}/libraries` ersetzt die ganze Liste eines Users. Die Matrix braucht ein `GET` je User, zwei Admins überschreiben sich gegenseitig (kein `Version`). Für M1 hinnehmbar. Im Plan: Admins als „sieht alles“ ohne Häkchen anzeigen, vor dem `PUT` frisch lesen.

## Prüffrage 2: Neue Widersprüche durch D64 bis D66

| Thema | A | B | Befund |
|---|---|---|---|
| Ergebnisfeld | D65, `Job.cs` Z. 38–42 | `IHousekeepingStep.cs` Z. 7 | N-1 |
| Locks bis zum Commit | D66 (2), `m1-nightly.md` › Locks | `IHousekeepingStep.cs` Z. 16 (speichert nicht selbst) | H-1 |
| Neubewertung nach Länderwechsel | D66 (4), `m1-age.md` Z. 19 | `MetadataRefresher.cs` Z. 251, `TmdbClient.cs` Z. 248–256 | H-2 |
| Prüfung des Landes | D66 (4) („`PUT` lehnt … ab“) | `LibraryService.cs` Z. 298 (prüft auch das gespeicherte) | M-1 |
| Cache je Item | D66 (7) | ROADMAP Z. 98 („× N User“) | N-3 |
| `Interrupted` | D65 („auch bei `Interrupted`“) | Startschritt 10 nach Absturz | N-4 |
| `maxAge`-Werte | D66 (5) (0/6/12/16/18) | `UserAdminService.cs` Z. 84 (0 bis 99) | N-6 |
| Fehlercode TMDB | D64 (503, ein Code für zwei Ursachen) | `metadata.json` („nicht erreichbar“) | N-7 |
| Kandidat übernehmen | `MatchCandidate(Provider, Id)` | `ItemMatchInput(Provider, Value)` | kein Widerspruch: `id` → `value`, so in `m1-web-admin.md` Z. 22 und der OpenAPI-Beschreibung |
| `Job.Result`-Länge | `Job.MaxResultLength` 20.000 | `JobResults` (100 × 100 Zeichen) | passt (≈ 12,5k) |
| OpenAPI `JobView.result` | `additionalProperties: integer \| string` (Z. 4620–4626) | D65 (Zähler `long`) | passt, die WebUI muss aber `number \| string` behandeln (Hinweis für `m1-web-admin`) |

## Prüffrage 3: `touches`/`shared`

| Prüfung | Ergebnis |
|---|---|
| Überschneidung `touches` | keine. `m1-age` × `m1-nightly` in `src/Snugshelf.Metadata/` dateigenau getrennt (`AgeRatings/`, `Refresh/*`, `Items/ItemService.cs`, `Images/ImageService.cs` gegen `Housekeeping/`). `tests/`: `m1-age` Core.Tests, Metadata.Tests, IntegrationTests `Libraries/`, `Metadata/`, `Users/UserAdminTests.cs`; `m1-nightly` IntegrationTests `Housekeeping/`, `Jobs/`; `m1-web-admin` nur `web/` und `.gitlab-ci.yml` |
| Fehlende Dateien `m1-age` | `src/Snugshelf.Metadata/Providers/TmdbClient.cs`, falls H-2 so umgesetzt wird (sonst keine). `ItemVisibilityTests.cs` nur, wenn M-3 nicht befolgt wird. `UserView`/`UserPatchRequest` liegen in `touches` (`UserAdminService.cs`, `UserEndpoints.cs`). `SetupTests.cs` liest `UserView` nur per JSON, zusätzliche Felder brechen ihn nicht. `EventHubTests.cs` Z. 230–238 bleibt grün (`MaxAge = null`) |
| Fehlende Dateien `m1-web-admin` | `web/playwright.config.ts` (M-2). `web/src/api/client.ts` nur, falls neue Typ-Aliase dort statt in den Seiten entstehen sollen: dann in `touches` (kein anderer Plan nennt sie) oder die Aliase in der eigenen Seite. Seiten-Tests (`web/src/pages/*.test.tsx`) bräuchten eigene Einträge, besser unter `web/src/ui/` oder `web/e2e/` bleiben |
| Fehlende Dateien `m1-nightly` | keine. `IDatabaseProvider` hat nur die zwei Umsetzungen (beide in `touches`), `DbCommand.cs` nimmt nur die Fabrik. `CreateMaintenance()` wird direkt aufgerufen wie `CreateBackup()` (`BackupService.cs` Z. 44), also keine Registrierung in `DatabaseProviders` nötig |
| `shared` | `MetadataModule.cs`, `Metadata/CLAUDE.md`, `Server/CLAUDE.md` je zwei Pläne, je eine einsortierte Zeile bzw. eigener Abschnitt: ok. `openapi.json`/`schema.gen.ts`: ändern tatsächlich nur `m1-age` (`PATCH /users`, `UserView`); bei `m1-nightly` schadet der Eintrag nicht |
| Dateien aus Welle 0b in fremden `touches` | `jobs.json`/`libraries.json` (Welle 0b) gehören `m1-web-admin`, `JobSchedulerTests.cs` liegt in `IntegrationTests/Jobs/` von `m1-nightly`, `LibraryTests.cs`/`MetadataTests.cs` in `touches` von `m1-age`. Unkritisch, sobald B-1 erledigt ist |
| Engpass „nur ergänzen“ | eingehalten. `m1-age` ändert das Verhalten von `ItemViewer.CanSee`/`VisibleItemsFor` (in `touches`, Vertrag aus Welle 2.0 sieht genau das vor) |

## Prüffrage 4: Blockiert noch etwas den parallelen Start?

| Punkt | Blockiert? | Was vor dem `claim` |
|---|---|---|
| B-1 Welle 0b nicht auf `main` | **ja** | verify, Commit (inkl. dieser Datei), Pipeline grün |
| H-1 Locks bis zum Commit | nein, wenn die Variante ohne Vertragsänderung gewählt wird | Absatz in `m1-nightly.md` › Locks |
| H-2 Rohwert nach Länderwechsel | nein | Plantext `m1-age.md` Z. 19, `TmdbClient.cs` in `touches` per `plan-cli.js set` |
| M-2 `playwright.config.ts` | nein | `touches` von `m1-web-admin` ergänzen (sonst sperrt `plan-guard` die Datei) |
| M-1, M-3, M-4 | nein | Plantext |
| N-1 | nein | Doc-Kommentar im Commit von Welle 0b mitnehmen |

Merge-Reihenfolge wie im vorigen Review (`m1-nightly`, `m1-web-admin`, `m1-age`), danach das E2E „Bibliothek anlegen“ mit echter Länderliste laufen lassen (M-1: aktuelle Auswahl `US`).

## Untested assumptions

| Aussage | Fundstelle | Beleg |
|---|---|---|
| „leere `.mkv` reichen: ein gescheitertes ffprobe legt das Item ohne Streams an“ | D66 (9), `m1-web-admin.md` Z. 31 | am Code bestätigt (`IMediaProbe.cs` Z. 8, `LibraryScanner.cs` Z. 337/496, Discovery ohne Mindestgröße). Am Image einmal von Hand gegenprüfen (jellyfin-ffprobe mit Datei der Größe 0 → Exit ≠ 0, kein Hänger bis zum Timeout) |
| „`AcquireAllAsync` mit kurzer Wartezeit“ | D66 (2) | es gibt keine Überladung mit Zeitgrenze, siehe H-1 Punkt 3 |
| „`InvalidateAll` reicht“ (Löschen/Zurückholen einer Bibliothek) | `m1-age.md` Z. 23 | stimmt nur, wenn `InvalidateAll` auch den Item-Teil leert (M-3) |
| Kein Vorrat an `Queued` in der Kette | DATA_MODEL Z. 167 | ein Neustart, während ein Glied `Queued` ist, nimmt es per Startschritt 15 wieder auf (harmlos, aber gegen „Kette dieser Nacht läuft nicht nach“). Im Test der Kette mit abdecken |

## Terminology drift

Keine neue. `Job.Result` heißt in den Dokumenten einheitlich „Zähler des Laufs“, `Hidden` (D66 (7)) ist neu und nur im Cache gebraucht.

## Suggestions (non-blocking)

- Die Planänderungen (H-1, H-2, M-1 bis M-4, N-2, N-5, N-6, N-11) in einem Durchgang in die drei Plandateien schreiben, dann `plan-cli.js conflicts` erneut.
- `m1-age`: Für den Länderwechsel-Test einen TMDB-Fake mit fehlender DE-Freigabe und einen mit Ausfall (beides H-2).
- `m1-nightly`: Die Log-Zeile je Lauf aus denselben Zählern wie `SetResult` erzeugen (kein zweites Zählen).

## Scope of this review

- Documents read: 3 Pläne, voriges Review, OPEN_QUESTIONS D62 bis D66, DATA_MODEL (Z. 140–209), DATABASE (Z. 48–61), ARCHITECTURE (Z. 165, 172–173, 183, 300, 318), ROADMAP (Z. 1–100), Root- und drei Bereichs-`CLAUDE.md`, rund 35 Code-, Test-, Locale- und CI-Dateien (oben).
- Documents explicitly skipped: DEPLOYMENT, PLAYBACK, DELETION_RULES, IMPORT (ohne Bezug zu Welle 2.1); `git diff` (keine Shell im Agenten, stattdessen die geänderten Dateien direkt gelesen).
- Web: `developer.themoviedb.org/reference/certification-movie-list` (N-11).
- Confidence: Prüffrage 1 und 3 hoch (am Code). H-1 hoch für den Ablauf (Freigabe vor dem Commit folgt aus dem Vertrag, Retry am Code belegt), mittel für das genaue Verhalten unter SQLite (`BUSY_SNAPSHOT` als `DbUpdateException`, nicht per Test). H-2 hoch (Überschreiben nur mit Wert am Code belegt, fehlende DE-Freigaben bei TMDB sind häufig, aber nicht gezählt). N-9 mittel (`docker cp`-Besitz aus der Docker-Doku, nicht in dieser CI geprüft).
