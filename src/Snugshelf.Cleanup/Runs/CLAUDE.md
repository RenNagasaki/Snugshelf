# CLAUDE.md: Lauf, Kandidaten, Behalten (`Snugshelf.Cleanup/Runs` und `Candidates`, M4 Welle 1)

Wörtlich aus `src/Snugshelf.Cleanup/CLAUDE.md` verschoben (2026-11-25, Größenbudget). Verträge, Schritt-Schleife und Welle 0 dort.

## m4-candidates
- **Lauf** `Runs/CleanupRunner` (Handler `cleanup-run`, `CandidatesModule`): verzweigt nach Ziel; Unmonitors zuerst, Mount-Check, DryRun → `CleanupRunItem`, scharf → `CreateOrMergeAsync` (ohne Items mit Markierung oder blockierendem `Failed`) und `DetachRuleAsync`; dann Retry, eigene `Executing`, Fällige mit D21 ohne Lauf-Lock, erneute Prüfung, Plan (`FailPendingAsync`), Limits (Job parkt sich selbst), `CleanupStepLoop`. Zähler in `Job.Result` (`cleanup.*`).
- `CleanupRetryPolicy` (`Data/Cleanup/CleanupCandidates.cs`): nur `arr_unavailable`, 5 Versuche, 1/2/4/8 h. `approve` über `Runs/CleanupRunApproval`, Zeitplan `Runs/CleanupScheduleService`, Behalten `Candidates/KeepService`, Hub `Candidates/SoonDeletedHub` (Order 25).
- Tests `IntegrationTests/Cleanup/Candidates/` (`CandidateHost`: Fake-Uhr, -Matcher, -Aktionen, -Unmonitors, -Import; Regeln mit Zeitplan nur am 29.2.).

## Nachzug Welle 1 (2026-11-25, seriell)
- **Ende-zu-Ende** `IntegrationTests/Cleanup/EndToEnd/` (Review M-11): `CleanupEndToEndHost` mit echtem Scanner, Matcher, Aktionen und Unmonitors auf echten Ordnern, ersetzt nur Uhr, ffprobe (`FakeProbe`) und TMDB; Regeln über API + `arm`. Fälle: Pending → Keep → kein Löschen neben Pending → Delete (Datei weg, Item per Teil-Scan entfernt), Mount fehlt → Lauf `Failed` ohne Kandidat, nach dem Wiedereinhängen in den Papierkorb, `db backup`/`db restore` + neuer Host → angehaltener Lauf, nichts läuft bis `discard`, Neustart nach `DELETE episodefile` (`ArrDeleteHost.RestartAsync`, Startschritt 12) und echter Lauf `DeleteViaArr` gegen die *arr-Fixtures mit `ArrD20`. `ItemHost.RestartAsync` behält den Admin.
- Der Lauf legt Kandidaten mit demselben Zeitpunkt an, mit dem er danach die Fälligkeit prüft (Schonfrist 0 = im selben Lauf fällig, vorher mit echter Uhr erst im nächsten).
- `NotifyOnly`: Hinweis `cleanup.notify_candidates` (Info, Scope `cleanup-notify:<RuleId>`) nur bei neuen Kandidaten (`CandidateChange.Created`), R-N10.
