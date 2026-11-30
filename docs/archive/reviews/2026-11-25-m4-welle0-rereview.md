# Plan Review: Re-Review M4 Welle 0 (2026-11-25)

**Geprüft:**
- `docs/ROADMAP.md` › „M4: Automatische Löschung“ (Zeilen 265 bis 325, Stufenplan 0a/0b/0c, Welle 1/2), dazu „Paralleles Arbeiten“ (Zeilen 7 bis 50). `grep -c '^## M'` = 7, B-0 ist behoben.
- `docs/OPEN_QUESTIONS.md` D105, D106 (Zeilen 119, 120), D67 (Zeile 81)
- `docs/features/DELETION_RULES.md` (ganz), `docs/features/DATA_MODEL.md` (Zeilen 25 bis 200), `docs/ARCHITECTURE.md` §1 Glossar (Zeile 52), §3 (Zeile 95), §5 (Zeilen 114, 124), §7 (Routen, Löschtabelle, Event-Sichtbarkeit), §9 (Startreihenfolge, Lock-Katalog)
- Code, nur wo der Plan etwas über bestehenden Code annimmt: `Core/Jobs/JobContracts.cs`, `Data/Configurations/JobConfiguration.cs`, `Server/Jobs/JobScheduler.cs`, `Data/Items/IItemPurgeParticipant.cs`, `IItemMergeParticipant.cs`, `ItemPurger.cs` (Locks, Batches), `Core/Items/ItemPurge.cs`, `Data/Housekeeping/RetentionSteps.cs`, `Data/Users/UserDeletion.cs`, `Data/Lifecycle/IStartupStep.cs`, `IRestoreFollowUpStep.cs`, `Server/Libraries/LibraryService.cs` (`UpdateAsync`), `Scanning/LibraryScanner.cs` (`RunAsync`, `ApplyRemovals`, Grabsteine), `Metadata/Items/ItemService.cs` (`ItemCard`, `ItemView`), `Integrations/Arr/ArrApi.cs`, `src/Snugshelf.Cleanup/Snugshelf.Cleanup.csproj`, `tests/Snugshelf.ArchitectureTests/Layering.cs`

**Reviewer:** plan-reviewer
**Umfang:** Abgleich der Befunde aus `2026-11-25-m4-welle0.md` und neue Befunde, soweit sie 0a/0b/0c oder das parallele Arbeiten von Welle 1 blockieren oder Stufenplan, D105/D106 und Feature-Docs sich widersprechen. Stilfragen sind ausgelassen.

## Zusammenfassung

- **Urteil:** ready mit Nachträgen. R-B1 muss vor dem Start von 0a im Stufenplan stehen, weil die einzige Migration in 0a liegt. Die übrigen Punkte sind Nachträge im Text von 0b/0c.
- **Erster Review:** 31 Befunde. 25 erledigt, 4 teilweise, 2 offen (beide Mittel, keiner blockiert)
- **Neu:** 1 Blocker · 2 Hoch · 7 Mittel · 2 Niedrig
- **Die drei wichtigsten:**
  - R-B1: `cleanup-run` in `OnePerTarget` braucht einen neuen Filter für `IX_Job_ActivePerTarget` (Migration, gehört also in 0a statt 0b). `Resume` und `UnmonitorOnly` „ohne Regel-Ziel“ fallen im Scheduler auf dasselbe Ziel `(cleanup-run, null, null)`. Der zweite Auftrag bekommt dann die `jobId` des ersten und geht verloren.
  - R-H1: Je Regel ein Job, ein globaler Lauf-Lock, höchstens 4 Jobs zugleich und derselbe Standard-Zeitplan 04:00: Ab vier scharfen Regeln belegen wartende `cleanup-run`s alle Plätze, auch während einer bis zu 30 min auf eine Import-Quelle wartet. Scans, `library-delete` und `item-purge` stehen dann.
  - R-H2: `DELETE /cleanup/rules/{id}` ist nicht festgelegt. `CleanupRun.RuleId` `CASCADE` löscht einen angehaltenen Lauf, sein Job bleibt für immer in `WaitingForApproval`. `CleanupCandidateRule` `CASCADE` nimmt die Regel ohne `ReleaseForRuleAsync` vom Kandidaten. `m4-rules` (CRUD) und `m4-candidates` (Kandidaten) müssten das jeder für sich lösen.

---

## Abgleich der Befunde des ersten Reviews

| Befund | Stand | Ort / Rest |
|---|---|---|
| B-0 ROADMAP beschädigt | erledigt | 7 Abschnitte `## M`, M4 Zeilen 265 bis 325 |
| B-1 Lauf je Regel, DryRun, Auslöser | teilweise | ROADMAP 0a `CleanupRun`/`CleanupRunItem`, 0b „Jobs und Locks“, D106 (1)(2). Rest: R-B1 (Job-Index, Ziel von `Resume`/`UnmonitorOnly`), R-M2 (globaler Satz in DELETION_RULES/DATA_MODEL), R-N1 (`resume = true` in §9) |
| B-2 nur der Scanner schreibt | erledigt | D106 (6), ROADMAP 0b „Gemeinsame Bausteine“, DELETION_RULES Zeile 112, ARCHITECTURE §9 „Folgen“. Rest: R-M5 (`DeletedFileIds` fehlt im Code, Grabstein mit Frist) |
| B-3 Unmonitor-Pflicht | erledigt | `ArrUnmonitorPending` (0a), D106 (3), DATA_MODEL Zeilen 101, 195. Rest: R-M4 (`CASCADE` auf `ArrInstance`) |
| B-4 Schema und Zustände | erledigt | ROADMAP 0a `CleanupCandidate`, `CleanupRule`, `KeepMark`, 0b `ICleanupCandidates` |
| H-1 laufender Scan kennt `FilesDeleted` | erledigt | ROADMAP 0c „Scanner-Teil“ (`ICleanupFileRemovals.ListAsync`, `Merge`, Tests) |
| H-2 Lock-Wartezeiten, kein Warten im Request | teilweise | D106 (8), ROADMAP 0b, Lock-Katalog §9 Zeilen 339 bis 343. Rest: R-M3 (`trash` wird im Request weiter gewartet, Wechsel der *arr-Instanz ohne Lauf-Lock) |
| H-3 gemeinsame Bausteine | erledigt | ROADMAP 0b `ICleanupAction`, `ILibraryPathGuard`, `IArrClient`, `IKeepExceptions`. Rest: R-N2 (Endpunkte von `IArrClient` gegen OpenAPI) |
| H-4 Anzeige-Felder, WebUI | teilweise | ROADMAP 0b „Anzeige“, „Users“, 0c „WebUI-Bereich“. Rest: R-M6 (`IItemCardDecorator` in `Data` kennt `ItemCard` nicht) |
| H-5 Ebenen | erledigt | D106 (4), DELETION_RULES Zeile 93, ROADMAP 0b `IKeepExceptions`/`CreateOrMergeAsync` |
| H-6 Papierkorb ohne Reaktivierung | erledigt | D106 (7), `TrashEntry.MediaFileId`, ROADMAP 0c |
| H-7 Gäste-Kontingent | erledigt | D106 (9), ROADMAP 0a (Backfill), 0b „Users“, DELETION_RULES Zeile 71 |
| H-8 Zusammenführen | erledigt | D106 (5), ROADMAP 0a `CleanupMergeParticipant`. Der Kommentar in `IItemMergeParticipant.cs` Zeile 52 sagt noch „Kandidat in `EXECUTING` ab M4“; das Nachziehen steht in 0a |
| M-1 `ActorId`, Codes, Glossar | erledigt | ROADMAP 0a `CleanupAuditEntry`, 0b „Fehlercodes“, ARCHITECTURE Zeile 52, 202, 207 |
| M-2 `Resume` bei angehaltenem Lauf | teilweise | ROADMAP 0c „Startschritt 12“ ist richtig, DELETION_RULES Zeile 99 und DATA_MODEL Zeile 192 sagen weiter „startet kein weiterer“ (R-M2) |
| M-3 `discard` über `Interrupted` | offen | D105 (3) unverändert. DATA_MODEL `Job` (Zeile 156) nennt `cleanup.run_discarded` nicht als zweite Bedeutung von `Interrupted`. Ein Satz dort reicht |
| M-4 Serienstatus | erledigt | `Item.SeriesStatus` (0a), TMDB-Refresh (0b), DELETION_RULES Zeile 68 |
| M-5 Auslöser „zurück in den DryRun“ | teilweise | (b) und (c) erledigt (0a Teilnehmer, 0b `LibraryService`). (a) offen: ein **gesperrter** User in fester Auswahl hat keine Andockstelle (`DryRunReason` kennt nur das Löschen über `user_set_changed`), der Pflichttest in DELETION_RULES §Tests „Feste Auswahl mit gesperrtem User → Regel zurück in den DryRun“ hat keinen Plan. Vorschlag wie im ersten Review: der Lauf erkennt es und ruft `ToDryRunAsync(…, "cleanup.rule.user_set_changed")`, Zeile in 0b „Regel-Auswertung“ |
| M-6 housekeeping | erledigt | ROADMAP 0a „Aufbewahrung“ (Plätze 72 bis 78 zwischen `jobs` 70 und `media-version-tombstones` 80 passen zu `RetentionSteps.cs`) |
| M-7 §3 alte Verträge | teilweise | ARCHITECTURE §3 Zeile 95 und DELETION_RULES Zeile 69 erledigt. DELETION_RULES §Parallelbetrieb (Zeile 101) nennt weiter `IHistorySync.GetActiveSessionsAsync` und „wartet EXECUTING bis zu 30 min“ ohne Freigabe des Lauf-Locks (R-N1) |
| M-8 Papierkorb-Felder, Pfadprüfung | erledigt | ROADMAP 0a `TrashEntry`, 0b `ILibraryPathGuard` |
| M-9 Client-Events | erledigt | ROADMAP 0b „Client-Events“. Die Zeile in ARCHITECTURE §7 (Zeile 219) nennt die Typnamen noch nicht, unkritisch |
| M-10 Regel geändert bei mehreren Regeln | erledigt | `ReleaseForRuleAsync`, DELETION_RULES Zeile 95 |
| M-11 `item-purge` mit Kandidat | erledigt | DATA_MODEL Zeile 101, ROADMAP 0a Tests |
| M-12 Webhook nach eigenem `DeleteViaArr` | erledigt | ROADMAP 0c (Test Webhook-Teil-Scan), DELETION_RULES Zeile 112 |
| N-1 Filter auf `bool` | erledigt | ROADMAP 0a `KeepMark` (Provider-Test) |
| N-2 verwaiste Zeile | erledigt | ROADMAP Zeile 325 am Ende von M4 |
| N-3 `JobTargetTypes`, Start von Hand | erledigt | `JobTargetTypes.CleanupRule`, `POST /cleanup/rules/{id}/run` |
| N-4 Limits bei `MediaVersion` | erledigt | ROADMAP 0a `CleanupRule` |
| N-5 `KeepMark.Reason` | erledigt | ROADMAP 0a `CleanupAuditEntry`, 0b Events |
| N-6 Begriffe | erledigt | ARCHITECTURE §1 Zeile 52 |

---

## Neue Befunde

### Blocker

#### R-B1: `cleanup-run` in `OnePerTarget` braucht eine Migration, und die Läufe ohne Regel haben kein Ziel
- **Ort:** ROADMAP 0b „Jobs und Locks“: „`cleanup-run` in `OnePerTarget` (ein aktiver Lauf je Regel) … `UnmonitorOnly` und `Resume` ohne Regel-Ziel, eigener Platz je Trigger“. ROADMAP 0a: „eine Migration je Provider … `AddCleanup`“. 0c „Startschritt 12“ und „Nachlauf eines Restores“ legen beide einen `UnmonitorOnly` an. Code: `JobConfiguration.ActivePerTargetFilter` nennt die Arten wörtlich (`"Kind" IN ('library-delete', 'item-purge')`). `JobScheduler.EnqueueAsync` (Zeilen 99 bis 106) sucht bei `OnePerTarget` nach `TargetType == request.TargetType && TargetId == request.TargetId`, mit `null` also nach `IS NULL`.
- **Befund:**
  1. `JobKinds.OnePerTarget` um `cleanup-run` zu erweitern, ohne den Filter zu ändern, lässt die DB-Sicherung weg (der Kommentar in `JobConfiguration` nennt den Index als zweite Linie hinter dem Scheduler). Den Filter zu ändern ist eine Modelländerung mit Migration für beide Provider. Der Stufenplan legt die Job-Verträge aber in 0b, und 0b hat keine Migration.
  2. „Ohne Regel-Ziel“ heißt `TargetType = null`, `TargetId = null`. Der Scheduler behandelt alle solchen `cleanup-run` als **ein** Ziel: Stellt Startschritt 12 erst `Resume` und dann `UnmonitorOnly` ein, bekommt der zweite Auftrag die `jobId` des ersten (`Created: false`), und der Unmonitor läuft nicht. Dasselbe gilt, wenn der Nachlauf in Schritt 9 schon einen `UnmonitorOnly` angelegt hat und Schritt 12 einen zweiten will (dann ist das richtig, aber nur zufällig). Der Unique-Index greift bei `NULL` gar nicht (NULLs gelten in beiden Providern als verschieden). „Eigener Platz je Trigger“ ist nirgends als Wert festgelegt.
- **Folge:** `m4-candidates` (Handler, Startschritt, Nachlauf) müsste Ziel und Filter selbst festlegen und bräuchte `migrations: true`. Der Zuschnitt „keiner mit `migrations: true`“ kippt.
- **Vorschlag:** In 0a (Migration) und 0b (Verträge) festlegen:
  „`JobTargetTypes.CleanupRule` (Ziel = Regel) für `Schedule`/`Manual`, `JobTargetTypes.CleanupTrigger` für Läufe ohne Regel mit festen IDs `CleanupTriggerTargets.Resume` und `CleanupTriggerTargets.UnmonitorOnly` (Konstanten in `Core/Jobs`, wie die feste ID des Systemusers `deleted`). `IX_Job_ActivePerTarget` bekommt `'cleanup-run'` in die Liste der Arten (Migration `AddCleanup`). Test je Provider: `Resume` und `UnmonitorOnly` zugleich → zwei Jobs; zweiter `UnmonitorOnly` → dieselbe `jobId`; zwei Läufe derselben Regel → dieselbe `jobId`, auch neben einem angehaltenen (`WaitingForApproval`).“
  DATA_MODEL `Job` (Zeile 160) um `cleanup-run` ergänzen.

### Hoch

#### R-H1: Wartende Läufe belegen alle Job-Plätze
- **Ort:** D106 (1) („Lauf je Regel … Der `IJobLock` `cleanup-run` bleibt global, ausgeführt wird immer nur ein Kandidat zugleich“), D106 (8) („Der Lauf gibt den Lauf-Lock frei, während er bis zu 30 min auf eine Import-Quelle wartet“), ROADMAP 0a `CleanupRule.Schedule` („leer = `0 4 * * *`“). Code: `JobScheduler.MaxParallel = 4`, ein Platz wird für die ganze Laufzeit des Handlers belegt (`RunSlotAsync`), `SerialKey` serialisiert nur `MergeWhileQueued`-Arten je Ziel.
- **Befund:** Mit dem Standard-Zeitplan starten alle scharfen Regeln um 04:00. Jeder Lauf ist ein eigener Job mit eigenem Ziel, der Scheduler startet bis zu vier zugleich. Drei davon warten auf den globalen Lauf-Lock, und der vierte kann 30 min auf eine Quelle warten, ohne seinen Platz abzugeben. In dieser Zeit startet kein `scan`, kein `library-delete`, kein `item-purge`, kein `metadata-refresh` (auch kein `import-run`, auf den der wartende Lauf selbst wartet, falls er erst danach eingestellt wurde). Bei zwei bis drei Regeln bleibt ein Platz, aber mit `UnmonitorOnly` und `Resume` dazu ist die Grenze schnell erreicht.
- **Folge:** Im Parallelbetrieb mit mehreren Regeln stehen nachts alle anderen Jobs bis zu 30 min oder länger. Im schlimmsten Fall hält der Lauf, der auf einen `import-run` wartet, den Platz, den dieser `import-run` bräuchte.
- **Vorschlag:** In 0b, Host (`JobScheduler`, Engpass, also Welle 0):
  „Höchstens ein `cleanup-run` läuft zugleich (Seriell-Schlüssel je Art statt je Ziel, wie `scan` je Bibliothek). Weitere bleiben `Queued` und belegen keinen Platz. Der Lauf-Lock bleibt als Sicherung.“
  Dazu den Satz in D106 (1) ergänzen: „Läufe verschiedener Regeln laufen nacheinander.“ Test: fünf Regeln mit demselben Zeitplan → ein `Running`, ein `scan` startet daneben sofort.

#### R-H2: Löschen einer Regel ist nicht festgelegt
- **Ort:** ROADMAP 0a: „`CleanupRun` … RuleId? (`CASCADE` …)“, „`CleanupCandidateRule` (CandidateId, RuleId), beide `CASCADE`“. 0b: „`PUT/DELETE /cleanup/rules/{id}` … holen `cleanup-run` per `TryAcquire`“, `ReleaseForRuleAsync(ruleId, reason)`. DELETION_RULES §Lebenszyklus nennt „Regel geändert“, nicht „Regel gelöscht“. Code: `JobRetentionStep` löscht nur `Succeeded`/`Failed`/`Interrupted`.
- **Befund:**
  1. Eine Regel mit angehaltenem Lauf löschen: Die `CleanupRun`-Zeile fällt per `CASCADE` weg, der Job bleibt in `WaitingForApproval`. `approve`/`discard` adressieren den Lauf, den es nicht mehr gibt. `housekeeping` räumt den Job nie ab, die Aufgaben-Seite zeigt ihn für immer.
  2. `CleanupCandidateRule` `CASCADE` entfernt die Zeile der Regel still. Ein `Pending`-Kandidat ohne weitere Regel bleibt `Pending` mit der Aktion der gelöschten Regel. Ob er noch ausgeführt wird, hängt davon ab, wie `m4-candidates` die erneute Prüfung schreibt.
  3. Die Regel-CRUD gehört `m4-rules`, `ReleaseForRuleAsync` und die Läufe gehören `m4-candidates`. Ohne festen Ablauf ruft `m4-rules` Methoden auf, deren Verhalten bei Löschung keiner festgelegt hat.
- **Vorschlag:** In 0b als Teil von `CleanupRuleTransitions` (eine Stelle, Data/Cleanup):
  „`DeleteRuleAsync(db, ruleId)`: unter dem Lauf-Lock (`TryAcquire`, sonst 409 `cleanup.run_in_progress`). Zuerst `ReleaseForRuleAsync(ruleId, "rule")`, dann ein angehaltener Lauf der Regel → `Discarded`, sein Job → `Interrupted` mit `cleanup.run_discarded` (wie D105 (3)), dann die Regel löschen. Ein `Queued`-Lauf der Regel → `Interrupted` mit demselben Code. Lösch-Audit `Released` je Kandidat.“
  DELETION_RULES §Lebenszyklus: Punkt „Regel gelöscht“ mit diesem Satz. Test je Provider: Regel mit angehaltenem Lauf und einem `Pending`-Kandidaten löschen → kein Job in `WaitingForApproval`, Kandidat `RELEASED`.

### Mittel

#### R-M1: `CleanupRun` bleibt nach Absturz oder Restore auf `Running`
- **Ort:** ROADMAP 0c „Startschritt 12“ und „Nachlauf eines Restores“. ARCHITECTURE §9 Schritt 10 und `RestoreFollowUp` setzen nur `Job.State` auf `Interrupted`.
- **Befund:** Der Host kennt `CleanupRun` nicht. Nach einem Absturz oder Restore steht der Job auf `Interrupted`, die Lauf-Zeile aber weiter auf `Running`. `GET /cleanup/runs` zeigt einen Lauf, der nie endet, und eine Abfrage „läuft gerade ein Lauf der Regel“ über `CleanupRun` antwortet falsch.
- **Vorschlag:** In 0c beiden Schritten anhängen: „`CleanupRun` in `Running` → `Interrupted` (`FinishedAt` = jetzt).“ Test im bestehenden Restore-Test und einer für den Neustart.

#### R-M2: „Ein angehaltener Lauf hält alles an“ steht noch in zwei Docs
- **Dokument A** (`ROADMAP.md` 0c, D106 (1)): „ein angehaltener Lauf hält nur seine Regel an“, „ist ein Lauf der Regel angehalten, führt er nur den Unmonitor aus“.
- **Dokument B** (`DELETION_RULES.md` Zeile 99): „Solange ein Lauf angehalten ist, startet kein weiterer, es wird also nichts gelöscht.“ `DATA_MODEL.md` Zeile 192: „Solange ein Lauf angehalten ist, startet kein weiterer, außer `UnmonitorOnly` und `Resume` (werten nichts aus)“.
- **Dazu:** Nach einem Restore hält der Nachlauf nur Regeln „mit scharfen Kandidaten“ an. Eine scharfe Regel ohne Kandidaten zum Archiv-Zeitpunkt läuft um 04:00 normal und wertet gegen die alte Historie aus (D52: „Das Archiv kennt keine Wiedergaben seit dem Archiv-Zeitpunkt“). Gelöscht wird erst nach der Schonfrist, bei `GraceDays = 0` aber sofort.
- **Lösung:** Beide Sätze auf „… startet kein weiterer **Lauf dieser Regel** …“ ändern. Im Nachlauf einen angehaltenen Lauf für **jede scharfe Regel** anlegen (nicht nur für Regeln mit Kandidaten) und D106 (1) sowie ROADMAP 0c gleich formulieren. Alternativ `GraceDays ≥ 1` erzwingen (`cleanup.rule.action_invalid`) und den Restfall in D106 als hingenommen nennen.

#### R-M3: `PUT /libraries/{id}` wartet weiter im Request, Instanzwechsel ohne Lauf-Lock
- **Ort:** D106 (8): „Ordner-Entfernung holt `scan` (Try), `cleanup-run` (Try, sonst 409 `library.busy`) und `trash`“. Code: `LibraryService.UpdateAsync` Zeile 147 `locks.AcquireAsync(JobLockKeys.Trash, …)` (wartet, bei jedem `PUT`, nicht nur bei entfernten Ordnern). ROADMAP 0b: „beim Wechsel oder Entfernen von `ArrInstanceId` gehen `DeleteViaArr`-Regeln der Bibliothek in den DryRun“.
- **Befund:** (a) `trash` hält ein `trash-purge`-Job beim Löschen großer Dateien lange. Das `PUT` wartet so lange, gegen D62. (b) Der Instanzwechsel ändert Regeln, ohne den Lauf-Lock zu holen. Ein Kandidat mit `DeleteViaArr` kann gerade gegen die alte Instanz laufen, `ArrUnmonitorPending` bekommt die alte `ArrInstanceId` (das ist richtig, sollte aber ausdrücklich so sein).
- **Vorschlag:** In 0b „Jobs und Locks“: „`trash` per `TryAcquire` (sonst 409 `library.busy`), nur bei entfernten Ordnern. Wechsel oder Entfernen von `ArrInstanceId` holt `cleanup-run` per `TryAcquire` (sonst 409 `library.busy`). Offene Unmonitors bleiben bei der alten Instanz.“ Lock-Katalog Zeile 343 entsprechend.

#### R-M4: `ArrUnmonitorPending.ArrInstanceId` `CASCADE` verwirft Unmonitor-Pflichten still
- **Ort:** ROADMAP 0a `ArrUnmonitorPending` („ArrInstanceId (`CASCADE`)“), `Integrations/CLAUDE.md` („Instanz löschen, solange eine Bibliothek sie nutzt → 409 `arr.instance_in_use`“).
- **Befund:** Nach R-M3 (b) oder einer Bibliotheksänderung nutzt keine Bibliothek die Instanz mehr. Sie lässt sich löschen, und alle offenen Unmonitors fallen ohne Hinweis weg. *arr lädt die gelöschten Dateien neu, genau der Fall, den D106 (3) verhindern soll.
- **Vorschlag:** `RESTRICT` statt `CASCADE`. `ArrInstanceService.DeleteAsync` → 409 `arr.instance_in_use` auch bei offenen Zeilen in `ArrUnmonitorPending` (Hinweistext: Unmonitor ausstehend). Oder `CASCADE` behalten und vorher `AdminNotice` `cleanup.unmonitor_pending` mit Zahl und Instanz. Gehört in 0a (FK) bzw. 0b (Code in `Integrations`, keinem M4-Plan zugeordnet außer `m4-arr-delete`).

#### R-M5: `ScanJobParameters.DeletedFileIds` gibt es nicht, Grabstein-Regel hat nur eine Frist
- **Ort:** ROADMAP 0c: „`ScanJobParameters.DeletedFileIds` **bleibt** als Beschleuniger, `Merge` vereinigt sie auch in einen Voll-Scan“. 0b `CleanupScanRequests.EnqueueAsync` „mit `Folders` und `DeletedFileIds`“. Code: `ScanJobParameters(Folders, Trigger)` ohne das Feld, `Merge` gibt bei wartendem Voll-Scan `queued` unverändert zurück. `LibraryScanner.ApplyRemovals` und `ApplyTombstonesAsync` arbeiten nur mit `now − MissingGraceDays`, `MediaVersionTombstones.ApplyAsync(db, items, cutoff, now, …)` (Data/Items) nimmt keine Datei-IDs.
- **Befund:** 0b braucht das Feld schon (Bausteine), 0c ändert `Merge`. `JobContracts.cs` ist Engpass. Für Scope `MediaVersion` muss die Version „sofort“ Grabstein werden. Das ist eine Änderung an `MediaVersionTombstones` (Data/Items, genutzt von Scanner und `housekeeping`), die der Stufenplan nicht nennt.
- **Vorschlag:** 0b: „`ScanJobParameters.DeletedFileIds` (Liste, leer = keine) in `JobContracts.cs`.“ 0c: „`Merge` vereinigt `DeletedFileIds` immer, auch in einen Voll-Scan. `MediaVersionTombstones.ApplyAsync` bekommt die Menge sofort entfernter Datei-IDs, für sie gilt keine Frist.“ Test im bestehenden 0c-Paket: Scope `MediaVersion`, eine von zwei Versionen gelöscht → Grabstein im selben Scan.

#### R-M6: `IItemCardDecorator` in `Data` kann `ItemCard` nicht kennen
- **Ort:** ROADMAP 0b „Anzeige“: „`ItemCard.DeleteAt?` und `ItemView.Cleanup?` (`CleanupBadge(…)`) über einen Erweiterungspunkt `IItemCardDecorator` (Data/Items …, Umsetzung `Cleanup`)“. Code: `ItemCard`/`ItemView` sind Records in `Snugshelf.Metadata/Items/ItemService.cs`. Richtung `Metadata → Data → Core` (ARCHITECTURE §3, `Layering.cs`), `Snugshelf.Cleanup` referenziert nur `Data`.
- **Befund:** Ein Interface in `Data` kann keine `ItemCard` dekorieren, und `Cleanup` kann `ItemService` nicht sehen. Je nach Lesart baut `m4-candidates` den Vertrag um oder `ItemService` wird doch geändert, was 0b vermeiden will.
- **Vorschlag:** „`CleanupBadge(DeleteAt, Action, KeptByMe, Locked, RuleNames?)` in `Core/Cleanup`. `Data/Items/IItemBadgeSource.GetAsync(db, ItemViewer, itemIds) → IReadOnlyDictionary<Guid, CleanupBadge>` (eine Abfrage je Seite). `ItemService.CardsAsync` und die Detailabfrage rufen alle registrierten Quellen und setzen `ItemCard.DeleteAt` bzw. `ItemView.Cleanup`. Die Änderung an `ItemService` macht 0b einmal.“ Regelnamen nur für Admins über `ItemViewer.IsAdmin`.

#### R-M7: `ItemVisibilityTests` ist eine gemeinsame Datei für zwei Welle-1-Pläne
- **Ort:** Root-`CLAUDE.md`: „Wer Items direkt liest, steht in `tests/Snugshelf.ArchitectureTests/ItemVisibilityTests` (Liste mit Grund, gleich in DATA_MODEL ‚Altersfreigabe‘)“. ROADMAP „Paralleles Arbeiten“: „Tests einer zentralen Datei, die ein Plan ändert, stehen mit in seinen `touches`“.
- **Befund:** `ICleanupMatcher` (Snapshots aller Items der Regel, `m4-rules`), `IKeepExceptions` (Vorfahren und Nachkommen, 0b), der erneute Prüfweg und der Hub (`m4-candidates`), `ICleanupFileRemovals.ListAsync` und die Teilnehmer lesen Items ohne `VisibleItemsFor` (sie brauchen alle Items, auch entfernte). Tragen zwei Pläne das in dieselbe Liste ein, ist das ein Konflikt in einer gemeinsamen Datei, und `merge-check` meldet sie bei dem Plan, der sie nicht in `touches` hat.
- **Vorschlag:** In 0b die Einträge für alle Cleanup-Typen vorab anlegen (auch für die Platzhalter `CleanupMatcher`, `CleanupRunHandler`, `SoonDeletedHub`) samt Grund und gleicher Zeile in DATA_MODEL „Altersfreigabe“. Welle-1-Pläne ändern die Liste nicht.

### Niedrig

#### R-N1: Alte Formulierungen in §9 und §Parallelbetrieb
- `ARCHITECTURE.md` §9 Zeile 332 „**Schritt 12 (GAP-6, D62):** … einen `cleanup-run` mit `Parameters.resume = true`“ widerspricht ROADMAP 0b `CleanupRunJobParameters(Trigger, RunId?, CandidateIds?)` (der erste Review B-1: „nie `resume: bool`“). Ersetzen durch „mit Trigger `Resume` und den Kandidaten in `Parameters` (`CleanupRunJobParameters`), dazu ein `UnmonitorOnly`, wenn `ArrUnmonitorPending` Zeilen hat“.
- `DELETION_RULES.md` Zeile 101 nennt `IHistorySync.GetActiveSessionsAsync` (im Code liefert `SyncItemsAsync` → `HistorySyncResult` mit `Active`, ARCHITECTURE Zeile 95) und „wartet EXECUTING bis zu 30 min“ ohne den Zusatz aus D106 (8), dass der Lauf-Lock dabei frei ist. Beide Sätze an D106 (8) und §3 angleichen.

#### R-N2: Ort der Verträge mit `db`-Parameter und Endpunkte von `IArrClient`
- `IKeepExceptions.FindAsync(db, …)`, `ICleanupFileRemovals.RecordAsync(db, …)` und `ICleanupCandidates` (Audit in derselben Transaktion) brauchen `SnugshelfDbContext`, liegen also in `Data/Cleanup`, nicht in `Core/Cleanup` (der Stufenplan nennt für `ICleanupCandidates` „Core/Cleanup“). Einmal im Stufenplan festlegen, sonst entscheidet das der erste Plan, der es braucht.
- `ArrApi` kennt heute `system/status`, `rootfolder`, `series`, `episodefile?seriesId=`, `movie`. Für die lesenden `IArrClient`-Methoden aus 0b fehlen `GET /api/v3/moviefile?movieId=`, der Monitored-Stand von Episoden (`GET /api/v3/episode?seriesId=`) und das `seasons`-Array einer Serie (`GET /api/v3/series/{id}`). `FindAsync(externalIds)` muss mangels gespeicherter *arr-IDs über die ganze Liste (`GET /movie`, `GET /series`) gehen. Nach D34 vor 0b gegen `src/*.Api.V3/openapi.json` prüfen und Fixtures in `tests/fixtures/arr/` anlegen.

---

## Kernfrage: Kann Welle 1 nach dieser Welle 0 parallel arbeiten?

Ja, wenn R-B1, R-H1, R-H2 und R-M6 in 0a/0b stehen. Dann bleibt der Zuschnitt aus ROADMAP Zeile 307 gültig: Kein Plan braucht `migrations: true`, `JobContracts.cs`, `JobScheduler.cs`, `ItemService.cs`, `LibraryService.cs` und `ItemVisibilityTests` ändert nur Welle 0. Ohne R-B1 braucht `m4-candidates` eine Migration (Job-Index). Ohne R-H2 schreiben `m4-rules` und `m4-candidates` dieselbe Übergangslogik.

## Bestätigt (kein Befund)

- `PurgeBatch.IsFinal` und `PurgeReason.FolderRemove` reichen für den Teilnehmer `cleanup` (letzter Batch von `library-delete` ohne Items, Regeln ohne Bibliothek vor dem `CASCADE` finden). `ItemPurger` holt `cleanup-run` und bei `library-delete` `trash` schon.
- `IUserDeletionStep` hat `UserDeletionContext.ActorId`, D105 (4) ist also umsetzbar. Die Kern-Schritte stehen in einer statischen Liste (`CoreUserDeletionSteps.All`); ein Schritt in `Data/Cleanup` gehört dort hinein, so wie `Import.ImportUserDeletionStep`.
- `IRestoreFollowUpStep` läuft nach „Jobs auf `Interrupted`“ im selben Kontext: Jobs in `WaitingForApproval` und `Queued` lassen sich dort direkt anlegen. `IStartupStep` Platz 12 ist reserviert.
- Die Aufbewahrungsplätze 72 bis 78 liegen zwischen `jobs` (70) und `media-version-tombstones` (80), die Änderung am Grabstein-Schritt (Kandidat zeigt auf Version) passt zum Kommentar in `RetentionSteps.cs` Zeile 17.
- `Snugshelf.Cleanup` steht in `Layering.cs` und referenziert nur `Data`. `IArrClient` in Core passt dazu.

## Umfang

- Gelesen: ROADMAP M4 und „Paralleles Arbeiten“ ganz, D105, D106, DELETION_RULES ganz, DATA_MODEL Zeilen 25 bis 200, ARCHITECTURE §1, §3, §5, §7, §9 in den genannten Zeilen, 17 Code-Dateien (oben). Keine Websuche.
- Nicht geprüft: die Agenten-Worktrees unter `.claude/worktrees` (laut Auftrag veraltet), der Text von `src/Snugshelf.Cleanup/CLAUDE.md` (gibt es noch nicht, entsteht in 0b).
- Sicherheit: hoch für R-B1, R-H1, R-M3, R-M5, R-M6 (am Code belegt), mittel für R-H2, R-M1, R-M2, R-M4, R-M7 (aus Schema und Doku abgeleitet), mittel für R-N2 (die *arr-Endpunkte sind nicht gegen die OpenAPI-Datei geprüft).
