# CLAUDE.md: Jobs in the host `Snugshelf.Server/Jobs`

Moved from `src/Snugshelf.Server/CLAUDE.md` (M2 follow-up). Scheduler basics (D60 to D62) are in `src/Snugshelf.Core/CLAUDE.md` and in "Scheduler (M1 wave 0)" below (since 2026-11-30).

## housekeeping and nightly chain (M1 wave 2.1, plan `m1-nightly`)
- **`housekeeping`** (`Jobs/Housekeeping/HousekeepingJobHandler`): steps by `Order`, then `Name`, per call a context with its own transaction, `SaveChanges` + commit, then `AfterCommit`, again on `More`. Counters `<name>` (rows), `<name>-skipped` (step throws `Data/Housekeeping/HousekeepingStepSkippedException`, lock taken, job stays `Succeeded`), `<name>-failed` (any other error: only this step aborts, at the end `Failed` with `housekeeping.step_failed`). One log line `Housekeeping finished` from the same counters.
- **Steps:** Data part in `Snugshelf.Data/Housekeeping` (`RetentionSteps.cs`, registered via `AddSnugshelfHousekeepingSteps` from `JobServices`), domain modules register theirs in their own module (`Metadata/Housekeeping/OrphanMetadataStep`). Deleting only via `HousekeepingDelete.BatchAsync` (`ExecuteDeleteAsync`, condition in the same `DELETE`, batch `HousekeepingOptions.BatchSize` 1000). Locks `scan:{lib}` via `HousekeepingLocks` (`AcquireAllScansAsync` with `HousekeepingOptions.LockWait` 5 s or `TryAcquireEachScanAsync`), held only during the call. No step reads `db.Items` (`ItemVisibilityTests`): the tombstones therefore skip as soon as any `scan:{lib}` is taken. IPs in the audit become `a.b.c.0/24` or `x:y:z::/48` (recognized as truncated by the `/`).
- **Nightly chain** (`Jobs/Nightly/NightlyChain`, `IScheduledTimer` `nightly`, `Cron` from `Jobs:NightlyCron`, default on invalid settings): `NightlyChain.Links` fixed (since D126 `trickplay` as the last link, without target = all libraries, only what is missing), links without a handler (`JobScheduler.CanRun`) skipped without a job row. Per link: subscription `JobChanged` before `EnqueueAsync`, then read the row once. `backup` not `Succeeded` -> `housekeeping`/`trash-purge` off, notice `nightly.housekeeping_skipped` (`Count` read beforehand, from 7 in total `Error`). Tests call `NightlyChain.RunAsync` directly (`IntegrationTests/Jobs/NightlyChainTests`), links as test handlers (the last registered wins).
- **`db-maintenance`** (`Jobs/Nightly/DbMaintenanceJobHandler`): `IDatabaseProvider.CreateMaintenance()` (`Data/Maintenance/IDatabaseMaintenance`), counters of the provider into `Job.Result` (SQLite `wal-pages`, `wal-checkpointed`, `wal-truncated`), `DatabaseMaintenanceException` -> `db.maintenance_failed`. Without a replacement handler a test host now has real handlers for `housekeeping` and `db-maintenance`: tests for "no handler" take `trash-purge`/`cleanup-import-orphans`.

## Jobs and access (M1 wave 0b)
- `JobScheduler.JobContext.SetResult` keeps the counters in memory, `RunAsync` writes them with the final state into `Job.Result` (`JobResults.Write`: sorted, at most 100 keys). `JobView.Result` reads them via `JobResults.Read`.
- `LibraryAccessService.SetAsync` writes `LibraryAccessChanged` on every change in the same `SaveChanges` (actor = FK to `User`, tests need a real admin row, like `ItemHost`).
- `IJobScheduler.ReleaseWaitingAsync(jobId, parameters?)` (M4, `approve`): conditional update `WaitingForApproval` -> `Queued` (optionally new `Parameters`) under `_enqueueLock`, then into the queue and `JobChanged`. A handler that sets its row to `WaitingForApproval` itself stays there: `FinishedAt` only for final states, `Progress` 1 only on `Succeeded`. Tests in `IntegrationTests/Jobs/JobSchedulerTests`.

## Scheduler (M1 wave 0)

Moved verbatim from the root `CLAUDE.md` (2026-11-30, baseline rollout).

- Scheduler (`Server/Jobs/JobScheduler`) waits for `StartupCompletion` (OpenAPI export without DB).
