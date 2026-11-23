# Backup und Restore (M1, Plan `m1-backup`)

Fachlich: `docs/features/DATABASE.md` „Backup und Restore“ (dort auch „Umsetzung“ mit Archivformat), ARCHITECTURE §9 „CLI“ (Schritte 7 und 9), DEPLOYMENT „CLI bei gestopptem Server“, „Restore“. Entscheidungen D50, D52, D55.

## Aufbau
- **Provider-Teil** in `Snugshelf.Data/Backup/IDatabaseBackup` (über `IDatabaseProvider.CreateBackup()`): Dump, `StageRestoreAsync` (Marke `InProgress` + Einspielen), Marke lesen/`Ready`/löschen. Raw SQL und Werkzeuge nur in `Data.Postgres/Backup` und `Data.Sqlite/Backup`. Die Marke `snugshelf_restore_pending` liegt außerhalb des EF-Modells.
- **Host-Teil** hier: `BackupArchive` (Format, Verschlüsselung), `BackupService` (ein Archiv, gemeinsam für Job, `db backup`, Backup vor der Migration und `pre-restore`, Rotation), `BackupJobHandler` (Job `backup`, Lock `backup`, Hinweis `backup.failed`), `RestoreService` (`db restore`), `RestoreFollowUp` (Startschritt 9), `BackupExitCodes` (71, 76, 1; `Startup/ExitCodes` gehört nicht zum Plan), DI in `BackupServices`.
- Startschritt 7 und das Backup vor der Migration stecken in `Database/DatabaseStartup` (Delegat `backupBeforeMigration`, gesetzt von `StartupSequence` und `Cli/CliDatabase`).

## Regeln und Fallen
- Locks: `backup` (Rang 10) im Job, `keys` (70) nur beim Kopieren von `/config/keys`. In der CLI sind beide nur prozessintern (`InProcessJobLock`).
- Kein `if (isSqlite)`: Unterschiede (Postgres spielt in die lebende DB ein, SQLite in `<db>.restore-staging`) liegen hinter `IStagedRestore`.
- Ein Restore schreibt nie ins Schema des Archivs außer der Marke. Was der erste Start erledigen muss, gehört in `RestoreFollowUp` (eine Transaktion, Seiteneffekte im Speicher erst nach dem Commit).
- Neue Pflicht des Nachlaufs (Sessions M3, Löschläufe M4): in `RestoreFollowUp.RunAsync` vor `DeleteMarkerAsync`, Text der `AdminNotice` in `NoticeMessage`.
- `JobScheduler.IndexHandlers`: der zuletzt registrierte Handler einer Art gewinnt, Tests ersetzen so den echten `backup`-Handler.

## Tests
- `tests/Snugshelf.IntegrationTests/Backup` (beide Provider), `tests/Snugshelf.Data.{Postgres,Sqlite}.Tests/*BackupTests`.
- Postgres-Werkzeuge: `TestPostgresClient` nimmt `/usr/lib/postgresql/<major>/bin` (CI: `tools/install-postgresql-client.sh` in `.test-server`), sonst `docker run --network host postgres:<major>` (macOS: läuft auf dem entfernten Docker-Host, „Host-Netz“ ist dessen Netz, die Testcontainer-Ports liegen dort; Daten nur über stdin/stdout, keine Mounts). Host und CLI bekommen den Provider dafür per DI bzw. `DbCommand.RunAsync(…, providers)`.
- Die Tests leeren am Ende die Npgsql-Pools ihrer DBs, sonst läuft der volle Lauf gegen `max_connections` (53300).
