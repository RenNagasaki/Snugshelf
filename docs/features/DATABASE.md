# Datenbank: PostgreSQL (Standard) oder SQLite (Option)

> Teil von [../ARCHITECTURE.md](../ARCHITECTURE.md). Entscheidung D4 in [../OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md).

## Ziel

- **PostgreSQL ist der Standard** und die empfohlene, voll getestete Variante (mehrere gleichzeitige Nutzer, viele gleichzeitige Schreibvorgänge). Unterstützt sind **PostgreSQL 18 und 19** (D25), allgemein die **zwei jüngsten Major-Versionen**. Eine neue Major-Version kommt mit dem nächsten Minor-Release von Snugshelf dazu, die älteste fällt dann mit Ankündigung weg. Ältere **und neuere** Major-Versionen weist der Server beim Start mit einer Meldung ab, die die unterstützten Versionen nennt (für einen neueren Server gäbe es keinen passenden `pg_dump`, das Backup vor der Migration schlüge fehl). (Stand 2026-11-17: PG 19 ist noch Release Candidate, GA ist für den 19.11.2026 angekündigt. Bis `postgres:19` und `postgresql-client-19` im PGDG-Repo stabil vorliegen, läuft der 19er-CI-Zweig mit `allow_failure`.)
- Pflicht-Extension `pg_trgm`. Der Server legt sie bei Bedarf an. Fehlen die Rechte (z. B. bei managed Postgres ohne Superuser), bricht er mit einer Meldung ab, die den nötigen `CREATE EXTENSION`-Befehl nennt.
- Es läuft genau eine Server-Instanz pro Datenbank (D26), ein Start-Lock verhindert eine zweite (Details unter „Start-Lock“).
- Transaction-Pooler (PgBouncer `pool_mode=transaction`) werden nicht unterstützt, weil der Start-Lock (Session-Advisory-Lock) dort nicht funktioniert. Der Server prüft das beim Start. **Spike d (M0, gemessen 2026-11-18, PgBouncer 1.26.1, postgres:18.7, Npgsql 10.0.3, je 20 Läufe):** Zweimal `SELECT pg_backend_pid()` in getrennten Transaktionen derselben Verbindung erkennt den Transaktions-Pooler **nicht verlässlich**: ohne Last 0/20, mit 4 parallelen Clients 3/20. Eine Variante (A hält eine Transaktion offen, B fragt vor und nach deren Commit) trifft mit `pool_size=5` und `=1` 20/20, mit `server_round_robin=1` ohne Last aber 0/20. Verlässlich ist der Vergleich der PID aus dem Verbindungsaufbau (`NpgsqlConnection.ProcessID`, BackendKeyData) mit `pg_backend_pid()`: PgBouncer reicht einen eigenen Cancel-Key durch, abweichend in **jedem** Modus 20/20 (transaction mit pool 5, pool 1, round-robin, session), direkt gegen PG 18.7 und 19rc2 0/20. Er unterscheidet aber nicht zwischen Session- und Transaktionsmodus. **Vor T6 zu entscheiden:** jeden erkannten Pooler abweisen oder im Session-Modus zulassen (dann braucht es zusätzlich die Variante mit offener Transaktion, die `server_round_robin=1` ohne Last nicht erkennt). Der CI-Test aus T6 deckt diese vier PgBouncer-Konfigurationen und die direkte Verbindung ab. Die Doku sagt es.
- **SQLite ist eine Option** für Einzelinstallationen ohne DB-Server: ein Container, `docker run`, fertig.
- Die Wahl trifft man **vor dem ersten Start** per Umgebungsvariable. Später wechseln geht per Migrationswerkzeug (M5), nicht durch Umschalten.
- Fachlogik (Core, Scanning, Cleanup, …) weiß nicht, welche Datenbank läuft.

## Konfiguration

| Variable | Werte | Standard |
|---|---|---|
| `SNUGSHELF__Database__Provider` | `postgres` \| `sqlite` | `postgres` |
| `SNUGSHELF__Database__ConnectionString` | Npgsql-Connection-String | – (Pflicht bei `postgres`) |
| `SNUGSHELF__Database__SqlitePath` | Dateipfad | `/config/data/snugshelf.db` |

- **Postgres ohne Connection-String:** Der Server startet nicht. Die Meldung nennt beide Wege: Connection-String setzen oder `Provider=sqlite`. Er fällt bewusst **nicht stillschweigend** auf SQLite zurück, sonst landen die Daten unbemerkt in einer Datei.
- **Provider-Wechsel bei bestehender DB:** Der gewählte Provider wird in `/config/database.lock` (und in einer Meta-Tabelle) gespeichert. Startet der Server mit einem anderen Provider, bricht er mit einem Hinweis auf das Migrationswerkzeug ab. Er legt keine leere Zweit-DB an.
- Secrets (Passwort im Connection-String) kommen aus Env oder einer Datei (`…__ConnectionString_FILE` für Docker- und k8s-Secrets).

## Schichtung: die Zwischenschicht

```
Snugshelf.Core            Entities, Repository-/Service-Interfaces, Fähigkeits-Interfaces (s. u.)
Snugshelf.Data            SnugshelfDbContext (gemeinsames Modell), Repositories (nur LINQ), IDatabaseProvider
├─ Snugshelf.Data.Postgres   PostgresProvider + Migrations + Postgres-Implementierungen der Fähigkeiten
└─ Snugshelf.Data.Sqlite     SqliteProvider   + Migrations + SQLite-Implementierungen der Fähigkeiten
```

**EF Core ist die eigentliche Abstraktion für Abfragen.** Repositories schreiben nur LINQ, und das funktioniert auf beiden Datenbanken. Die Zwischenklasse `IDatabaseProvider` kapselt nur das, was sich wirklich unterscheidet:

```csharp
public interface IDatabaseProvider
{
    DatabaseKind Kind { get; }
    void ConfigureDbContext(DbContextOptionsBuilder options);   // UseNpgsql / UseSqlite + MigrationsAssembly
    void CustomizeModel(ModelBuilder model);                     // Collations, Indexe, Spaltentypen
    void RegisterServices(IServiceCollection services);          // Fähigkeiten unten
    Task<DatabaseHealth> CheckHealthAsync(CancellationToken ct);
}
```

Die Auswahl passiert **genau einmal** beim Start (`AddSnugshelfDatabase(config)`). Dort wird der passende Provider per DI registriert. Es gibt kein `if (isSqlite)` im übrigen Code.

### Fähigkeiten mit eigener Implementierung je Datenbank

| Interface (in Core) | Postgres | SQLite |
|---|---|---|
| `ISearchIndex` (Volltext + Tippfehler) | `tsvector` + `pg_trgm` (Ähnlichkeitssuche) | FTS5-Tabelle, Trigram-Tokenizer |
| `IDatabaseBackup` | `pg_dump` (Custom-Format) als Job | `VACUUM INTO` als Job |
| `IDatabaseMaintenance` | `VACUUM ANALYZE` (geplant) | `PRAGMA optimize`, `wal_checkpoint(TRUNCATE)` |
| `IJobLock` (Aufgaben nur einmal laufen lassen) | in-process `SemaphoreSlim` je Schlüssel, weil D26 nur eine Instanz zulässt (keine Advisory Locks, die am Verbindungspool hingen) | gleich wie Postgres |
| `IInstanceLock` (Start-Lock D26) | siehe „Start-Lock“ unten | exklusiv gelockte Datei `snugshelf.db.instance-lock` neben der DB |
| Groß-/Kleinschreibung beim Sortieren/Filtern | ICU-Collation (nicht-deterministisch). `LIKE` darauf geht erst ab PG 18, deshalb D25. **Spike a (M0, gemessen 2026-11-18, Npgsql 10.0.3 gegen postgres:18.7 und 19rc2, ICU `und-u-ks-level2`, `deterministic: false`):** `Contains`/`StartsWith`/`EndsWith` mit Konstante → `LIKE '%x%'`/`'x%'`/`'%x'`, mit Parameter → `LIKE @p_contains` usw. (Muster im Code maskiert), mit Spalte als Muster → `strpos(a, b) > 0` bzw. `left(a, length(b)) = b` / `right(…)`, `IndexOf` → `strpos(a, b) - 1`. Alle Formen laufen auf der Collation und ignorieren Groß-/Kleinschreibung (PG 18: „Allow LIKE with nondeterministic collations“ und Positionssuche, [Release Notes 18](https://www.postgresql.org/docs/18/release-18.html)). `EF.Functions.ILike` scheitert mit `0A000` (feature_not_supported). Belegt durch `tests/Snugshelf.IntegrationTests/Postgres/CollationTranslationTests.cs`, dort auch der Entwurf des Wächters `ForbiddenSqlGuard` (`DbCommandInterceptor`, lehnt `ILIKE`, `SIMILAR TO` und die Regex-Operatoren ab), der in T6 in die Fixture beider Provider wandert. `ILIKE`, `SIMILAR TO` und Regex sind auf diesen Spalten verboten (nicht unterstützt), Suche läuft über `ISearchIndex` | `NOCASE` + eigene Sortier-Spalte `SortTitle` (normalisiert im Code) |

**Regel:** Raw SQL gibt es **nur** in `Snugshelf.Data.Postgres` und `Snugshelf.Data.Sqlite`. Ein Architekturtest (NetArchTest) prüft das.

### Modell-Regeln, damit beide Datenbanken passen
- IDs: GUIDv7 als `uuid` (Postgres) bzw. `TEXT`/`BLOB` (SQLite), über einen Value Converter einheitlich.
- Zeitpunkte nur als `DateTimeOffset` in UTC. SQLite kann `DateTimeOffset` nicht nativ sortieren, deshalb speichert der SQLite-Provider sie per Converter als Ticks (long).
- JSON-Spalten (`ExtraJson`, `Settings`) über `ToJson()` (EF Core Owned Types). Gefiltert wird nicht im JSON. Was gefiltert werden muss, bekommt eine eigene Spalte.
- Keine Datenbank-Enums, keine Arrays als Spaltentyp (Postgres-only). n:m-Beziehungen immer als Tabelle.
- Optimistische Nebenläufigkeit über eine `Version`-Spalte (Concurrency Token), nicht über Postgres-`xmin`.

## Migrationen

EF Core braucht **getrennte Migrationen je Provider**. Damit beide nie auseinanderlaufen:

- `tools/add-migration.sh <Name>` erzeugt die Migration **in beiden** Projekten im selben Schritt.
- CI-Prüfung für beide Provider: `dotnet ef migrations has-pending-model-changes`. Schlägt sie fehl, hat jemand das Modell geändert, ohne Migrationen zu erzeugen.
- Migrationen laufen beim Serverstart automatisch (mit Lock und **vorher immer ein Backup**, bei beiden Providern). Abschalten geht per `SNUGSHELF__Database__AutoMigrate=false`. Dann bricht der Server bei ausstehenden Migrationen mit Exit-Code ≠ 0 ab und nennt den Befehl `snugshelf db upgrade`. Dieser läuft nur bei gestopptem Server (Start-Lock), sichert vorher wie der Start und migriert dann (D50).
- Ein **Downgrade** von Snugshelf nach einer Migration wird nicht unterstützt. Der Weg zurück ist das Backup von vor der Migration.

## Backup und Restore

- Der Backup-Job (ab M1) läuft nächtlich (`Jobs:NightlyCron`, erstes Glied der nächtlichen Kette, D57) und vor jeder Migration. Bei gestopptem Server zieht `snugshelf db backup` dasselbe Archiv mit derselben Logik (D55, prüft Start-Lock und Schema-Stand wie die anderen DB-Unterbefehle, D50). Er sichert DB und `/config/keys` **zusammen** in ein Archiv, denn ohne die Schlüssel sind die Secrets in der DB unlesbar. Ablage in `/config/backups` (einstellbar, z. B. auf ein anderes Medium), aufbewahrt werden die letzten `Backup:KeepCount` (Standard 14). Ein fehlgeschlagenes Backup erzeugt einen Admin-Hinweis. Die Restore-Marke (`snugshelf_restore_pending`, D52) kommt nie ins Archiv. Steht beim Backup eine Marke mit `Ready` aus (z. B. beim Backup von `db upgrade` zwischen Restore und erstem Start), sagt die CLI-Ausgabe: Das Archiv enthält einen nicht abgeschlossenen Restore, seine Daten sind älter als sein Archiv-Zeitpunkt.
- Postgres: `pg_dump` im Custom-Format. Das Image bringt die Clients aller unterstützten Majors (18, 19) aus dem PGDG-Repo mit. Die Ubuntu-Version 16 kann neuere Server nicht dumpen (pg_dump verweigert Server neuerer Major-Versionen). Umgekehrt ist laut pg_dump-Doku nicht garantiert, dass ein Dump in einen Server **älterer** Major-Version lädt, „nicht einmal, wenn der Dump von einem Server dieser Version stammt“. Deshalb wählen Backup wie Restore den Client passend zur Major-Version des Servers: aufgerufen wird `/usr/lib/postgresql/<major>/bin/pg_dump` bzw. `pg_restore` mit der Major-Version aus `SHOW server_version_num`, nicht über den `pg_wrapper` von Debian.
- Restore: `snugshelf db restore <archiv>` bei gestopptem Server. Prüft vorher das Manifest des Archivs (neueres Schema als das Image oder anderer Provider → Abbruch, D50), spielt DB und Schlüssel zurück und prüft `database.lock`. Vor dem Einspielen legt er die Restore-Marke mit `InProgress` an (bei Postgres nach dem Leeren des Schemas, bei SQLite in der neuen Datei vor dem Austausch). Nach dem Einspielen vergleicht er `__EFMigrationsHistory` mit dem Manifest und bricht bei Abweichung ab, die Marke bleibt dann `InProgress`. Nach dem Abgleich tauscht er die Schlüssel atomar (neuer Ordner neben `/config/keys`, dann `rename`), erst danach setzt er die Marke auf `Ready`. Bricht er davor ab, bleibt `InProgress`, und ein erneuter `db restore` holt den Tausch nach (D52). **SQLite:** Einspielen und Abgleich laufen in der neuen Datei. Scheitert der Abgleich, bleibt die alte Datei unberührt, die neue wird verworfen, und `db restore` endet mit Exit-Code ≠ 0. Vor dem Tausch öffnet der Restore die alte DB (aus ihr entsteht das `pre-restore`-Archiv), führt `wal_checkpoint(TRUNCATE)` aus und schließt sie. Dann ersetzt die neue Datei die alte per `rename`, verbliebene `-wal`/`-shm`-Dateien werden gelöscht, danach folgen Schlüsseltausch und `Ready`. `InProgress` ist bei SQLite also nur nach einem Absturz zwischen `rename` und `Ready` sichtbar. Bei `InProgress` brechen der Serverstart und alle DB-Unterbefehle außer `db restore` mit Exit-Code ≠ 0 ab. Der Widerruf aller Anmeldungen (außer mit `--keep-logins`) und das Anhalten der Löschläufe folgen beim ersten Start nach der Migration, ausgelöst durch die Restore-Marke in der DB (D52, [../ARCHITECTURE.md](../ARCHITECTURE.md) §9). Die Tabelle `snugshelf_restore_pending` gehört nicht zum EF-Modell, `has-pending-model-changes` sieht sie nicht, Backups lassen sie aus (Postgres: `pg_dump --exclude-table`, SQLite: der Restore leert sie in der neuen Datei vor dem Austausch), ein Restore ersetzt eine vorhandene Marke durch seine eigene.
- **`pre-restore`-Archiv (D55):** Vor dem Einspielen sichert der Restore den aktuellen Stand (DB und `/config/keys`) wie der Backup-Job, aber ohne die Schema-Prüfung aus D50, als `pre-restore-<Zeitpunkt>`-Archiv: Das Archiv trägt im Manifest den Schema-Stand der DB, auch wenn er dem Image unbekannt ist (z. B. beim Rückweg mit dem alten Image nach einer Migration). Ein solches `pre-restore`-Archiv lässt sich nur mit einem Image einspielen, das diesen Stand kennt (D50), die `AdminNotice` sagt das. Es zählt nicht gegen `Backup:KeepCount`, aufbewahrt werden die jüngsten 3 (fest, keine Einstellung). Es liegt im selben Ordner wie die Backups (`Backup:Path`), die Rotation nach `Backup:KeepCount` erfasst es nicht, verschlüsselt wird es mit derselben Passphrase (`Backup:Passphrase_FILE`). Eine Ziel-DB ohne Snugshelf-Schema (kein `__EFMigrationsHistory`, z. B. beim Major-Upgrade) erkennt der Restore selbst und überspringt die Sicherung. Scheitert sie (z. B. kaputte DB), bricht der Restore vor dem Einspielen ab und nennt `--no-safety-backup`. Trägt die Ziel-DB noch eine Restore-Marke (`InProgress` oder `Ready`, seit dem letzten Restore also kein Start), ist sie eine unveränderte oder halb eingespielte Kopie eines Archivs. Dann entsteht kein neues `pre-restore`-Archiv, die neue Marke übernimmt `PreRestoreArchive` der alten. So verdrängen mehrere Versuche hintereinander nie den Stand vor dem ersten. So lässt sich ein falsches Archiv zurücknehmen, und das Sicherheits-Audit seit dem Archiv-Zeitpunkt bleibt erhalten. Lesen lässt es sich, indem man das `pre-restore`-Archiv in eine zweite Instanz einspielt.
- Die Betreiber-Doku sagt klar: Backups gehören zusätzlich auf ein anderes Medium als `/config`.
- CI-Test für beide Provider: Backup → leere DB → Restore → Zeilen und ein entschlüsseltes Secret sind gleich. Dazu: ein Archiv mit geändertem Manifest → Abbruch, ein verschlüsseltes mit geändertem Manifest → Entschlüsselung scheitert. Image v2 migriert, Rückweg mit Image v1 und dem Archiv von vor der Migration → `pre-restore`-Archiv entsteht, Restore gelingt ohne `--no-safety-backup`. Vier Restores ohne Start dazwischen → das erste `pre-restore`-Archiv bleibt. Backup mit ausstehender Marke → Archiv ohne Marke, Hinweis in der Ausgabe. Für Postgres gegen 18 und 19, jeweils mit dem Client, den der Server dafür wählt.
- **Major-Upgrade von Postgres** (z. B. 18 → 19): In Docker gibt es kein In-place-`pg_upgrade`. Weg: Snugshelf stoppen → `snugshelf db backup` → neuer Postgres-Container mit leerem Volume → `snugshelf db restore <archiv> --keep-logins`. Anleitung in [../DEPLOYMENT.md](../DEPLOYMENT.md).

## Start-Lock (D26)

- **Postgres:** eigene, **nicht gepoolte** Verbindung (`Pooling=false`), darauf `pg_try_advisory_lock(<fester Schlüssel>)`. Gelingt es nicht, bricht der Start ab. Die Verbindung wird alle 30 s geprüft. Geht sie verloren (z. B. Postgres-Neustart), versucht der Server sofort, den Lock neu zu holen. Gelingt das nicht, fährt er herunter (Readiness rot, Exit-Code ≠ 0).
- **SQLite:** exklusiv gelockte Datei `snugshelf.db.instance-lock` neben der DB. Nicht zu verwechseln mit `/config/database.lock`, das nur den gewählten Provider festhält.
- Test: zweite Instanz auf derselben DB startet nicht. Verbindungsabbruch → Neuversuch oder Shutdown.

## SQLite: Schutzmaßnahmen

Damit die Option nicht die bekannten Plex-Probleme erbt:

- `journal_mode=WAL`, `synchronous=NORMAL`, `busy_timeout=5000`, `foreign_keys=ON` bei jeder Verbindung, auch bei denen des CLI neben dem laufenden Server (D38). Integrationstest für beide Provider: `admin reset-password` während 10 simulierter Streams → Code angelegt, kein `SQLITE_BUSY`.
- **Schreiblast drosseln:** Fortschrittsmeldungen der Player werden im Speicher gesammelt und alle 30 s gebündelt geschrieben. Das gilt auch bei Postgres. Ausnahme: Das Überschreiten der Gesehen-Schwelle schreibt `PlayEvent` und `Watched` sofort. `User.LastActivityAt` läuft über denselben Puffer und wird höchstens einmal pro Stunde geschrieben. Der Scanner schreibt in Batches mit kurzen Transaktionen.
- Startwarnung, wenn die DB-Datei auf einem Netzwerk- oder FUSE-Dateisystem liegt (Erkennung über `/proc/mounts`: nfs, cifs, fuse, virtiofs). Die Doku empfiehlt dann Postgres.
- Nächtliches Backup mit `VACUUM INTO` und `PRAGMA integrity_check`, aufbewahrt werden die letzten `Backup:KeepCount` (Standard 14) Backups.

## Wechsel SQLite → Postgres (M5)

CLI-Befehl im selben Image: `snugshelf db migrate --to postgres --target "<conn>"`.

1. Server stoppen. Steht in der Quell-DB eine Restore-Marke aus, bricht `db migrate` ab (Meldung: erst einmal starten), denn die Marke liegt außerhalb des EF-Modells und ginge beim Kopieren verloren (D52).
2. Ziel-Schema per Migration anlegen.
3. Tabellen in Abhängigkeitsreihenfolge kopieren, in Batches.
4. Zeilenzahlen vergleichen.
5. Suchindex neu aufbauen.
6. `database.lock` umstellen.

Auch die Gegenrichtung ist möglich. Das ist nicht kritisch, fällt aber durch dieselbe Logik fast gratis mit ab.

## Tests

- **Alle Integrationstests laufen gegen beide Provider.** Dafür gibt es eine xUnit-Theory bzw. Collection-Fixture mit Parameter `DatabaseKind`. In der CI ist Postgres ein Job-Service, als Matrix `postgres:18` und `postgres:19`.
- Provider-spezifische Tests für Suche, Backup, Start-Lock und FK-Verhalten (`PlayEvent` bleibt beim Aufräumen alter Sessions, `ON DELETE SET NULL`).
- Ein Migrationswerkzeug-Test kopiert eine SQLite-Testdatenbank nach Postgres und vergleicht danach den Inhalt.
