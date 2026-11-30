# CLAUDE.md: Actions of the deletion rules (`Snugshelf.Cleanup/Actions`, M4 wave 1)

Moved verbatim from `src/Snugshelf.Cleanup/CLAUDE.md` (2026-11-25, size budget). Contracts, step loop and wave 0 there.

## m4-arr-delete
- `Actions/DeleteViaArr/DeleteViaArrAction` (in `ArrDeleteModule`): `None` -> `Verified` -> `FilesDeleting` (stored empty before the first `DELETE`, R-H3) -> one file per step, freshly reconciled beforehand (404 -> once more) -> `FilesDeleted` -> unmonitor from the stored obligation (if it is missing, the processor has done it) -> `Unmonitored` -> `EntryRemoved` (movie/series only, only without *arr files) -> `Done`. Every delete step reports the obligation for the whole scope. `PrepareAsync` no longer reconciles from `FilesDeleted` on. Wrong match, path/size, unknown file on disk -> `cleanup.arr_mismatch`; no instance or *arr error -> `cleanup.arr_unavailable`.
- `ArrUnmonitor` is the one place for the step and `ArrUnmonitorProcessor`, IDs as `ArrUnmonitorIds` JSON; an unknown entry counts as done (`ArrCallResult.IsEntryNotFound`, code `ArrCallCodes.EntryNotFound` in Core, `ArrErrors.EntryNotFound` points to it).
- Tests: `IntegrationTests/Cleanup/ArrDelete/` (`ArrDeleteHost` with scan off, check `ArrD20`), `Cleanup.Tests/ArrDelete/`.

## m4-actions
- `Actions/Files`: `ILibraryFileSystem` (the only place for deleting/moving, `RenameNoReplace` = `renameat2`/`renamex_np`, fallback `lstat`+`rename`, never `File.Move`, architecture test `CleanupFileMoveTests`; tests replace it via DI), `CleanupFileSet` (files without `FilesDeleted`, `path_outside`/`mount_missing`), `DeleteFilesAction`, `CleanupArmChecks` (folder present + write test via `ILibraryVolumes`; since the follow-up `ILibraryFileSystem` no longer checks folders).
- `Actions/Trash`: `TrashLayout` (`.snugshelf-trash/<Tag>/<CandidateId:N>-<MediaFileId:N>/<Datei>`, retry searches all days), `MoveToTrashAction` (`StepLockKeys` `trash`, `diskFreePercent` via `CleanupConditions.UsesField` -> `action_invalid`, source gone and not in the trash -> notice `cleanup.trash_lost`), `TrashService` (restore, `DELETE` -> job), `TrashPurgeJobHandler` (a missing folder is skipped, a file without a row -> `cleanup.trash_orphaned`; `cleanup.trash_left` stays the notice of the purge participant for removed folders).
- Tests: `Cleanup.Tests/Actions`, `IntegrationTests/Cleanup/Actions` (`ActionFixture` with `FaultyFileSystem`, scan without effect).
