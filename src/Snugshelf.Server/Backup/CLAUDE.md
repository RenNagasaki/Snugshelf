# Backup and restore (M1, plan `m1-backup`)

Domain: `docs/features/DATABASE.md` "Backup and restore" (also "Implementation" there with the archive format), ARCHITECTURE section 9 "CLI" (steps 7 and 9), DEPLOYMENT "CLI with the server stopped", "Restore". Decisions D50, D52, D55.

## Structure
- **Provider part** in `Snugshelf.Data/Backup/IDatabaseBackup` (via `IDatabaseProvider.CreateBackup()`): dump, `StageRestoreAsync` (marker `InProgress` + restore), read marker/`Ready`/delete. Raw SQL and tools only in `Data.Postgres/Backup` and `Data.Sqlite/Backup`. The marker `snugshelf_restore_pending` lies outside the EF model.
- **Host part** here: `BackupArchive` (format, encryption), `BackupService` (one archive, shared by job, `db backup`, backup before the migration and `pre-restore`, rotation), `BackupJobHandler` (job `backup`, lock `backup`, notice `backup.failed`), `RestoreService` (`db restore`), `RestoreFollowUp` (start step 9), `BackupExitCodes` (71, 76, 1; `Startup/ExitCodes` is not part of the plan), DI in `BackupServices`.
- **Avatars (D155):** the archive carries `avatars/` (flat files from `{Paths:Config}/avatars`, temp files starting with `.` left out) next to the dump and `keys/`. `db restore` swaps the folder like the keys (`DirectorySwap`) only when the archive holds avatar files, so an archive written before D155 keeps the current files. Tests `BackupArchiveTests`, `AvatarBackupTests`.
- **Addons (M8, plan `m8-addon-install` WP 14):** manifest flag `addons` (absent in older archives = `false`), entries `addons/<relative path>` streamed from `{Paths:Config}/addons` without `packages/`, top-level `.`-folders and stray top-level files (`BackupArchive.IsArchivedAddonPath`, also the extraction check: no `..`, `.`, empty segment, backslash or colon). Writing also skips first-party folders `snugshelf.*/` (`AddonManifestParser.ReservedIdPrefix`, D175): rows and store data stay in the dump, the start step reinstalls them from the image after a restore; extraction and restore still take such folders from an older archive. The flag is set only when the applied migrations contain one ending in `_AddonInstallation` (`BackupService.HasAddonInstallation`), so the backup before that migration stays restorable by the previous image. `db restore` with the flag swaps the folder with `DirectorySwap.ReplaceTree` (flag without entries = empty folder) and moves the current `packages/` into the new tree (an interrupted swap leaves it in `addons.restore-old`, the next swap picks it up); without the flag the folder stays. No own lock: the job holds `backup` for its whole run and the install commit takes `backup` first. Tests `AddonBackupTests`, `BackupArchiveTests`.
- Start step 7 and the backup before the migration sit in `Database/DatabaseStartup` (delegate `backupBeforeMigration`, set by `StartupSequence` and `Cli/CliDatabase`).

## Rules and traps
- Locks: `backup` (rank 10) in the job, `keys` (70) only when copying `/config/keys`. In the CLI both are in-process only (`InProcessJobLock`).
- No `if (isSqlite)`: differences (Postgres restores into the live DB, SQLite into `<db>.restore-staging`) lie behind `IStagedRestore`.
- A restore never writes into the schema of the archive except the marker. What the first start has to do belongs in `RestoreFollowUp` (one transaction, in-memory side effects only after the commit).
- New duty of the follow-up (sessions M3, deletion runs M4): in `RestoreFollowUp.RunAsync` before `DeleteMarkerAsync`, text of the `AdminNotice` in `NoticeMessage`.
- `JobScheduler.IndexHandlers`: the last registered handler of a kind wins, tests thereby replace the real `backup` handler.

## Tests
- `tests/Snugshelf.IntegrationTests/Backup` (both providers), `tests/Snugshelf.Data.{Postgres,Sqlite}.Tests/*BackupTests`.
- Postgres tools: `TestPostgresClient` takes `/usr/lib/postgresql/<major>/bin` (CI: `tools/install-postgresql-client.sh` in `.test-server`), otherwise `docker run --network host postgres:<major>` (macOS: runs on the remote Docker host, "host network" is its network, the Testcontainer ports are there; data only via stdin/stdout, no mounts). Host and CLI get the provider for this via DI or `DbCommand.RunAsync(…, providers)`.
- At the end the tests empty the Npgsql pools of their DBs, otherwise the full run hits `max_connections` (53300).
