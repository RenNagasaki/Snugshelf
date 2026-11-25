# CLAUDE.md: Lauf, Kandidaten, Behalten (`Snugshelf.Cleanup/Runs` und `Candidates`, M4 Welle 1)

Wörtlich aus `src/Snugshelf.Cleanup/CLAUDE.md` verschoben (2026-11-25, Größenbudget). Verträge, Schritt-Schleife und Welle 0 dort.

## m4-candidates
- **Lauf** `Runs/CleanupRunner` (Handler `cleanup-run`, `CandidatesModule`): verzweigt nach Ziel; Unmonitors zuerst, Mount-Check, DryRun → `CleanupRunItem`, scharf → `CreateOrMergeAsync` (ohne Items mit Markierung oder blockierendem `Failed`) und `DetachRuleAsync`; dann Retry, eigene `Executing`, Fällige mit D21 ohne Lauf-Lock, erneute Prüfung, Plan (`FailPendingAsync`), Limits (Job parkt sich selbst), `CleanupStepLoop`. Zähler in `Job.Result` (`cleanup.*`).
- `CleanupRetryPolicy` (`Data/Cleanup/CleanupCandidates.cs`): nur `arr_unavailable`, 5 Versuche, 1/2/4/8 h. `approve` über `Runs/CleanupRunApproval`, Zeitplan `Runs/CleanupScheduleService`, Behalten `Candidates/KeepService`, Hub `Candidates/SoonDeletedHub` (Order 25).
- Tests `IntegrationTests/Cleanup/Candidates/` (`CandidateHost`: Fake-Uhr, -Matcher, -Aktionen, -Unmonitors, -Import; Regeln mit Zeitplan nur am 29.2.).
