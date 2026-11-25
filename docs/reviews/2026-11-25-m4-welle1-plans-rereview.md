# Re-Review M4 Welle 1: Pläne `m4-rules`, `m4-candidates`, `m4-actions`, `m4-arr-delete` nach Welle 0b (2026-11-25)

**Geprüft:** die vier Pläne in `.claude/plans/` (Stand nach Einarbeitung) gegen das Review `docs/reviews/2026-11-25-m4-welle1-plans.md`
und den **noch nicht committeten** Arbeitsbaum der „Welle 0b der Welle 1“: `src/Snugshelf.Cleanup/Runs/CleanupStepLoop.cs`,
`Runs/CleanupRunJobHandler.cs`, `CleanupModule.cs`, `Actions/CleanupActionContracts.cs`, `Core/Integrations/IArrClient.cs`,
`Integrations/Arr/ArrClient.cs`, `Data/Cleanup/{CleanupCandidates,CleanupFileRemovals,CleanupRuleTransitions,ItemCleanupInfo,CleanupUserDeletionStep}.cs`,
`Core/Cleanup/CleanupContracts.cs`, `Core/Entities/Cleanup.cs`, `Core/Jobs/JobContracts.cs`, `Server/Jobs/JobScheduler.cs`,
`Data/InProcessJobLock.cs`, `Server/Api/CleanupRunEndpoints.cs`, `tests/Snugshelf.ArchitectureTests/ItemVisibilityTests.cs`,
`tests/Snugshelf.IntegrationTests/Cleanup/CleanupStepLoopTests.cs`, `…/Cleanup/CleanupApiTests.cs`, `…/Arr/ArrTests.cs`,
`…/Jobs/JobSchedulerTests.cs`, `tests/Snugshelf.Cleanup.Tests/Snugshelf.Cleanup.Tests.csproj`, `web/src/i18n/locales/*/cleanup.json`;
Doku `docs/ROADMAP.md` › M4, `docs/features/DELETION_RULES.md` (Lebenszyklus, Parallelbetrieb, Aktionen, Sicherheitsnetze, §Tests),
`docs/features/DATA_MODEL.md` Z. 214, `src/Snugshelf.Cleanup/CLAUDE.md`, `src/Snugshelf.Integrations/CLAUDE.md`, `src/Snugshelf.Server/Jobs/CLAUDE.md`.

**Stufen** wie im Vorbild: **B** = vor dem Commit der Welle 0b beheben (Vertrag fehlt oder liegt in fremden `touches`),
**H** = vor dem `claim` im Plantext klären, **M** = im Plan klären, Folge begrenzt, **N** = Klarstellung.
IDs dieses Re-Reviews mit Präfix `R-`.

## Kurzfassung

- **Urteil: bereit mit Auflagen.** Die neun Punkte aus der Welle 0b sind im Code vorhanden und von den Plänen nutzbar.
  Zwei Lücken liegen aber in der neuen Schritt-Schleife (`Runs/` gehört `m4-candidates`, die anderen Pläne testen durch sie),
  deshalb vor dem Commit der 0b beheben (R-B1, R-B2). Dazu kommen fünf Punkte, die die Pläne vor dem `claim` im Text festlegen
  müssen (R-H1 bis R-H5).
- **Zählung:** 2 B, 5 H, 8 M, 10 N.
- **Antworten auf die Prüffragen:**
  1. **Blocker und H-1/H-6/N-6/N-7 im Code:** B-1 ja (`ICleanupUnmonitors`, `NoCleanupUnmonitors`, Aufruf in `CleanupRunJobHandler` Z. 30,
     Registrierung `CleanupModule` Z. 31, die echte Umsetzung in `ArrDeleteModule` gewinnt, weil die Methode zuletzt läuft, Z. 42).
     B-2 ja (`CleanupStepResult.Unmonitor/UnmonitorDone/TrashEntries`, `CleanupStepLoop`), aber mit R-B1, R-B2, R-H5, R-M1, R-M2.
     B-3 ja (`GetEpisodesAsync`, `ListEntriesAsync`, Spec-Stand im Kommentar `ArrClient.cs` Z. 11 bis 14), mit R-M5. B-4 und H-8 ja
     (keine Prüfung auf 501 oder `NotSupportedException` mehr in `tests/`, nur ein veralteter Kommentar, R-N1). B-5 ja
     (`CleanupAudit.Add` ohne Kandidat, `CleanupUserDeletionStep` Z. 42 nutzt es). H-1 ja (`ItemVisibilityTests` Z. 29 bis 32, DATA_MODEL Z. 214).
     H-6 ja (`JobScheduler` Z. 324 bis 331, Test `A_handler_that_parks_its_own_job_stays_waiting_without_finished_at`), aber
     `approve` kann den Job danach nicht wecken (R-H1). N-6 ja (`CleanupErrors.FileAccessDenied`, Texte de/en Z. 86). N-7 ja
     (`CleanupPlan.FailedCode`), aber der Plan ruft es vor `BeginExecutingAsync`, wo `FailAsync` wirft (R-H2).
     **Fehlende Verträge:** Wer schreibt das Audit `Unmonitored` im Schritt (R-B2)? Wie hält der Papierkorb-Lock über den Commit
     (R-H5)? Wie wird ein wartender Job wieder `Queued` (R-H1)?
  2. **Übrige Befunde im Plantext:** H-2, H-3, H-4, H-5, H-7, H-9, M-1 bis M-14, N-1 bis N-5, N-8 sind eingearbeitet, kein Plan muss
     raten. Ausnahmen: H-3 nur halb (das Client-Event trägt weiter `DeleteAt`, R-M8), H-4 ohne Auslöser für `RetryAsync` (R-M3), H-7
     ohne Lösung für den Absturz zwischen `rename` und Commit (R-H4). M-10 widerspricht ROADMAP Z. 323 (R-M6). N-9 ist bewusst im Nachzug.
  3. **`touches`/`shared`:** keine Überschneidung der `touches`. Es fehlt `tests/Snugshelf.Cleanup.Tests/packages.lock.json` bei
     `m4-actions` (Mono.Cecil für den Architekturtest, R-M7). `Data/Cleanup/CleanupRuleTransitions.cs` ändern zwei Pläne (R-N9).
     `CleanupStepLoopTests.cs`/`JobSchedulerTests.cs` fehlen in der Liste „nicht ändern“ (R-N4).
  4. **Allein testbar, Merge-Reihenfolge:** ja für alle vier, wenn `m4-candidates` in jedem Test ein eigenes `ICleanupUnmonitors`
     registriert (nach dem Merge von `m4-arr-delete` läuft sonst der echte Prozessor gegen *arr, R-N5). Die Reihenfolge
     `m4-arr-delete` → `m4-actions` → `m4-rules` → `m4-candidates` passt. Kein Plan muss fremde Dateien ändern, sobald R-B1/R-B2/R-H5
     in der 0b liegen (sonst müssten `m4-actions`/`m4-arr-delete` `Runs/CleanupStepLoop.cs` aus den `touches` von `m4-candidates` ändern).
- **Die drei wichtigsten Befunde:**
  - **R-B1:** `CleanupStepLoop.FinishAsync` speichert mit dem Abbruch-Token des Jobs. Fährt der Server herunter, nachdem *arr die
    Datei schon gelöscht hat, fehlen `FilesDeleted` und die Unmonitor-Pflicht. Der Kandidat endet dann für immer in `arr_mismatch`,
    und *arr lädt die Datei neu.
  - **R-H1:** `approve` kann einen Job in `WaitingForApproval` nicht wieder starten: `IJobScheduler` kennt nur `EnqueueAsync`, das
    für dasselbe Ziel den wartenden Job zurückgibt, und eine direkte Änderung auf `Queued` sieht die Warteschlange erst nach einem Neustart.
  - **R-H3/R-H4:** Stürzt der Prozess zwischen dem Seiteneffekt (`DELETE episodefile`, `rename`) und dem Commit ab, kann
    keiner der beiden Automaten den Stand wiederfinden.

## Blocker (vor dem Commit der Welle 0b)

### R-B1: `FinishAsync` speichert mit dem Abbruch-Token, nach dem Seiteneffekt geht der Stand verloren
- **Plan:** `m4-arr-delete`, `m4-actions` (Folgen), `m4-candidates` (Besitzer von `Runs/`).
- **Ort:** `src/Snugshelf.Cleanup/Runs/CleanupStepLoop.cs` Z. 67 bis 101: `CreateDbContextAsync(cancellationToken)`, `BeginTransactionAsync(cancellationToken)`,
  `RecordAsync(…, cancellationToken)`, `SaveChangesAsync(cancellationToken)`, `CommitAsync(cancellationToken)` mit dem Token des Jobs.
  Zum Vergleich `Server/Jobs/JobScheduler.cs` Z. 316 bis 332: Der Endzustand wird dort mit `CancellationToken.None` geschrieben.
- **Problem:** Das Herunterfahren bricht den Token ab (`JobScheduler` Z. 296). Hat die Aktion ihren Schritt schon ausgeführt
  (`DELETE /episodefile/{id}`, `rename`, `File.Delete`) und gibt ihr Ergebnis zurück, wirft `FinishAsync` beim ersten DB-Aufruf
  `OperationCanceledException`, und nichts davon wird gespeichert. Danach:
  - Bei `DeleteViaArr` gibt es weder `FilesDeleted` noch `ArrUnmonitorPending`. `Resume` ruft `PrepareAsync`. Dort fehlt die
    *arr-Datei, steht aber nicht in `FilesDeleted`, also `cleanup.arr_mismatch`. Das ist nach `m4-candidates` › `RetryAsync` nicht
    wiederholbar, der Kandidat bleibt `Failed`. Ohne Pflicht bleibt der Eintrag monitored, und *arr lädt die Datei neu. Genau das
    sollen D106 (3) und der Test „Abbruch nach `DELETE episodefile` … Neustart setzt beim Unmonitor fort“ (DELETION_RULES §Tests) verhindern.
  - Bei `MoveToTrash` liegt die Datei im Papierkorb, aber ohne `TrashEntry`. `trash-purge` löscht sie nie und meldet sie nur.
  - Der Test `An_aborted_step_…` (`CleanupStepLoopTests` Z. 151 ff.) bricht mit einer `IOException` in der Aktion ab, nicht mit dem Token
    nach einem gelungenen Schritt. Deshalb deckt er den Fall nicht auf.
- **Vorschlag:** In `FinishAsync` alle DB-Aufrufe mit `CancellationToken.None` (Kommentar: „nach dem Seiteneffekt nie abbrechen,
  wie `JobScheduler.RunAsync`“). Den Teil-Scan nach dem Commit ebenfalls, oder ausdrücklich dem Scanner überlassen
  (`ICleanupFileRemovals.ListAsync` holt es nach). Den Token erst **vor** dem nächsten `ExecuteStepAsync` prüfen (Z. 48 bleibt).
  In den Vertrag von `ICleanupAction.ExecuteStepAsync` aufnehmen: „Nach dem ersten Seiteneffekt nicht mehr auf den Token reagieren,
  sondern das Teil-Ergebnis zurückgeben (`Deleted` bis hier, ggf. `FailedCode`)“. Neuer Test in `CleanupStepLoopTests`: Die Aktion
  bricht den `CancellationTokenSource` selbst ab und liefert dann eine gelöschte Datei samt `Unmonitor`. Erwartet: `FilesDeleted` und
  `ArrUnmonitorPending` stehen in der DB, danach `OperationCanceledException`.

### R-B2: Das Lösch-Audit `Unmonitored` im Schritt hat keinen Schreiber
- **Plan:** `m4-arr-delete`.
- **Ort:** `m4-arr-delete` › Automat („Lösch-Audit `Unmonitored` über `CleanupAudit.Add` ohne Kandidat (B-5)“); `CleanupActionContracts.cs`
  Z. 34 bis 39 („eine Aktion speichert nichts selbst“, `ExecuteStepAsync` ohne `SnugshelfDbContext`); `CleanupStepLoop.cs` Z. 77 bis 82
  (`UnmonitorDone` löscht nur die Zeile); Audit-Arten `Unmonitored` in ROADMAP Z. 274.
- **Problem:** Ein Unmonitor im Schritt `Unmonitored` hat keinen Weg ins Audit. Die Aktion hat keinen Kontext, die Schleife schreibt kein
  Audit, und `CleanupStepResult` hat kein Feld dafür. Nur `ArrUnmonitorProcessor` (eigener Kontext) könnte es, aber nur für
  Pflichten, die er selbst abarbeitet. Die Schleife liegt in den `touches` von `m4-candidates`, `m4-arr-delete` kann sie nicht ergänzen.
- **Vorschlag:** In der 0b: Die Schleife schreibt bei `UnmonitorDone` je gelöschter `ArrUnmonitorPending`-Zeile
  `CleanupAudit.Add(db, Unmonitored, execution.ItemId, id, runId, null, now, { arrInstanceId, kind })`. Die Zeilen vorher lesen statt nur
  `ExecuteDeleteAsync`, `runId` kommt aus dem Kandidaten. Gibt es keine Zeile (Pflicht nie angelegt, R-H3), trotzdem ein Eintrag mit
  `kind` aus dem Kandidaten. Der Prozessor nutzt dieselbe Detail-Form. Test in `CleanupStepLoopTests` „Unmonitor erledigt → genau ein
  Audit `Unmonitored` mit `arrInstanceId`“. Plantext `m4-arr-delete` anpassen: „Audit im Schritt schreibt die Schleife, im Prozessor er selbst“.

## Hoch

### R-H1: `approve` kann einen Job in `WaitingForApproval` nicht wecken
- **Plan:** `m4-candidates`.
- **Ort:** `m4-candidates` › `approve` („Job `WaitingForApproval` → `Queued` mit `RunId`“) und › Fertig („`approve` → `Queued` → läuft
  weiter“); DELETION_RULES Z. 99 („Job zurück auf `Queued`“); `Core/Jobs/JobContracts.cs` Z. 107 bis 110 (`IJobScheduler` nur
  `EnqueueAsync`); `JobScheduler.cs` Z. 99 bis 106 (für `OnePerTarget` liefert `EnqueueAsync` die ID des wartenden Jobs, `Created: false`)
  und Z. 132 bis 133 (nur neue Jobs kommen in die Warteschlange); Z. 25 (`Queued` liest der Scheduler nur beim Start ein).
- **Problem:** Wer die Zeile per `ExecuteUpdate` auf `Queued` setzt, sieht sie erst nach dem nächsten Neustart laufen. Ein
  `EnqueueAsync` desselben Ziels bekommt den wartenden Job zurück und startet nichts. Der Plan muss sonst den Host ändern
  (`JobScheduler.cs`, `Core/Jobs/`), und beide stehen in keinem `shared`. Betrifft auch die Läufe, die `CleanupRestoreFollowUpStep` anlegt.
- **Vorschlag:** Vorzugsweise in der 0b: `IJobScheduler.ReleaseWaitingAsync(Guid jobId, string? parameters, CancellationToken)`
  (bedingtes Update `WaitingForApproval` → `Queued`, dann in die Warteschlange, `JobChanged`). `RecordingScheduler` in
  `Integrations.Tests/ArrScanDebouncerTests.cs` bekommt den Rumpf. Test in `JobSchedulerTests`: geparkter Job → `ReleaseWaitingAsync` →
  läuft mit neuen `Parameters`. Ersatzweise ohne Host-Änderung im Plan festlegen: `approve` setzt den alten Job wie `DiscardAsync` auf
  einen Endzustand (`Succeeded`, `FinishedAt`) und stellt `ForRule(ruleId, trigger, runId)` neu ein, `CleanupRun.JobId` = neuer Job.
  DELETION_RULES Z. 99 und den Fertig-Test entsprechend fassen.

### R-H2: Plan-Fehler vor `BeginExecutingAsync`: `FailAsync` wirft für `Pending`
- **Plan:** `m4-candidates`.
- **Ort:** `m4-candidates` › Ziel 3 › Limits („`PrepareAsync` je Kandidat (`CleanupPlan.FailedCode` → `FailAsync` vor den Limits)“) und
  › Ausführen („`BeginExecutingAsync` …, dann `CleanupStepLoop.ExecuteAsync`“); `Data/Cleanup/CleanupCandidates.cs` Z. 235 bis 250 und
  Z. 276 bis 282 (`FailAsync` nur aus `Executing`, sonst `InvalidOperationException`); `CleanupStepLoop.cs` Z. 39 bis 43 (Plan-Fehler über
  `FinishAsync` → `FailAsync`, Kandidat muss `Executing` sein).
- **Problem:** Die Limits brauchen `PrepareAsync` für Kandidaten, die noch `Pending` sind. Ein Plan-Fehler dort (`arr_mismatch`,
  `action_unavailable`) lässt sich mit dem vorhandenen Übergang nicht abbilden. Wer zuerst `BeginExecutingAsync` ruft, markiert auch
  Kandidaten als `Executing`, die das Limit dann anhält.
- **Vorschlag:** `m4-candidates` ergänzt `ICleanupCandidates.FailPendingAsync(db, candidateId, code, message, now)` (`Pending` → `Failed`,
  Audit `Failed`, `AdminNotice` wie `FailAsync`, gemeinsame private Methode) und legt fest: Plan-Fehler vor den Limits → `FailPendingAsync`.
  Die Schleife bekommt dann nur noch Pläne ohne `FailedCode`. Den Zweig Z. 39 bis 43 für `Resume` behalten, dort ist der Kandidat `Executing`.

### R-H3: `DeleteViaArr`: Absturz zwischen `DELETE …file` und Commit
- **Plan:** `m4-arr-delete`.
- **Ort:** `m4-arr-delete` › `PrepareAsync` („jede *arr-Datei … muss genau einer `MediaFile` … entsprechen, sonst `cleanup.arr_mismatch`“,
  „Beim Retry: fehlen genau die `FilesDeleted` → keine Abweichung“) und › `ExecuteStepAsync`; `CleanupFileRemovals.cs` Z. 40
  (Pflicht nur bei `known.Count > 0`); DELETION_RULES Z. 88.
- **Problem:** Auch mit R-B1 bleibt der harte Absturz (SIGKILL, OOM, Stromausfall) zwischen der HTTP-Antwort und dem Commit. Der nächste
  `PrepareAsync` sieht eine `MediaFile` des Kandidaten, die *arr nicht mehr kennt und die nicht in `FilesDeleted` steht, also
  `arr_mismatch`. Der Kandidat bleibt endgültig `Failed`, die Pflicht wurde nie angelegt, und *arr lädt die Datei neu.
- **Vorschlag:** Im Plantext festlegen: Bei `Step ≥ FilesDeleting` gilt eine `MediaFile`, die *arr nicht mehr meldet **und** die am
  Pfad fehlt (`File.Exists` über `ILibraryPathGuard`), als von uns gelöscht. Der Schritt meldet sie in `Deleted` samt `Unmonitor`.
  `arr_mismatch` bleibt für Dateien, die auf der Platte liegen, *arr aber nicht kennt, und für Pfad- oder Größenabweichungen.
  Test „Abbruch nach `DELETE episodefile` **vor** dem Commit (Fake-Handler zählt den Request, Schleife wirft danach) → Fortsetzen ohne
  `arr_mismatch`, Pflicht angelegt“.

### R-H4: `MoveToTrash`: Das Ziel ist nach einem Absturz nicht wiederzufinden
- **Plan:** `m4-actions`.
- **Ort:** `m4-actions` › MoveToTrash („Ziel `…/.snugshelf-trash/<yyyy-MM-dd>/<TrashEntry.Id>/<relativer Pfad>`“, „Retry gleicht über
  ‚Datei liegt am `TrashPath` der Zeile bzw. am erwarteten Ziel‘ ab“), › Gemeinsam („Beim Retry fehlen genau die `FilesDeleted`“);
  `CleanupStepLoop.cs` Z. 83 bis 88 (die Zeile entsteht erst im Commit nach dem Schritt).
- **Problem:** `TrashEntry.Id` ist eine neue GUIDv7 je Versuch (`Entity`). Ist nach dem `rename` nichts gespeichert, gibt es weder eine
  Zeile noch ein berechenbares „erwartetes Ziel“. Der Retry findet die Quelle nicht mehr. Wer sie wie `DeleteFiles` als „schon fehlend =
  gelöscht“ zählt, legt nie einen `TrashEntry` an. Die Datei ist im UI dann nicht wiederherstellbar, und `trash-purge` meldet sie jede Nacht.
- **Vorschlag:** Den Ordner aus stabilen IDs bilden: `.snugshelf-trash/<yyyy-MM-dd>/<CandidateId:N>-<MediaFileId:N>/<Dateiname>`
  (eindeutig, auch zweimal am Tag: ein neuer Kandidat hat eine neue ID). Beim Retry fehlt die Quelle: unter
  `.snugshelf-trash/*/<CandidateId:N>-<MediaFileId:N>/` suchen (alle Datumsordner, weil der Retry an einem anderen Tag laufen kann).
  Gefunden → `Deleted` + `TrashEntry` mit diesem Pfad, nicht gefunden → `Deleted` ohne Zeile plus `AdminNotice`. Test mit echtem
  Dateisystem: verschieben, Schleife vor dem Commit abbrechen, erneut ausführen → genau ein `TrashEntry` am vorhandenen Ziel.

### R-H5: Der `trash`-Lock deckt den Commit der Papierkorb-Zeile nicht ab
- **Plan:** `m4-actions` (Lock), `m4-candidates` (Besitzer der Schleife).
- **Ort:** `m4-actions` › MoveToTrash („hält `JobLockKeys.Trash` … für die Dauer eines Schritts, damit `trash-purge` nie eine halbe
  Verschiebung sieht“); `CleanupStepLoop.cs` Z. 50 (`ExecuteStepAsync` kehrt zurück) und Z. 54/83 bis 96 (Zeile und Commit danach).
- **Problem:** Die Aktion kann den Lock nur innerhalb von `ExecuteStepAsync` halten. Zwischen `rename` und Commit kann `trash-purge`
  den Lock nehmen, sieht eine Datei ohne Zeile und schreibt einen falschen `AdminNotice`. Gelöscht wird nichts („Datei ohne Zeile → nie
  löschen“). H-7 (c) ist damit nur halb gelöst.
- **Vorschlag:** In der 0b (zusammen mit R-B1): `ICleanupAction` bekommt `IReadOnlyList<string> StepLockKeys => []` (Default-Member, nur
  Ergänzung), und die Schleife holt diese Locks mit `AcquireAllAsync` um `ExecuteStepAsync` **und** `FinishAsync`. `MoveToTrashAction` liefert
  `[JobLockKeys.Trash]`. Den Rang 60 nach `cleanup-run` 30 hält das ein (`InProcessJobLock` prüft keine Reihenfolge, die Regel aus D60 schon).
  Plantext `m4-actions` von „hält“ auf „meldet `StepLockKeys`“ umstellen.

## Mittel

### R-M1: Die Fortschrittsprüfung der Schleife zählt schon bekannte Dateien mit
- **Ort:** `CleanupStepLoop.cs` Z. 51 (`result.Deleted.Count == 0`), Z. 55 bis 56 (nur neue Dateien kommen in `files`).
- **Problem:** Meldet ein Schritt im selben `Step` erneut Dateien, die schon in `FilesDeleted` stehen (genau so liest sich
  `m4-actions` › DeleteFiles „schon fehlend = gelöscht, Ergebnis `Deleted`“ beim Retry), läuft die Schleife endlos.
- **Vorschlag:** Als Fortschritt nur neue `MediaFileId`s zählen (`result.Deleted.Any(d => files.All(f => f.MediaFileId != d.MediaFileId))`).
  Test: Ein Schritt meldet zweimal dieselbe Datei im selben `Step` → `InvalidOperationException`.

### R-M2: `CompleteAsync` bekommt `plan.Bytes`, beim Fortsetzen zu wenig
- **Ort:** `CleanupStepLoop.cs` Z. 92; `m4-actions` › Gemeinsam und `m4-arr-delete` › `PrepareAsync` (der Plan beim Retry deckt nur die übrigen Dateien).
- **Problem:** Nach `Resume`/`RetryAsync` stehen in Audit `Deleted`/`Trashed`/`DeletedViaArr` und in `CleanupCandidate.Bytes` nur die
  Bytes des letzten Versuchs.
- **Vorschlag:** `CompleteAsync(…, files.Sum(f => f.Size), …)` (`CleanupDeletedFile.Size`, bei *arr die `size` aus *arr).
  Erweiterung im Test `An_aborted_step_…`: Bytes = Summe beider Schritte.

### R-M3: `RetryAsync` ohne Auslöser, `Executing` nach einer Ausnahme ohne Fortsetzung zur Laufzeit
- **Plan:** `m4-candidates`. **Ort:** › Ergänzungen (`RetryAsync`, „Bei `Failed` mit `FilesDeleted` legt der Lauf nie einen neuen
  Kandidaten an“), › Ausführen („Eine Ausnahme der Aktion lässt den Kandidaten `Executing` … `Resume` setzt fort“); `CleanupCandidates.CreateOrMergeAsync`
  Z. 90 bis 92 (sieht nur `Pending`/`Executing`, legt also neben einem `Failed` einen neuen an).
- **Problem:** (a) Welcher Lauf `RetryAsync` ruft und ob „fällig“ dann `NextAttemptAt <= now` heißt, steht nirgends. (b) Den neuen
  Kandidaten neben `Failed` verhindert nur ein Filter vor `CreateOrMergeAsync`, das steht nicht im Text. (c) `Resume` stellt nur
  Startschritt 12 ein. Ein Kandidat, der nach einer Ausnahme `Executing` bleibt, wartet also bis zum nächsten Neustart, und
  `CreateOrMergeAsync` überspringt sein Item so lange.
- **Vorschlag:** Festlegen: Der Lauf einer Regel nimmt vor den neuen Fälligen (1) eigene `Failed` mit wiederholbarem Code und
  `NextAttemptAt <= now` → `RetryAsync` → ausführen, (2) eigene `Executing` mit `RunId` ≠ aktuellem Lauf → fortsetzen, beide unter
  `Attempts ≤ 5`. Treffer, deren Item einen `Failed` mit `FilesDeleted` hat, fallen vor `CreateOrMergeAsync` heraus. Je ein Test.
  `cleanup.source_unreachable` aus der Liste der wiederholbaren `Failed`-Codes streichen: Nach D21 bleibt der Kandidat dabei `Pending` (R-N7).

### R-M4: Unmonitor-Pflicht: in welchem Schritt und mit welchen IDs
- **Plan:** `m4-arr-delete`. **Ort:** › Automat („meldet die Aktion im `CleanupStepResult` des ersten Löschschritts“); `CleanupFileRemovals.cs`
  Z. 40 bis 47 (legt nur an, wenn der Kandidat noch keine hat).
- **Problem:** Arbeitet der Prozessor die Pflicht beim nächsten Lauf ab (Zeile weg) und setzt `Resume` danach weitere Löschungen fort,
  meldet der „erste Löschschritt“ des Fortsetzens nichts mehr, und die späteren Episoden bleiben ohne Pflicht. Enthält `ArrIds` nur die
  Episoden des ersten Schritts, unmonitort der Prozessor nach einem Abbruch zu wenig.
- **Vorschlag:** Die Pflicht in **jedem** Schritt mit `Deleted` melden (`RecordAsync` legt höchstens eine an), `ArrIds` immer für den ganzen
  Scope des Plans (alle Episoden-IDs bzw. Serie + Staffel), nicht nur für die schon gelöschten Dateien.

### R-M5: `inArrMonitored` für Staffel und Episode mit den neuen Listen-Methoden
- **Plan:** `m4-rules`. **Ort:** › Reine Auswertung („über … `ListEntriesAsync`/`GetEpisodesAsync` … einmal je Instanz und Lauf“);
  `IArrClient.cs` Z. 42, 49, 126 (`ArrEntryIds` ohne Staffel-Flag); `ArrClient.cs` Z. 55 bis 61 (Staffel-Flag nur über `GetMonitoredAsync`/`GET /series/{id}`).
- **Problem:** `ListEntriesAsync` liefert nur Film/Serie. Episoden brauchen `GetEpisodesAsync` **je Serie**, und das Staffel-Flag liefert
  keine der beiden Methoden. „Einmal je Instanz“ stimmt nur für Movie/Show. Die Zuordnung Item → Eintrag (Vorrang `tmdb`/`tvdb`/`imdb`)
  ist nicht festgelegt.
- **Vorschlag:** Plantext: Movie/Show über `ListEntriesAsync` einmal je Instanz, Zuordnung in derselben Reihenfolge wie `FindAsync`
  (`ArrClient.cs` Z. 88 bis 106). Episode über `GetEpisodesAsync` einmal je betroffener Serie. Season über `GetMonitoredAsync(Season)`
  einmal je Serie. Den Abfragezähler im Lasttest („ohne N+1“) auch für *arr-Aufrufe begrenzen (≤ Instanzen + betroffene Serien).

### R-M6: Roadmap-Häkchen „Sicherheitsnetze“ nennt noch `m4-actions`
- **Ort:** ROADMAP Z. 323 („Sicherheitsnetze inkl. Tests (`m4-actions`)“) gegen die gemeinsame Regel „Merge-Reihenfolge“ aller vier
  Pläne und `m4-candidates` › Engpass (setzt es nach Prüfung der gemergten Teile).
- **Vorschlag:** Z. 323 auf „(`m4-candidates` nach dem Merge aller vier, Review M-10)“ ändern, Z. 315 ebenso, damit `plan-cli.js done` von
  `m4-actions` nicht dazu auffordert.

### R-M7: Der Architekturtest „kein `File.Move`“ braucht Mono.Cecil, die Lock-Datei steht nicht in `shared`
- **Plan:** `m4-actions`. **Ort:** › MoveToTrash („Architekturtest … in `tests/Snugshelf.Cleanup.Tests/Actions/` (Typen per Mono.Cecil)“);
  `tests/Snugshelf.Cleanup.Tests/Snugshelf.Cleanup.Tests.csproj` (nur `ProjectReference` auf `Snugshelf.Cleanup`); CI im locked mode
  (Root-`CLAUDE.md` „Zentrale Paketversionen“).
- **Problem:** Eine neue `PackageReference` ändert `tests/Snugshelf.Cleanup.Tests/packages.lock.json`. Die Datei steht in keinem `shared`
  (`merge-check` meldet sie als Fremddatei), und `m4-rules`/`m4-candidates` könnten sie auch brauchen.
- **Vorschlag:** `tests/Snugshelf.Cleanup.Tests/packages.lock.json` in das `shared` aller vier Pläne aufnehmen (beim Merge neu erzeugen,
  wie die OpenAPI-Dateien). Oder den Test als eigene Datei nach `tests/Snugshelf.ArchitectureTests/` legen (dort ist Mono.Cecil schon
  vorhanden) und diese Datei in die `touches` von `m4-actions`.

### R-M8: `NotifyOnly` ohne `DeleteAt`: das Client-Event sendet es weiter
- **Plan:** `m4-candidates`. **Ort:** › Ziel 3 (`ItemCleanupInfo` ohne `DeleteAt` bei `NotifyOnly`); `Data/Cleanup/CleanupCandidates.cs`
  Z. 22 bis 23 (`CandidateChange.Add` setzt `DeleteAt` für jeden aktiven Kandidaten); `Data/Cleanup/ItemCleanupInfo.cs` Z. 56.
- **Problem:** Karte (über `ItemCleanupInfo`) und SSE-Event (`cleanup-candidate`) widersprechen sich. Nach einem Event zeigt die WebUI das
  Datum, nach dem Neuladen nicht.
- **Vorschlag:** Im selben Plan `CandidateChange.Add`: `IsActive(State) && Action != NotifyOnly ? DeleteAt : null`, und in `ItemCleanupInfo`
  bei mehreren Kandidaten den ersten nicht-`NotifyOnly` für `DeleteAt` nehmen. Beides ist eine Änderung an Welle-0-Code: im Plan als
  ausdrückliche Ausnahme von „nur ergänzen“ nennen. Test: Event und Karte eines `NotifyOnly`-Kandidaten ohne `DeleteAt`.

## Niedrig

- **R-N1:** `CleanupApiTests.cs` Z. 20 nennt noch „501 der Platzhalter“. Den Kommentar in der 0b streichen (die Pläne dürfen die Datei nicht ändern).
- **R-N2:** Der ROADMAP-Text zu Welle 0 widerspricht dem Code: Z. 291 `ICleanupAudit` (gibt es nicht, `CleanupAudit` ist statisch),
  Z. 292 alte Form von `CleanupStepResult`, Z. 293 `RecordAsync(db, candidateId, files)`, Z. 295 `CleanupRunJobParameters(…, CandidateIds?)`
  (Code: nur `Trigger`, `RunId`, `CleanupContracts.cs` Z. 35 bis 37), Z. 306 „`Resume` für genau diese Kandidaten“ (0c: ohne IDs).
  Vorschlag: Hinter Z. 309 einen Satz „Die Verträge oben gelten in der Form des Codes, siehe `src/Snugshelf.Cleanup/CLAUDE.md`“ oder
  die fünf Stellen im Nachzug angleichen.
- **R-N3:** `m4-candidates` › Hub: „`Order` … Werte in `HomeHubs` nachsehen“. Die Werte sind `ContinueWatchingHub` 10, `NextUpHub` 20,
  `RecentlyAddedHub` 30, also `Order => 25` festschreiben.
- **R-N4:** In der Liste „Vorhandene Testdateien … nicht ändern“ (gemeinsame Regel, alle vier Pläne) fehlen `CleanupStepLoopTests` und
  `JobSchedulerTests`. Ergänzen. Ändert `m4-candidates` die Schleife (`Runs/`), dann nur ergänzend, Signatur und Semantik von
  `CleanupStepLoop.ExecuteAsync` bleiben (die anderen Pläne testen durch sie).
- **R-N5:** `m4-candidates` › Schnittstellen: Jeder Lauf-Test registriert ein eigenes `ICleanupUnmonitors`. Nach dem Merge von
  `m4-arr-delete` läuft sonst `ArrUnmonitorProcessor` gegen nicht vorhandene *arr-Instanzen, und Zähler und Hinweise ändern sich. Außerdem
  sagen alle Pläne „Basis ist `main` mit diesem Commit“: Die 0b liegt noch uncommittet im Arbeitsbaum, also erst committen, dann `claim`
  (die Regel „`git status --porcelain` leer“ erzwingt es ohnehin).
- **R-N6:** `CleanupAudit`-Kommentar (`CleanupCandidates.cs` Z. 289) verspricht für `Trashed` die Schlüssel `trashEntryId` und `path`.
  `CompleteAsync` schreibt aber ein Audit je Kandidat ohne diese Schlüssel. Kommentar auf `TrashRestored`/`TrashPurged` beschränken oder
  in der Schleife je `TrashEntry` ein eigenes Detail anhängen.
- **R-N7:** `m4-candidates` › `RetryAsync` nennt `cleanup.source_unreachable` als wiederholbaren `Failed`-Code, Ziel 3 › D21 lässt den
  Kandidaten dabei `Pending`. Einen der beiden Sätze streichen (siehe R-M3).
- **R-N8:** `m4-actions` › P/Invoke: Die Plattformen ausdrücklich trennen (`OperatingSystem.IsLinux()` → `renameat2`, `IsMacOS()` → `renamex_np`).
  `EntryPointNotFoundException` (z. B. eine libc ohne `renameat2`) wie `ENOSYS` behandeln, also den Rückfall `lstat` + `rename` nehmen.
- **R-N9:** `Data/Cleanup/CleanupRuleTransitions.cs` ändert `m4-rules` (Überladung `ToDryRunAsync(…, notify: false)`), und
  `m4-candidates` braucht für `DetachRuleAsync`/`approve` wahrscheinlich Varianten von `CleanupCandidateRelease`/`CleanupRunTransitions` in
  derselben Datei. Festlegen: `m4-candidates` schreibt seine Ergänzungen nur in `CleanupCandidates.cs` (neue private Hilfen), nicht in
  `CleanupRuleTransitions.cs`.
- **R-N10:** Wer den `AdminNotice` für `NotifyOnly`-Kandidaten auslöst (DELETION_RULES „Aktionen“: „nur Kandidatenliste und Hinweis“), steht
  in keinem Plan. Vorschlag `m4-candidates`: ein Hinweis je Lauf und Regel mit der Zahl neuer `NotifyOnly`-Kandidaten, oder den Satz in
  DELETION_RULES auf „Kandidatenliste“ kürzen.

## Stand der Befunde aus dem ersten Review

| Befund | Stand | Beleg / Rest |
|---|---|---|
| B-1 | gelöst | `CleanupActionContracts.cs` Z. 88 bis 105, `CleanupRunJobHandler.cs` Z. 30 |
| B-2 | gelöst mit Resten | `CleanupStepLoop.cs`, Reste R-B1, R-B2, R-H5, R-M1, R-M2 |
| B-3 | gelöst | `IArrClient.cs` Z. 42/49, `ArrTests.cs` Z. 410 bis 422; Rest R-M5 |
| B-4, H-8 | gelöst | keine Prüfung auf 501/`NotSupported` in `tests/`; R-N1 |
| B-5 | gelöst | `CleanupCandidates.cs` Z. 312 bis 323; R-B2, R-N6 |
| H-1 | gelöst | `ItemVisibilityTests.cs` Z. 29 bis 32, DATA_MODEL Z. 214 |
| H-2, M-12 | im Plan, DELETION_RULES Z. 101, ROADMAP Z. 295 | übereinstimmend |
| H-3 | im Plan | Rest R-M8, R-N10 |
| H-4 | im Plan | Rest R-M3, R-H2 |
| H-5 | im Plan | Rest R-H1 (Wecken) |
| H-6 | gelöst | `JobScheduler.cs` Z. 324 bis 331; Rest R-H1 |
| H-7 | im Plan | Reste R-H4, R-H5, R-M7, R-N8 |
| H-9 | im Plan | – |
| M-1 bis M-5, M-7 bis M-9, M-11, M-13, M-14 | im Plan | M-13: R-N3 |
| M-6 | im Plan (eigene Fake-Aktion) | – |
| M-10 | im Plan | Widerspruch ROADMAP Z. 323, R-M6 |
| N-1 bis N-5, N-8 | im Plan | – |
| N-6, N-7 | gelöst | N-7: R-H2 |
| N-9 | Nachzug | ROADMAP Z. 312 |

## Vorschlag: Rest der Welle 0b (vor ihrem Commit)

1. `CleanupStepLoop.FinishAsync` mit `CancellationToken.None`, dazu der neue Abbruch-Test (R-B1).
2. Die Schleife schreibt das Audit `Unmonitored` bei `UnmonitorDone` (R-B2).
3. `ICleanupAction.StepLockKeys` (Default `[]`), die Schleife hält sie über Schritt und Commit (R-H5).
4. Fortschritt nur mit neuen Dateien, `CompleteAsync` mit der Summe aus `FilesDeleted` (R-M1, R-M2).
5. Wahlweise `IJobScheduler.ReleaseWaitingAsync` (R-H1), sonst den Ersatzweg im Plantext von `m4-candidates`.
6. Kommentar in `CleanupApiTests` (R-N1), danach die Plantexte zu R-H2 bis R-H4, R-M3 bis R-M8 und den N-Punkten nachziehen. Ein
   weiteres Re-Review ist nicht nötig, wenn die Punkte 1 bis 4 mit Test vorliegen.

## Umfang dieses Reviews

- Gelesen: die vier Pläne vollständig, das erste Review, die oben genannten Quell- und Testdateien, ROADMAP Z. 265 bis 328,
  DELETION_RULES Z. 85 bis 142.
- Nicht gelaufen: `verify.js` und die neuen Tests. Grundlage ist allein der gelesene Code. Ob die Tests der 0b grün sind, ist nicht belegt.
- Nicht geprüft: `git diff` selbst (ohne Shell). Der Stand der Dateien wurde direkt gelesen. Ebenfalls nicht geprüft: die schreibenden
  *arr-Endpunkte gegen `openapi.json` (gehört laut D34 in `m4-arr-delete`) und `JobSchedulerTests` im Detail.
- Web: keine Suche.
- Sicherheit der Einschätzung: hoch für R-B1, R-B2, R-H1, R-H2, R-H5, R-M1, R-M2, R-M7, R-M8 (am Code belegt); mittel für R-H3, R-H4,
  R-M3 bis R-M5 (hängen von der Umsetzung der Pläne ab).
