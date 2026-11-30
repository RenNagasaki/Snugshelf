# Review M4 Welle 1: Pläne `m4-rules`, `m4-candidates`, `m4-actions`, `m4-arr-delete` (2026-11-25)

**Geprüft:** `.claude/plans/m4-rules.md`, `.claude/plans/m4-candidates.md`, `.claude/plans/m4-actions.md`, `.claude/plans/m4-arr-delete.md`
gegen `docs/ROADMAP.md` („Paralleles Arbeiten (Wellen)“ samt Engpass-Tabelle, „M4“ mit Welle 0a bis 0c und Checkboxen),
`docs/features/DELETION_RULES.md` (komplett, besonders §Tests), `docs/OPEN_QUESTIONS.md` D19, D20, D21, D27, D30, D52 bis D54,
D62, D102, D105 bis D107, `src/Snugshelf.Cleanup/CLAUDE.md`, `src/Snugshelf.Integrations/CLAUDE.md`, `src/Snugshelf.Import/CLAUDE.md`,
`src/Snugshelf.Server/Jobs/CLAUDE.md` und den Code der Welle 0 auf `main` (`e25db72`): `src/Snugshelf.Cleanup/**`
(`CleanupModule`, `Actions/CleanupActionContracts.cs`, `LibraryPathGuard.cs`, `CleanupScanRequests.cs`, `Runs/CleanupRunJobHandler.cs`,
`Runs/CleanupLifecycle.cs`, `Api/CleanupViews.cs`, `Api/CleanupQueries.cs`, die vier Modul-Dateien), `Core/Cleanup/CleanupContracts.cs`,
`Core/Entities/Cleanup.cs`, `Data/Cleanup/{CleanupCandidates,CleanupFileRemovals,CleanupRuleTransitions}.cs`,
`Core/Integrations/IArrClient.cs`, `Integrations/Arr/{ArrClient,ArrApi}.cs`, `Core/Import/ImportContracts.cs` (`IHistorySync`),
`Import/Sync/HistorySync.cs`, `Server/Api/{CleanupRule,CleanupRun,CleanupCandidate,Keep,Trash}Endpoints.cs`,
`Server/Jobs/JobScheduler.cs` (Endzustand eines Jobs), `Server/Jobs/Nightly/NightlyChain.cs`, `Core/Data/JobLockKeys.cs`,
`Data/Home/IHomeHub.cs`, `Data/Items/VisibleItems.cs`, `tests/Snugshelf.ArchitectureTests/{ItemVisibilityTests,ItemQueryScanner,Layering}.cs`,
`tests/Snugshelf.IntegrationTests/Cleanup/CleanupApiTests.cs`, `tests/Snugshelf.IntegrationTests/Arr/ArrTests.cs`.
Vorbild: `docs/reviews/2026-11-24-m35-welle1-plans.md`.

**Stufen:** **B** = Blocker: braucht eine kurze serielle Welle 0b auf `main` vor dem Start (Vertrag fehlt oder zwei Pläne
müssten dieselbe Stelle ändern). **H** = Hoch: vor dem `claim` im Plantext klären, sonst falsches Verhalten oder rotes
`verify.js` nach dem Merge. **M** = Mittel: im Plan klären, Folge begrenzt. **N** = Niedrig: Klarstellung.

## Kurzfassung

- **Urteil: noch nicht bereit (not-ready).** Der Zuschnitt trägt (`touches` disjunkt, je Plan eine Modul-Methode, eine
  Endpunkt-Datei), aber zwischen Lauf und Aktionen fehlen drei Verträge, `IArrClient` reicht für zwei Pläne nicht, und eine
  Welle-0-Testmethode zwingt drei Pläne in dieselben vier Zeilen.
- **Zählung:** 5 B, 9 H, 14 M, 9 N.
- **Antworten auf die Prüffragen:**
  1. **Fehlende Verträge:** Der Verdacht B-1 trifft zu. Das Gerüst `CleanupRunJobHandler` arbeitet `ArrUnmonitorPending`
     entgegen ROADMAP Z. 295 („Gerüst, das … zuerst `ArrUnmonitorPending` abarbeitet“) gar nicht ab, und es gibt keine
     Schnittstelle dafür. Dazu kommen B-2 (Schritt-Ergebnis trägt weder die Unmonitor-Pflicht für `RecordAsync` noch
     „Unmonitor erledigt“ noch Papierkorb-Zeilen), B-3 (`IArrClient` liefert keine Episoden-IDs und keine Liste je Instanz,
     beides brauchen `m4-rules` und `m4-arr-delete`) und B-5 (Lösch-Audit ohne Kandidat). Dieselbe Stelle in zwei Plänen:
     `CleanupApiTests.cs` Z. 102 bis 105 (B-4, drei Pläne), `CleanupAudit.Add` (B-5, drei Pläne), `CleanupActionContracts.cs`
     (B-2, zwei Pläne).
  2. **R-M7 ist nicht umgesetzt.** `ItemVisibilityTests.AllowedDirectReaders` enthält aus M4 nur `Data.Cleanup.ItemHierarchy`
     und `Data.Cleanup.KeepExportPart`, keine Klasse aus `Snugshelf.Cleanup`. „Jeder Plan hängt eine Zeile an“ funktioniert
     technisch (Konflikt beim Merge, beide Seiten übernehmen), widerspricht aber dem Beschluss R-M7 und dem Vorbild M3.5 0b
     H-8, und ohne festgelegte Klassennamen weiß kein Plan, welche Zeile die anderen eintragen. Da für B-1 bis B-5 ohnehin eine
     Welle 0b nötig ist, holt sie das nach (H-1).
  3. **`touches`/`shared`:** keine Präfix-Überschneidung. Es fehlen `tests/Snugshelf.IntegrationTests/Cleanup/CleanupApiTests.cs`
     (drei Pläne, B-4), `tests/Snugshelf.IntegrationTests/Arr/ArrTests.cs` (`m4-arr-delete`, H-8) und ein Ort für die
     Client-Tests der schreibenden `IArrClient`-Methoden (N-3). `web/src/i18n/locales/*/cleanup.json` steht in jedem `shared`,
     obwohl die gemeinsame Regel das Schreiben verbietet (N-4).
  4. **Zuständigkeiten:** Mount-Check im Lauf gehört `m4-candidates`, je Datei `m4-actions`, das Häkchen „Sicherheitsnetze“
     deckt aber Teile aller vier Pläne (M-10). Teil-Scan: Lauf (`m4-candidates`), Restore (`m4-actions`), passt. NotifyOnly
     nach `DeleteAt` ist nicht umsetzbar wie vorgeschlagen (H-3). Lösch-Audit: B-5. Restore-Nachlauf-Test und
     „Unmonitor vor der Freigabe“ ohne Besitzer (M-11). Vorlagen-Route: als Ausnahme vertretbar (M-9). disarm-Grund:
     `ToDryRunAsync` verlangt einen Grund und legt immer einen Hinweis an (M-4). `TrashEntry` vs. Schritt: H-7. Limits nach
     `approve`: H-5. Keep-Serialisierung: Raw SQL ist in `Snugshelf.Cleanup` verboten (M-1).
  5. **Widersprüche:** D21-Warten: Plan und ROADMAP holen `import-source:{id}` selbst, `IHistorySync` holt denselben Lock
     schon intern und wartet selbst (H-2). D106 (2), D106 (6) und D20 halten die Pläne ein. D62: eingehalten, außer dem
     offenen Sperrmechanismus beim Behalten (M-1). D106 (4): `ReleaseAsync(…, rule)` im Lauf gibt einen Kandidaten frei, den
     eine andere scharfe Regel noch hält (H-9). „Nie kopieren“ (DELETION_RULES §Aktionen) ist mit `File.Move` nicht erfüllbar
     (H-7).
  6. **Testbarkeit allein / Merge:** Jeder Plan ist mit Fakes allein testbar, außer: `m4-rules` testet `arm` gegen einen
     Platzhalter, den `m4-actions`/`m4-arr-delete` vorher ersetzen (M-6); `m4-arr-delete` und `m4-actions` müssen die
     Schritt-Schleife des Laufs im Test nachbauen (B-2). Merge-Reihenfolge `m4-arr-delete` → `m4-actions` → `m4-rules` →
     `m4-candidates` passt. Häkchen: zwei Checkboxen umfassen Teile mehrerer Pläne (M-10).
  7. **Fehlercodes:** `item.not_found` (Core `MetadataContracts`) und `item.conflict` (`ItemService.ConflictCode` in
     `Snugshelf.Metadata`, für `Cleanup` nicht erreichbar) fehlen in der Regel „nur `CleanupErrors`“ (M-7). Es fehlen Codes für
     „Datei ließ sich nicht löschen/verschieben (Rechte)“ und „Papierkorb nicht anlegbar“ (N-6), ein Freigabegrund für
     NotifyOnly (H-3) und ggf. ein DryRun-Grund für `disarm` (M-4). `cleanup.run_paused` existiert, `m4-rules` nennt ihn nicht (M-5).
- **Die drei wichtigsten Befunde:**
  - B-2: Zwischen Lauf und Aktion fehlt, was in die Transaktion des Schritts gehört. `ICleanupFileRemovals.RecordAsync`
    braucht die `ArrUnmonitorPending`-Zeile, die nur `DeleteViaArr` kennt, aufgerufen wird es aber vom Lauf.
  - B-3: `inArrMonitored` für Episoden/Staffeln (`m4-rules`) und `SetEpisodesMonitoredAsync` (`m4-arr-delete`) brauchen
    *arr-Episoden-IDs, `IArrClient` liefert keine; `ArrClient.cs` liegt nur in den `touches` von `m4-arr-delete`.
  - H-7: `File.Move` fällt unter .NET auf Unix bei EXDEV auf Kopieren + Löschen zurück (beide Überladungen), und `rename`
     überschreibt ein vorhandenes Ziel. Der Papierkorb würde genau das tun, was DELETION_RULES verbietet.

## Blocker (Welle 0b)

### B-1: Kein Vertrag für das Abarbeiten von `ArrUnmonitorPending`
- **Plan:** `m4-candidates` (ruft), `m4-arr-delete` (setzt um).
- **Ort:** `m4-candidates` › Ziel 1 und › Offen; `m4-arr-delete` › „Offene Unmonitors“; `Runs/CleanupRunJobHandler.cs`
  (Gerüst ohne Abarbeitung); ROADMAP Z. 295 („Gerüst, das … zuerst `ArrUnmonitorPending` abarbeitet (Platzhalter bis
  `m4-arr-delete`)“), D105 (2), D106 (3).
- **Problem:** Bestätigt. Es gibt weder Schnittstelle noch Platzhalter. Ohne Vertrag schreibt entweder `m4-candidates` den
  *arr-Teil selbst (fremdes Thema, doppelter Code) oder ruft eine Klasse aus `Actions/DeleteViaArr/` (fremde `touches`,
  verboten laut „Schnittstellen“). Das Gerüst weicht zudem von ROADMAP und `src/Snugshelf.Cleanup/CLAUDE.md` ab.
- **Vorschlag:** Welle 0b legt in `Actions/CleanupActionContracts.cs` an:
  `public interface ICleanupUnmonitors { Task<CleanupUnmonitorOutcome> ProcessPendingAsync(CancellationToken ct); }`,
  `public sealed record CleanupUnmonitorOutcome(int Done, int Failed, int Remaining);` und registriert in `CleanupModule`
  einen Platzhalter `NoCleanupUnmonitors` (tut nichts, `Remaining` = Zeilenzahl). Das Gerüst ruft ihn als ersten Schritt
  (damit Startschritt 12 und Restore-Nachlauf schon heute etwas anstoßen). `m4-arr-delete` registriert die echte Umsetzung
  (`Attempts`, `LastError`, ab 3 Fehlversuchen `cleanup.unmonitor_pending`, Audit `Unmonitored` über B-5), `m4-candidates`
  ruft nur die Schnittstelle und testet mit einem Fake. Kommentar in `CleanupRunJobHandler` und ROADMAP Z. 295 angleichen.

### B-2: Das Schritt-Ergebnis trägt nicht, was der Lauf in derselben Transaktion schreiben muss
- **Plan:** `m4-candidates`, `m4-arr-delete`, `m4-actions`.
- **Ort:** `Actions/CleanupActionContracts.cs` (`CleanupStepResult(NextStep, Deleted, FailedCode, Message)`, `ExecuteStepAsync`
  ohne `SnugshelfDbContext`); `Data/Cleanup/CleanupFileRemovals.cs` (`RecordAsync(db, candidateId, files, ArrUnmonitorPending? unmonitor, …)`);
  `m4-arr-delete` › Automat („Gelungener Unmonitor löscht die zugehörige `ArrUnmonitorPending`-Zeile (angelegt vom Lauf über
  `RecordAsync` …)“); `m4-actions` › MoveToTrash („Je Datei eine `TrashEntry`“, Vorschlag „Zeile vor dem `rename` mit eigenem Speichern“).
- **Problem:** Der Lauf (`m4-candidates`) ruft `RecordAsync` und muss dabei die Unmonitor-Pflicht übergeben (`Kind`,
  `ArrInstanceId`, `ArrIds`). Die kennt nur `DeleteViaArrAction`, und `CleanupStepResult` hat kein Feld dafür. Ebenso fehlt
  „Unmonitor erledigt → Zeile löschen“ und der Ort, an dem `TrashEntry` geschrieben wird. Ohne Vertrag erfindet jeder der drei
  Pläne einen eigenen Weg (eigener Kontext in der Aktion, Felder in `CleanupActionContracts.cs` ergänzen), und
  `m4-actions`/`m4-arr-delete` ergänzen dieselbe Record-Signatur parallel. Zusätzlich müssen beide Aktions-Pläne in ihren
  Tests die Schritt-Schleife des Laufs (Schritt → `AdvanceAsync` → `RecordAsync` → Commit → `CleanupScanRequests`) nachbauen,
  die erst `m4-candidates` schreibt (dreimal derselbe Code, Testfall „Abbruch nach `DELETE episodefile` → Fortsetzen“ ist sonst
  nicht ehrlich prüfbar).
- **Vorschlag:** Welle 0b erweitert `CleanupStepResult` um
  `ArrUnmonitorPending? Unmonitor = null` (erste Löschung: der Lauf reicht es an `RecordAsync`),
  `bool UnmonitorDone = false` (der Lauf löscht die Zeile des Kandidaten in derselben Transaktion) und
  `IReadOnlyList<TrashEntry> TrashEntries = []` (der Lauf fügt sie in derselben Transaktion ein), und legt die Schleife eines
  Kandidaten als eine Stelle an, z. B. `Runs/CleanupExecution.ExecuteAsync(db-Fabrik, ICleanupAction, CleanupExecution, CancellationToken)`
  (je Schritt eigene Transaktion: `AdvanceAsync`, `RecordAsync`, Pflicht/Papierkorb, Commit, danach `EnqueueAsync`,
  am Ende `CompleteAsync`/`FailAsync`). `m4-candidates` ruft sie, `m4-actions`/`m4-arr-delete` testen ihre Aktion durch sie.
  Dann entscheidet sich auch H-7 (Papierkorb-Zeile und Schritt in einer Transaktion, Abgleich beim Retry über die Datei am Ziel).

### B-3: `IArrClient` reicht weder für `inArrMonitored` noch für den Episoden-Unmonitor
- **Plan:** `m4-rules`, `m4-arr-delete`.
- **Ort:** `Core/Integrations/IArrClient.cs` (`GetMonitoredAsync` erwartet `ArrEntryRef.EpisodeId`, `SetEpisodesMonitoredAsync`
  erwartet `episodeIds`, `ArrFile` hat keine Episoden-IDs, `FindAsync` nur je Item); `Integrations/Arr/ArrApi.cs` hat
  `GetEpisodesAsync` mit `ArrEpisode(Id, SeriesId, SeasonNumber, EpisodeNumber, Monitored, EpisodeFileId)`, aber nur intern;
  `m4-rules` › Ziel („`inArrMonitored` über `IArrClient.GetMonitoredAsync` gebündelt je Instanz“); `m4-arr-delete` › Automat
  („Episode(n)“, „Staffel = Episoden + Staffel-Flag“).
- **Problem:** Woher die *arr-Episoden-IDs kommen, sagt kein Plan, und `IArrClient` liefert sie nicht. `m4-rules` müsste
  außerdem je Item `FindAsync` rufen (bei 5.000 Filmen 5.000 Aufrufe `GET /movie?tmdbId=` je Lauf und je Vorschau, ohne
  Such-ID sogar je Item die ganze Liste `GET /movie`); „gebündelt je Instanz“ geht mit dem Vertrag nicht. Beide Pläne
  bräuchten neue Methoden in `IArrClient.cs`/`ArrClient.cs`, die nur in den `touches`/`shared` von `m4-arr-delete` liegen.
- **Vorschlag:** Welle 0b ergänzt (lesend, gegen `openapi.json` geprüft wie D107):
  `Task<ArrCallResult<IReadOnlyList<ArrEpisodeInfo>>> GetEpisodesAsync(Guid instanceId, int seriesId, CancellationToken)` mit
  `ArrEpisodeInfo(int Id, int SeasonNumber, int EpisodeNumber, int? EpisodeFileId, bool Monitored)` und
  `Task<ArrCallResult<IReadOnlyList<ArrEntryIds>>> ListEntriesAsync(Guid instanceId, CancellationToken)` (Radarr `GET /movie`,
  Sonarr `GET /series`, je Eintrag `Id`, `Monitored`, `TmdbId`, `TvdbId`, `ImdbId`). `m4-rules` bildet damit je Lauf einmal je
  Instanz ab, `m4-arr-delete` bekommt die Episoden-IDs der gelöschten Dateien über `EpisodeFileId`. Tests mit den vorhandenen
  Fixtures in `ArrTests`.

### B-4: `CleanupApiTests` prüft die Platzhalter von drei Plänen in denselben vier Zeilen
- **Plan:** `m4-rules` (`arm`), `m4-candidates` (`approve`, `keep`), `m4-actions` (`DELETE /cleanup/trash/{id}`).
- **Ort:** `tests/Snugshelf.IntegrationTests/Cleanup/CleanupApiTests.cs` Z. 101 bis 105 („Platzhalter der Welle 1.“, je Route
  `Assert.Equal(HttpStatusCode.NotImplemented, …)`); gemeinsame Regel „Vorhandene Testdateien (`CleanupApiTests`, …) nicht ändern“;
  die Datei steht in keinem `touches`/`shared`.
- **Problem:** Jeder der drei Pläne macht mit seinem Handler genau eine dieser Zeilen rot. Er muss die Datei ändern (verboten,
  `merge-check` meldet Fremddatei) und zwar in benachbarten Zeilen derselben Methode (Merge-Konflikt bei jedem zweiten Plan).
- **Vorschlag:** Welle 0b entfernt die vier Zeilen (oder ersetzt sie durch einen Test, der nur noch die Routen auflistet, die
  bis Welle 1 501 antworten dürfen, z. B. `run`, `preview`, `restore`, und den jeder Plan nicht berühren muss). Dasselbe für
  andere Welle-0-Tests prüfen, die einen Platzhalter festschreiben (siehe H-8).

### B-5: Lösch-Audit ohne Kandidat fehlt, drei Pläne brauchen es
- **Plan:** `m4-actions` (`TrashRestored`, `TrashPurged`), `m4-candidates` (`KeepRemoved`, ggf. `Kept` ohne Kandidat),
  `m4-arr-delete` (`Unmonitored` für Pflichten, deren Kandidat `Released` oder gelöscht ist).
- **Ort:** `Data/Cleanup/CleanupCandidates.cs` › `CleanupAudit.Add(db, action, CleanupCandidate candidate, …)` (Kandidat Pflicht);
  ROADMAP Z. 291 nennt `ICleanupAudit`, das es nicht gibt; `CleanupUserDeletionStep` baut `CleanupAuditEntry` deshalb selbst.
- **Problem:** Jeder der drei Pläne schreibt entweder eine eigene Überladung in dieselbe statische Klasse (Konflikt, Doppelcode
  gegen die globale Regel) oder baut `CleanupAuditEntry` wie der Löschschritt von Hand (dreimal Detail-JSON, Pseudonym-Regel
  N-5/D37 dreimal).
- **Vorschlag:** Welle 0b ergänzt `CleanupAudit.Add(SnugshelfDbContext db, CleanupAuditAction action, Guid? itemId, Guid? candidateId,
  Guid? runId, Guid? actorId, DateTimeOffset now, JsonObject? detail = null, long bytes = 0)` (die vorhandene Überladung ruft sie),
  stellt `CleanupUserDeletionStep` darauf um und legt fest, welche `Detail`-Schlüssel je Aktion gelten (`trashEntryId`, `path`,
  `arrInstanceId`, `kind`, `keepMarkId`), nie die Notiz.

## Hoch

### H-1: R-M7 nicht umgesetzt, Direktleser ohne festgelegte Namen
- **Plan:** alle vier.
- **Ort:** `tests/Snugshelf.ArchitectureTests/ItemVisibilityTests.cs`; ROADMAP Z. 291 („**`ItemVisibilityTests`** (R-M7):
  Direktleser von `m4-rules` … und `m4-candidates` … in 0b mit Grund eintragen“); je Plan › Engpass-Dateien („oder Welle 0b (Offen)“).
- **Problem:** Keine Zeile für `Snugshelf.Cleanup.*`. Der Scanner meldet den äußersten Typ, also muss der Klassenname vorher
  feststehen. Vier Pläne hängen sonst je eine Zeile an dieselbe Stelle und dieselbe Liste in DATA_MODEL „Altersfreigabe“.
- **Vorschlag:** In Welle 0b eintragen (wie M3.5 0b H-8), mit Grund: `Snugshelf.Cleanup.Rules.CleanupMatcher` („Auswertung,
  Lauf/Admin, Sicht je User über ItemViewer“), `Snugshelf.Cleanup.Runs.CleanupRunner` („Lauf: Titel und Bibliothek fälliger
  Kandidaten, Job“), `Snugshelf.Cleanup.Actions.Files.CleanupFileSet` („Nachkommen und Titel für `TrashEntry`, Job“),
  `Snugshelf.Cleanup.Actions.DeleteViaArr.DeleteViaArrAction` („externe IDs des Kandidaten-Items und der Serie, Job“).
  Wer ohne Direktlesen auskommt (Titel über `VisibleItemsFor(ItemViewer.Admin(…))` wie `CleanupQueries`, Nachkommen über
  `ItemHierarchy`), braucht keine Zeile; nicht benutzte Zeilen löscht der Nachzug. Gleiche Liste in DATA_MODEL.

### H-2: D21-Warten doppelt, mit Deadlock-Gefahr
- **Plan:** `m4-candidates`.
- **Ort:** `m4-candidates` › Ziel 3 („Lock `import-source:{id}` per `TryAcquire`, belegt → Lauf-Lock freigeben, bis 30 min allein
  auf die Quelle warten, dann beide per `AcquireAllAsync`“), ebenso ROADMAP Z. 295; dagegen `Import/Sync/HistorySync.cs`
  Z. 72 bis 95 (prüft `MaxImportAgeHours` selbst, holt `import-source:{id}` selbst mit `SyncLockWait`, sonst `Busy`) und
  `Core/Import/ImportContracts.cs` Z. 248 bis 258.
- **Problem:** Hält der Lauf `import-source:{id}` und ruft dann `SyncItemsAsync`, wartet `HistorySync` auf denselben Lock
  (`IJobLock` ist nicht reentrant) bis zum Timeout und meldet `Busy`: kein Kandidat würde je gelöscht. Ruft der Lauf
  `SyncItemsAsync` dagegen unter dem Lauf-Lock, wartet er bis zu 30 min mit gehaltenem `cleanup-run` (gegen D106 (8)).
- **Vorschlag:** Den Lock der Quelle nie selbst holen. Ablauf: Lauf-Lock freigeben → `SyncItemsAsync(itemIds)` einmal für alle
  fälligen Kandidaten einer Bibliothek (nicht je Kandidat, sonst bis zu 30 min je Kandidat) → Lauf-Lock wieder holen → Regel
  und Kandidat frisch lesen (die Regel kann inzwischen geändert, im DryRun oder gelöscht sein, der Kandidat zusammengeführt) →
  `Busy`/`Unreachable` → `Pending` + `cleanup.source_unreachable`. ROADMAP Z. 295 und DELETION_RULES „Parallelbetrieb“ auf
  „`IHistorySync` wartet, der Lauf gibt vorher den Lauf-Lock frei“ angleichen. Test „belegte Quelle → zweiter Lock-Nehmer kommt
  durch“ bleibt gültig.

### H-3: NotifyOnly nach `DeleteAt` ist mit den Welle-0-Verträgen nicht abbildbar
- **Plan:** `m4-candidates` (betrifft `m4-web` und den Hub).
- **Ort:** `m4-candidates` › Ziel 3 und › Offen („Vorschlag: `Done` mit `Bytes = 0`, kein Audit `Deleted`“);
  `CleanupCandidateState` (kein `Done`); `CleanupCandidates.CompleteAsync` wirft für `NotifyOnly` („deletes nothing“);
  `CleanupReleaseReasons` (`rule`, `superseded`, `removed`).
- **Problem:** Den vorgeschlagenen Zustand gibt es nicht, `Deleted` wäre falsch (Audit, Hub, Statistik). Bleibt der Kandidat
  `Pending`, zeigen Banner und Badge dauerhaft „wird am <vergangenes Datum> gelöscht“. Wird er `Released`, legt der nächste
  Lauf sofort einen neuen mit frischer Schonfrist an (Audit-Rauschen alle `GraceDays`). Zudem gewinnt `NotifyOnly` als
  sanfteste Aktion, sobald eine von zwei Regeln nur meldet: das Item wird dann nie gelöscht, auch wenn die zweite Regel löscht.
- **Vorschlag:** Entscheidung (D-Nummer im Nachzug, Vorschlag hier): `NotifyOnly`-Kandidaten bleiben `Pending`, sind nie
  „fällig“, `IItemCleanupInfo` liefert für `Action = NotifyOnly` kein `DeleteAt` (Badge „Hinweis“ statt Datum, Text in
  `m4-web`). Damit ändert sich nur die Abfrage in `Data/Cleanup/ItemCleanupInfo` (eine Zeile, `m4-candidates`), keine
  Zustandsmaschine. Die Sanftheits-Regel mit `NotifyOnly` in DELETION_RULES ausdrücklich nennen („eine meldende Regel hält das
  Löschen auf“), oder `NotifyOnly` bei der Zusammenführung ausnehmen.

### H-4: Fehlende Übergänge: Retry nach `Failed`, Abbruch eines `Executing`
- **Plan:** `m4-candidates` (betrifft `m4-arr-delete`).
- **Ort:** `ICleanupCandidates` (kein Übergang `Failed` → `Pending`/`Executing`, kein `Executing` → `Released`/`Kept`);
  `m4-candidates` › Ziel 4 („vor dem nächsten Löschschritt Regel und Ausnahmen erneut prüfen“); DELETION_RULES Lebenszyklus
  („FAILED (Fehler, Retry, Admin-Hinweis)“); `CleanupCandidate.NextAttemptAt` ungenutzt.
- **Problem:** (a) `cleanup.arr_unavailable` ist meist vorübergehend, endet aber endgültig in `Failed`. Der nächste Lauf legt
  einen neuen `Pending`-Kandidaten an (Unique-Index zählt `Failed` nicht), dessen `FilesDeleted` leer ist. Bei `DeleteViaArr`
  fehlen die schon gelöschten Dateien dann in *arr, ohne in `FilesDeleted` zu stehen → `cleanup.arr_mismatch` → `Failed`, für
  immer. (b) Trifft die Regel beim `Resume` nicht mehr oder liegt eine neue Markierung vor, gibt es keinen Übergang aus `Executing`.
- **Vorschlag:** `m4-candidates` ergänzt in `ICleanupCandidates` (nur Ergänzung, nur dieser Plan ruft sie):
  `RetryAsync(db, candidateId, now)` (`Failed` → `Pending`, `Step` und `FilesDeleted` bleiben, `NextAttemptAt` mit Backoff,
  höchstens n Versuche, dann bleibt `Failed`) und `AbortExecutingAsync(db, candidateId, state: Released|Kept, reason, now)`
  (`FilesDeleted` bleibt, Pflicht in `ArrUnmonitorPending` bleibt). `CreateOrMergeAsync` übernimmt `FilesDeleted` eines
  `Failed`-Vorgängers am selben Ziel, oder der Lauf nimmt bei `Failed` mit `FilesDeleted` immer `RetryAsync` statt eines neuen.
  Festlegen, welche Codes wiederholbar sind (`arr_unavailable`, `source_unreachable` ja; `arr_mismatch`, `path_outside`, `exdev` nein).

### H-5: `approve` nach Limits: was genau wird freigegeben?
- **Plan:** `m4-candidates`.
- **Ort:** `m4-candidates` › `approve` („Limits für diesen Lauf aufgehoben bzw. neu gezählt – festlegen“);
  `CleanupRunJobParameters(Trigger, RunId)` ohne Kandidaten-IDs; `CleanupRun` hat nur `Items`/`Bytes`/`Matched`.
- **Problem:** „Neu gezählt“ hält den Lauf sofort wieder an (der nächste Kandidat überschreitet erneut). „Aufgehoben“ ohne
  Grenze führt nach der Freigabe auch Kandidaten aus, die erst zwischen Anhalten und Freigabe fällig wurden: der Admin gibt
  37 Items frei, gelöscht werden 60.
- **Vorschlag:** Festlegen: Beim Anhalten speichert der Lauf in `CleanupRun.Matched`/`Bytes` die Zahl und Größe der fälligen
  Kandidaten (das, was der Admin sieht), der freigegebene Lauf führt nur Kandidaten mit `DeleteAt <= CleanupRun.StartedAt` aus
  und ohne Limits; später fällige kommen in den nächsten Lauf. Test: „nach Anhalten wird ein weiterer Kandidat fällig →
  `approve` führt ihn nicht aus“.

### H-6: Wie hält ein laufender Job sich selbst in `WaitingForApproval` an?
- **Plan:** `m4-candidates`.
- **Ort:** `m4-candidates` › Ziel 3 („Lauf `Paused`/`Limits`, Job `WaitingForApproval`“); `Server/Jobs/JobScheduler.cs`
  Z. 316 bis 333 (nach dem Handler: Zustand nur, wenn die Zeile noch `Running` ist, `Result`, `Progress`, `FinishedAt` immer).
- **Problem:** `IJobContext` kennt kein Anhalten. Funktionieren würde: der Handler setzt die eigene Job-Zeile auf
  `WaitingForApproval`, schreibt `RunId` in `Parameters` und kehrt zurück; der Scheduler lässt den Zustand stehen, schreibt
  aber `FinishedAt` und `Progress` auf einen wartenden Job. Das ist undokumentiertes Verhalten einer Host-Datei, die kein Plan
  ändern darf, und `JobView` zeigt einen wartenden Job als beendet.
- **Vorschlag:** Den Weg im Plan ausdrücklich festlegen (eigene Zeile per bedingtem Update `Running` → `WaitingForApproval`,
  `Parameters` mit `RunId`, im selben Commit wie `CleanupRun.State = Paused`), mit Test „Job bleibt `WaitingForApproval`,
  wird nach Neustart nicht aufgenommen, `approve` → `Queued` → setzt `RunId` fort“. Sauberer wäre `FinishedAt` nur bei
  Endzuständen (eine Zeile im Scheduler): dann gehört sie in Welle 0b.

### H-7: Papierkorb: `File.Move` kopiert bei EXDEV, `rename` überschreibt, kein `trash`-Lock beim Verschieben
- **Plan:** `m4-actions`.
- **Ort:** `m4-actions` › MoveToTrash („nur `rename`, EXDEV → `FailedCode cleanup.exdev`, nie kopieren“, „Idempotent: liegt die
  Datei schon am Ziel …“), › Restore („`rename` zurück“), › `trash-purge` („Unter Lock `trash`“); `JobLockKeys.Trash` (Rang 60).
- **Problem:** (a) .NET `File.Move` fällt auf Unix bei EXDEV auf `CopyFile` + `DeleteFile` zurück, mit und ohne `overwrite`
  (`FileSystem.Unix.cs` › `MoveFile`, `LinkOrCopyFile`, Quelle dotnet/runtime `main`, gelesen 2026-11-25). Wer `File.Move`
  nimmt, kopiert genau in dem Fall, den die Regel verbietet, und der EXDEV-Test mit Fake-Dateisystem deckt das nicht auf.
  (b) `rename(2)` ersetzt ein vorhandenes Ziel still: dieselbe Datei am selben Tag zweimal im Papierkorb (wiederhergestellt,
  erneut verschoben) überschreibt den ersten Eintrag; beim Restore überschreibt ein Rennen nach der Prüfung „Originalpfad belegt“
  eine neu geladene Datei. (c) Der Lauf verschiebt ohne `trash`-Lock; ein gleichzeitiges `trash-purge` sieht eine Zeile ohne
  Datei (→ `PurgedAt`, die Datei liegt danach ohne Zeile für immer) oder eine Datei ohne Zeile (→ falscher Hinweis).
- **Vorschlag:** Verschieben nur über `rename` per P/Invoke (`[LibraryImport("libc")]`, `AllowUnsafeBlocks` im csproj,
  `shared`) bzw. `renameat2(…, RENAME_NOREPLACE)` mit Rückfall „Ziel per `lstat` prüfen, dann `rename`“ auf Dateisystemen ohne
  Unterstützung; EXDEV und EEXIST als eigene Ergebnisse der Dateisystem-Schnittstelle. Zielpfad eindeutig machen:
  `.snugshelf-trash/<yyyy-MM-dd>/<TrashEntry.Id>/<relativer Pfad>`. `MoveToTrashAction` holt `trash` (Rang 60 nach
  `cleanup-run` 30, aufsteigend) für die Dauer eines Schritts. Zeile und Schritt in einer Transaktion über B-2, Retry gleicht
  über „Datei liegt am `TrashPath` der Zeile“ ab. Ein Test mit echtem zweitem Dateisystem ist auf dem CI-Runner nicht
  möglich, deshalb zusätzlich ein Architekturtest „kein `File.Move`/`Directory.Move` in `Snugshelf.Cleanup`“.

### H-8: `ArrTests` schreibt die Platzhalter fest, die `m4-arr-delete` ersetzt
- **Plan:** `m4-arr-delete`.
- **Ort:** `tests/Snugshelf.IntegrationTests/Arr/ArrTests.cs` Z. 415 bis 418 (`Assert.ThrowsAsync<NotSupportedException>` für
  `RemoveSeriesAsync` und `DeleteMovieFileAsync`, „keine einzige schreibende Anfrage“); gemeinsame Regel „`ArrTests` nicht ändern“.
- **Problem:** Mit den echten Methoden wird der Test rot, die Datei steht nicht in `touches`.
- **Vorschlag:** `ArrTests.cs` in die `touches` von `m4-arr-delete` (nur diese drei Zeilen entfernen) oder die Zeilen in Welle 0b
  zusammen mit B-4 streichen.

### H-9: Regel trifft nicht mehr → Kandidat wird ganz freigegeben, obwohl eine andere scharfe Regel ihn hält
- **Plan:** `m4-candidates`.
- **Ort:** `m4-candidates` › Ziel 2 („`Pending`-Kandidaten der Regel, die nicht mehr treffen → `ReleaseAsync(…, rule)`“) und
  Ziel 3 („trifft nichts mehr → `Released`/`Kept`“, Prüfung „für jede Regel des Kandidaten“); `ICleanupCandidates.ReleaseAsync`
  (ganzer Kandidat), `ReleaseForRuleAsync` (alle Kandidaten einer Regel); D106 (4), DELETION_RULES „Ein Kandidat pro Item“.
- **Problem:** Trifft Regel A ein Item nicht mehr, Regel B schon, gibt `ReleaseAsync` den gemeinsamen Kandidaten frei; B legt
  beim nächsten Lauf einen neuen mit frischer Schonfrist an. Das widerspricht „längste Schonfrist“ und dem Muster aus
  `CleanupCandidateRelease` (nur die Zeile der Regel, sanfteste Aktion der übrigen). Offen ist auch, ob vor dem Löschen **alle**
  oder **eine** Regel noch treffen muss.
- **Vorschlag:** `m4-candidates` ergänzt `ICleanupCandidates.DetachRuleAsync(db, ruleId, candidateIds, now)` auf Basis von
  `CleanupCandidateRelease` (Zeile weg, ohne übrige scharfe Regel `Released`/`rule`, sonst sanfteste Aktion der übrigen).
  Festlegen: Vor dem Löschen muss mindestens eine scharfe Regel noch treffen; Regeln, die nicht mehr treffen, werden abgehängt,
  die Aktion neu berechnet (nie härter als angekündigt).

## Mittel

### M-1: Serialisierung des Kontingents ohne Raw SQL
- **Plan:** `m4-candidates`. **Ort:** › Behalten („Transaktion mit Sperre oder bedingtem Insert, beide Provider belegt“); Root-`CLAUDE.md`
  „Raw SQL nur in `Data.Postgres` und `Data.Sqlite`“ (`RawSqlScanner`).
- **Problem:** `SELECT … FOR UPDATE` oder ein bedingtes `INSERT … SELECT` wäre Raw SQL in `Snugshelf.Cleanup` (Architekturtest rot).
  Ein Hochzählen von `User.Version` kollidiert mit jedem anderen Schreiben am User.
- **Vorschlag:** Da es genau eine Instanz je DB gibt (D26), je User ein `SemaphoreSlim` im Prozess (`KeepService`, Singleton,
  Schlüssel UserId) um Zählen und Anlegen; der Unique-Index `(ItemId, UserId) WHERE NOT Locked` fängt den Rest
  (`DbUpdateException` → Upsert erneut). Test „parallel zwei Markierungen am Limit → genau eine“ auf beiden Providern.

### M-2: Parallele Übergänge an Kandidaten (Behalten gegen Lauf)
- **Plan:** `m4-candidates`. **Ort:** `CleanupCandidate : IVersioned`; `BeginExecutingAsync` liest und setzt (kein `ExecuteUpdate`).
- **Problem:** Behalten nimmt keinen Lauf-Lock. Laufen `KeepAsync` und `BeginExecutingAsync` gleichzeitig, wirft einer beim
  Speichern `DbUpdateConcurrencyException`; der Plan sagt nicht, wer wie reagiert.
- **Vorschlag:** Lauf: Ausnahme → Kandidat überspringen (neu lesen im nächsten Lauf). Behalten: einmal mit frischem Kontext
  wiederholen (wie `UserItemStateService`). Test für beide Richtungen.

### M-3: Tag-/Collection-Ausschluss und `diskFreePercent` nur als oberste UND-Bedingung
- **Plan:** `m4-rules`. **Ort:** › Offen („`tag notIn` im Baum … Plan nimmt den Baum“); › Ziel („`diskFreePercent` ist Auslöser“).
- **Problem:** In einem `or`-Zweig umgeht ein zweiter Zweig den Ausschluss („Ausnahmen schlagen Regeln“, Grundsatz 3), und ein
  Auslöser in einem `or` ist keiner mehr.
- **Vorschlag:** Baum behalten (keine Migration), aber `CleanupRuleService` lehnt `tag`/`collection` mit `notIn` als Ausschluss
  und `diskFreePercent` außerhalb der obersten `and`-Ebene mit 400 `cleanup.rule.condition_invalid` (Pfad) ab. Die Vorschau
  nennt den Ausschluss als `KeptBy`/Grund. In DELETION_RULES „Ausnahmen“ eine Zeile dazu.

### M-4: `disarm`: Grund-Code und Admin-Hinweis
- **Plan:** `m4-rules`. **Ort:** › Regel-Dienst („`disarm` → `ToDryRunAsync` ohne Grund-Code (oder `changed`, im Plan festlegen)“);
  `CleanupRuleTransitions.ToDryRunAsync` (`ThrowIfNullOrWhiteSpace(reason)`, legt je Regel immer einen `AdminNotice` an).
- **Problem:** „Ohne Grund“ geht nicht, und ein manuelles `disarm` erzeugt einen Warnhinweis „Check it and arm it again“ an den,
  der es gerade selbst getan hat. Dasselbe gilt für `PUT` (`changed`).
- **Vorschlag:** `m4-rules` ergänzt in `CleanupRuleTransitions` eine Überladung `ToDryRunAsync(…, reason: null, notify: false)`
  für Admin-Aktionen (`DryRunReason = null` bei `disarm`, `changed` bei `PUT`, beide ohne Hinweis). Server-seitige Gründe
  behalten den Hinweis.

### M-5: Client-Events und 409 bei `PUT`/`DELETE`/`run`
- **Plan:** `m4-rules`. **Ort:** › Regel-Dienst („ihre Kandidaten-Zeile geht über `ReleaseForRuleAsync`, das ruft `ToDryRunAsync` schon“);
  `CleanupCandidateRelease`-Kommentar („bei `ToDryRunAsync` … entfallen sie“); `CleanupRuleEndpoints` `run` („409 `cleanup.run_paused`“).
- **Problem:** Die Beziehung ist umgekehrt: `ToDryRunAsync` ruft `CleanupCandidateRelease.ForRulesAsync` und sendet keine
  `cleanup-candidate`-Events, Banner bleiben bis zum Neuladen stehen. `DeleteRuleAsync` ebenso. Der Plan nennt für `run` nur
  202, nicht 409 `cleanup.run_paused` bei angehaltenem Lauf (der `OnePerTarget`-Index hält den wartenden Job ohnehin).
- **Vorschlag:** Reihenfolge: erst `ICleanupCandidates.ReleaseForRuleAsync` (liefert `CandidateChange`), dann `ToDryRunAsync`
  (findet keine Zeilen mehr), nach dem Commit `Committed()`; bei `DELETE` die Rückgabe von `DeleteRuleAsync` als Events
  veröffentlichen. `run`: angehaltener Lauf der Regel → 409 `cleanup.run_paused`, Test. Festlegen, welche Felder eine scharfe
  Regel per `PUT` in den DryRun schicken (Endpunkt-Text sagt „matching“; Vorschlag: alles außer `Name`, `Enabled`, `Schedule`).

### M-6: `arm`-Test gegen einen Platzhalter, den der Merge ersetzt
- **Plan:** `m4-rules`. **Ort:** › Schnittstellen („getestet hier mit `NotifyOnly` und `UnavailableCleanupAction`“); Merge-Reihenfolge
  (`m4-arr-delete`, `m4-actions` vor `m4-rules`).
- **Problem:** Nach den beiden Merges ist keine Aktion mehr `Unavailable`. Ein Test mit `DeleteFiles` oder `MoveToTrash` liefert
  dann `read_only_mount`/`null` statt `cleanup.action_unavailable` und wird auf dem gemergten Stand rot.
- **Vorschlag:** Im Test eine eigene Fake-Aktion registrieren (gibt einen festen Code zurück) und prüfen, dass `arm` genau diesen
  Code durchreicht.

### M-7: Fehlercodes außerhalb von `CleanupErrors`
- **Plan:** `m4-candidates`, `m4-rules`. **Ort:** gemeinsame Regel „Fehlercodes nur aus `CleanupErrors`/`CleanupDataErrors`“;
  `m4-candidates` › Behalten (`item.not_found`); `CleanupRuleEndpoints`-Kommentar (`item.conflict` bei `Version`).
- **Problem:** `item.not_found` steht in `Core/Metadata/MetadataContracts.cs` (erreichbar), `item.conflict` nur in
  `Snugshelf.Metadata.Items.ItemService.ConflictCode` (für `Snugshelf.Cleanup` laut `Layering` nicht referenzierbar).
- **Vorschlag:** Regel ergänzen: „dazu `item.not_found` (`MetadataContracts`) und `item.conflict`“. Den Konflikt meldet der
  Dienst als Ergebnis, den Code setzt der Endpunkt im Host (`ItemService.ConflictCode`), oder Welle 0b verschiebt die Konstante
  nach Core.

### M-8: `Resume` auf Regel-Ziel nach einem Restore
- **Plan:** `m4-candidates`. **Ort:** `CleanupRestoreFollowUpStep` (legt `ForRule(ruleId, CleanupRunTrigger.Resume, run.Id)` an,
  `CleanupRun.Trigger = Resume`); Plan › Ziel 4 („`Resume` … alle `Executing`-Kandidaten“).
- **Problem:** Ein freigegebener Restore-Lauf trägt den Trigger `Resume`, ist aber eine Neuauswertung einer Regel. Verzweigt der
  Handler nach `Trigger`, macht er das Falsche.
- **Vorschlag:** Verzweigen nach `TargetType` (`CleanupTrigger` → `Resume`/`UnmonitorOnly`; `CleanupRule` + `RunId` → Fortsetzen
  bzw. bei `PausedReason = Restore` neu auswerten). Festlegen, dass der freigegebene Lauf auch die `Executing`-Kandidaten seiner
  Regel aufnimmt, die `Resume` wegen des angehaltenen Laufs liegen ließ.

### M-9: Neue Route `GET /cleanup/rules/templates` in Welle 1
- **Plan:** `m4-rules`. **Ort:** › Vorlagen; ROADMAP Ablauf Z. 11 (DTOs, die in OpenAPI landen, in Welle 0).
- **Problem:** Route und DTO entstehen erst im Plan; `m4-web` (Welle 2) baut darauf. Kollisionsfrei, weil nur `m4-rules`
  `CleanupRuleEndpoints.cs` ändert und OpenAPI beim Merge neu erzeugt wird. Die Reihenfolge vor `/{id:guid}` ist wegen des
  `guid`-Constraints egal.
- **Vorschlag:** Als Ausnahme zulassen und im Plan festschreiben: `CleanupRuleTemplate(string Key, CleanupRuleInput Rule)` in
  `Cleanup/Api/CleanupViews.cs`, Schlüssel `watched-days`, `never-watched-days`, `disk-low`; Texte `cleanup.templates.<key>` in
  `m4-web`. Zeile in ARCHITECTURE §7. Vorschau eines Entwurfs ohne gespeicherte Regel (Editor „neue Regel“) gibt es nicht
  (`POST /{id}/preview` braucht eine ID): bewusst so lassen (Anlegen ist immer DryRun) und in DELETION_RULES „UI“ nennen.

### M-10: Roadmap-Häkchen über Plangrenzen
- **Plan:** alle. **Ort:** gemeinsame Regel „Merge-Reihenfolge … Roadmap“; ROADMAP Z. 314, 322.
- **Problem:** „Sicherheitsnetze inkl. Tests“ (`m4-actions`) umfasst Limits und Mount-Abbruch (`m4-candidates`), DryRun
  (`m4-rules`) und „kein Rückfall bei *arr“ (`m4-arr-delete`). „Vor dem Löschen im Parallelbetrieb … User mit zugeordnetem
  Account zählen als aktiv (D27)“ (`m4-candidates`) hat den D27-Teil in `m4-rules`.
- **Vorschlag:** Beide Häkchen setzt der Plan, der zuletzt merged (`m4-candidates`), nach Prüfung, dass die Teile der anderen
  gemergt sind; oder der Nachzug.

### M-11: Testfälle aus DELETION_RULES §Tests ohne Besitzer
- **Plan:** `m4-candidates`, `m4-arr-delete`, `m4-actions`. **Ort:** DELETION_RULES §Tests; `m4-candidates` › Offen (Restore-Test „falls machbar, sonst Nachzug“).
- **Problem:** Zuordnung je Fall (Rest ist eindeutig): „Kandidat mit `FilesDeleted` → Unmonitor vor der Freigabe“ steht in
  keinem Plan. „Integrationstest mit echtem temporärem Dateisystem: Pending → Keep → kein Löschen, Pending → Delete, Mount fehlt
  → Abbruch“ testen `m4-candidates` nur mit Fake-Aktion und `m4-actions` nur ohne Lauf. „Abbruch nach `DELETE episodefile` →
  **Neustart** setzt fort“ braucht Startschritt 12 (`m4-candidates`) und die echte Aktion (`m4-arr-delete`). „Archiv mit
  `Limits`-Lauf → genau ein angehaltener“ ist seit 0c in `CleanupLifecycleTests` belegt.
- **Vorschlag:** „Unmonitor vor der Freigabe“ → `m4-candidates` mit Fake aus B-1 (Restore-Nachlauf → `UnmonitorOnly` läuft trotz
  angehaltenem Lauf, Fake meldet erledigt). Die drei Ende-zu-Ende-Fälle mit echtem Dateisystem bzw. echtem Neustart und der
  Restore über `db restore` + `TestHost` ausdrücklich dem Nachzug zuordnen (ROADMAP „Nachzug“ ergänzen).

### M-12: D21-Prüfung je Kandidat statt je Quelle
- **Plan:** `m4-candidates`. **Ort:** › Ziel 3 („je Kandidat erneute Prüfung …, D21 …“).
- **Problem:** Je Kandidat ein `SyncItemsAsync` heißt je Kandidat ein `ImportRun` und bis zu 30 min Warten. Bei 200 fälligen
  Kandidaten unbrauchbar.
- **Vorschlag:** Siehe H-2: einmal je Lauf mit allen fälligen Item-IDs, Ergebnis je Quelle auf die Kandidaten ihrer Bibliotheken
  anwenden; laufende Sessions aus `HistorySyncResult.Active` je Item.

### M-13: Hub baut Karten selbst, darf `Metadata` aber nicht kennen
- **Plan:** `m4-candidates`. **Ort:** › Hub („`ItemCard` über `ItemService.CardsAsync`“); `Data/Home/IHomeHub.cs` (liefert nur
  Item-IDs, Karten baut `HomeEndpoints`); `Layering` (Fachmodule kennen einander nicht).
- **Problem:** Der Plantext führt zu einer Referenz `Cleanup` → `Metadata` (Architekturtest rot).
- **Vorschlag:** Hub liefert `HomeHubResult(CleanupHubs.SoonDeleted, null, itemIds)` über `db.VisibleItemsFor(viewer)` nach
  `DeleteAt`, ohne `NotifyOnly` (H-3) und ohne `Executing`; `Order` festlegen (Lücke nach „Weiterschauen“/„Nächste Folge“).

### M-14: Mount-Check im Lauf ohne Hinweis und ohne Ort für das Ergebnis
- **Plan:** `m4-candidates`. **Ort:** › Ziel 2 („Bibliotheksordner fehlt oder ist leer → Lauf `Failed` mit `cleanup.mount_missing`“);
  DELETION_RULES „Lebenszyklus“ („Ebenso … ein ausgelöstes Sicherheitsnetz“ → `AdminNotice`).
- **Problem:** Kein `AdminNotice` vorgesehen, `CleanupRun.State = Failed` muss vor dem `JobFailedException` gespeichert sein,
  und ob der Check auch im DryRun und bei `Resume` greift, steht nicht da. Ein neu angelegter, noch leerer Ordner blockiert jede
  Regel der Bibliothek dauerhaft.
- **Vorschlag:** Check in DryRun und scharf, nicht bei `UnmonitorOnly`; `CleanupRun` → `Failed` speichern, `AdminNotice`
  `cleanup.mount_missing` je Bibliothek mit Ordnerpfad, dann `JobFailedException`. Den Fall „leerer neuer Ordner“ in DELETION_RULES
  als gewollt nennen.

## Niedrig

### N-1: Drei Dateisystem-Abstraktionen
- **Plan:** `m4-rules` (freier Platz), `m4-actions` (read-only, EXDEV), `m4-candidates` (`Directory.Exists` + leer).
- **Problem/Vorschlag:** Doppelte Logik gegen die globale Regel. Akzeptabel für Welle 1, im Nachzug zu einem `ILibraryVolumes`
  (`Exists`, `IsEmpty`, `IsReadOnly`, `FreePercent`) zusammenführen; im Plan `m4-actions` den Namen so wählen, dass das möglich ist.

### N-2: Doppelte Prüfung „`MoveToTrash` + `diskFreePercent`“
- **Plan:** `m4-rules` (Anlegen), `m4-actions` (`CheckArmAsync`).
- **Vorschlag:** Beide über eine Hilfsfunktion in `Core/Cleanup/CleanupConditions` (`UsesField(node, field)`), die `m4-rules` anlegt
  und `m4-actions` nach dem Merge nutzt; bis dahin im Nachzug vereinheitlichen.

### N-3: Ort der Client-Tests für schreibende `IArrClient`-Methoden
- **Plan:** `m4-arr-delete`. **Ort:** › Fertig („`IArrClient`-Tests der schreibenden Methoden gegen die Fixtures“).
- **Vorschlag:** Eigene Datei, z. B. `tests/Snugshelf.IntegrationTests/Arr/ArrWriteTests.cs`, in die `touches`.

### N-4: Locale-Dateien in `shared`
- **Plan:** alle. **Ort:** `shared` enthält `web/src/i18n/locales/*/cleanup.json`, die gemeinsame Regel verbietet das Schreiben.
- **Vorschlag:** Aus `shared` streichen, damit `plan-guard` bei einem Versehen warnt; neue Codes laufen über „Offen“.

### N-5: Zeitplan per Domain-Event
- **Plan:** `m4-candidates`. **Ort:** › Zeitplan („Regeländerungen per Domain-Event oder Neuladen je Minute“).
- **Vorschlag:** Neuladen je Minute festlegen; ein Domain-Event `CleanupRuleChanged` bräuchte `DomainEvents.cs` (Engpass) und
  einen Erzeuger in `m4-rules`, also einen Vertrag zwischen zwei Plänen.

### N-6: Fehlende Fehlercodes für Dateisystemfehler
- **Plan:** `m4-actions`. **Problem:** `File.Delete`/`rename` mit EACCES/EPERM oder ein nicht anlegbarer `.snugshelf-trash` hat
  keinen Code. **Vorschlag:** Unter „Offen“ `cleanup.file_access_denied` vorschlagen (Text im Nachzug), bis dahin
  `cleanup.mount_missing` vermeiden (falsche Meldung).

### N-7: `PrepareAsync` ohne Fehlerfeld
- **Plan:** `m4-arr-delete`. **Ort:** › Automat („nicht gefunden → Plan leer + Fehler `cleanup.arr_mismatch` beim ersten Schritt“).
- **Vorschlag:** Mit B-2 `CleanupPlan.FailedCode?` ergänzen, dann bricht der Lauf vor den Limits ab, statt einen leeren Plan zu zählen.

### N-8: `PUT movie/{id}` und `PUT series/{id}` mit `moveFiles`
- **Plan:** `m4-arr-delete`. **Vorschlag:** Beim Spec-Abgleich (D34) festhalten, dass `moveFiles` nicht gesendet bzw. `false` ist,
  und im Request-Protokoll-Test prüfen. (In diesem Review nicht gegen die `openapi.json` geprüft.)

### N-9: ROADMAP-Text Welle 1 weicht von den Plänen ab
- **Ort:** ROADMAP Z. 309: `m4-candidates` „Nachlauf eines Restores D52“ (seit 0c fertig), `m4-actions` „Teil-Scan nach dem Löschen“
  (laut Plan im Lauf, `m4-candidates`). **Vorschlag:** Beim Nachzug angleichen.

## Zuordnung DELETION_RULES §Tests (Kurzform)

| Testfall | Plan |
|---|---|
| Reine Auswertung, leere Menge, Plex-only, Dauer-Refresh, Gast, gesperrt mit Zuordnung, reaktiviert (2), `watchedDaysAgo`, Kinderkonto (2), `Include` (4), Item für niemanden sichtbar, Admin-Schutz gesperrt/gelöscht | `m4-rules` |
| Historien-Regel ohne Baseline → nicht scharf | `m4-rules` |
| Pending → Keep, Pending → Delete (Fake), Mount fehlt (Lauf), zwei Regeln, Feste Auswahl gesperrt, Parallelbetrieb (3), Restore → kein `EXECUTING`, verwerfen, Keep unsichtbar/Kontingent, zweiter Admin-Schutz | `m4-candidates` |
| Unmonitor vor der Freigabe | ohne Besitzer → `m4-candidates` (M-11) |
| Pfad-Traversal, EXDEV, Restore während `trash-purge`, `DELETE /cleanup/trash/{id}`, `TrashEntry` ohne Datei, Datei ohne `TrashEntry`, Restore auf belegten Pfad | `m4-actions` |
| Staffel nur `episodefile`s + volles `seasons`, Abweichung → FAILED, nie `deleteFiles=true`, Abbruch vor Unmonitor, 404 → neuer Abgleich | `m4-arr-delete` |
| Ende-zu-Ende mit echtem Dateisystem, echter Neustart, `db restore` + Start | Nachzug (M-11) |
| Archiv mit `Limits`-Lauf → genau ein angehaltener | erledigt (0c, `CleanupLifecycleTests`) |

## Vorschlag für die Welle 0b (seriell, ein Commit)

1. `ICleanupUnmonitors` + Platzhalter, Aufruf im Gerüst (B-1).
2. `CleanupStepResult` um `Unmonitor`, `UnmonitorDone`, `TrashEntries`, `CleanupPlan.FailedCode`; Schritt-Schleife als eine Stelle in `Runs/` (B-2, N-7).
3. `IArrClient.GetEpisodesAsync` und `ListEntriesAsync` samt `ArrClient` und Tests (B-3).
4. Platzhalter-Zeilen in `CleanupApiTests` und `ArrTests` entfernen (B-4, H-8).
5. `CleanupAudit.Add` ohne Kandidat, Löschschritt darauf umstellen (B-5).
6. Direktleser-Zeilen in `ItemVisibilityTests` und DATA_MODEL (H-1).
7. ROADMAP Z. 295 (D21-Ablauf, Gerüst) und den Plantext der vier Pläne nachziehen (H-2 und die Plan-Befunde), danach kurzes Re-Review.

## Umfang dieses Reviews

- Gelesen: die vier Pläne, ROADMAP (Wellen-Regeln, M4), DELETION_RULES komplett, OPEN_QUESTIONS D102, D105 bis D107 wörtlich (übrige
  D-Nummern über ROADMAP, DELETION_RULES und `CLAUDE.md` geprüft), die oben genannten Quell- und Testdateien.
- Nicht geprüft: Spec-Stand der schreibenden *arr-Endpunkte (gehört laut D34 in den Plan), `CleanupLifecycleTests` im Detail,
  DATA_MODEL wörtlich.
- Web: Quellcode `dotnet/runtime` `src/libraries/System.Private.CoreLib/src/System/IO/FileSystem.Unix.cs` (`MoveFile`) für H-7.
- Sicherheit der Einschätzung: hoch für B-1 bis B-5, H-1, H-2, H-7, H-8 (am Code belegt); mittel für H-3 bis H-6, H-9 (Entscheidungen offen).
