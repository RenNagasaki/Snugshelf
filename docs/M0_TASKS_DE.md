> German version, snapshot of 2026-11-30. The English [M0_TASKS.md](M0_TASKS.md) is the source.

# M0: Aufgabenliste (Baubarkeit)

> Diese Liste zerlegt [ROADMAP.md](ROADMAP.md) M0 in Schritte, die sich umsetzen lassen. Sie bringt keine neue Mechanik. Was ein Schritt tun soll, steht in den verlinkten Dokumenten, hier stehen nur Reihenfolge, Zuschnitt und Fertig-Kriterien. Zuschnitt und Klärungen aus dem M0-Durchgang: D54, D56, D57 und D58 in [OPEN_QUESTIONS.md](OPEN_QUESTIONS.md).
>
> **Für jeden Schritt gilt:** `node .claude/verify.js` ist grün (ab T4). Jede Modelländerung hat Migrationen für beide Provider. Jeder Integrationstest läuft gegen beide Provider. Neue UI-Texte gibt es auf de und en. Fehler kommen als `problem+json` mit stabilem `code`.

## Vor dem ersten Code: entschieden

| Thema | Entscheidung | Stelle |
|---|---|---|
| Startreihenfolge (S-1) | eine vollständige Liste, Schritte 0 bis 16 | ARCHITECTURE §9, D54 |
| FKs auf `Device` (S-4) | `RefreshToken` und `ApiKey` `CASCADE`, `PlaybackSession` `RESTRICT` | D57 |
| Device beim Login und Uhrensprung (E-9) | `deviceId` aus dem Client-Speicher, bei fremdem Device oder `AccessRevokedAt` in der Zukunft ein neues Device | D56 |
| SSE-Basis und Timer | in M0, Job-System in M1 | D58 |
| Backup vor der Migration | erst ab M1 | D58 |
| Postgres in lokalen Tests | `SNUGSHELF_TEST_PG`, sonst Testcontainers | D58 |
| Node | 24 LTS | D58, DEPLOYMENT |
| Warnung zu `Http:TrustedProxies` | beim ersten Request mit `X-Forwarded-For` | D58, ARCHITECTURE §11 |
| WebUI in M0 | Auth-Seiten, Admin-User, Hinweise, „Über“ | D58 |

**Bleibt offen, blockiert den Start aber nicht** (wird im jeweiligen Schritt geprüft, nicht entschieden):
- Runner der eigenen GitLab-Instanz: privilegiertes `docker:dind`, `buildx` und `binfmt` für arm64, Services für Postgres und PgBouncer (T1, Spike e).
- Allowlist der Lizenzen für `license:check`. In T5 umgesetzt als `tools/licenses/allowed.json`: MIT, BSD-2/3-Clause, 0BSD, ISC, Apache-2.0, MPL-2.0, LGPL-2.1+/3.0, GPL-3.0+, AGPL-3.0, Zlib, Unlicense, CC0-1.0, CC-BY-4.0 (nur Daten), BlueOak-1.0.0, dazu **PostgreSQL** (Npgsql, freizügig wie BSD). Abweichungen nur per Ausnahme mit Begründung (`tools/licenses/exceptions.json`).

## Reihenfolge

```
T0 ─ T1 (Spikes, parallel) ─┐
T2 ─ T3 ─ T4 ─ T5 ──────────┴─ T6 ─ T7 ─ T8 ─ T9 ─ T10 ─ T11 ─ T12 ─ T13 ─ T14 ─ T15
```

T1 läuft neben T2 bis T5. Spike a muss vor T6 fertig sein, Spike b vor dem Dockerfile in T5.

### T0: Repo-Basis ✅ (erledigt)
`git init -b main`, `LICENSE.md` (AGPL-3.0), `.gitignore`, Remote `origin`. Offen davon nur noch der Stand-Satz in `CLAUDE.md`, sobald Code entsteht.

### T1: Spikes (Ergebnis ersetzt jeweils den Satz „klärt ein Spike“ im Dokument) ✅ bis auf zwei Reste (2026-11-18)
**Ergebnis:** a, b und d gemessen bzw. belegt (DATABASE, DEPLOYMENT). Reste: c) PG 19.0 ist GA (19.11.2026), `postgresql-client-19` kommt seit 2026-11-20 aus PGDG `main`; `postgres:19` fehlt auf Docker Hub noch, `allow_failure` bleibt bis dahin. d) Die Erkennung über zwei `pg_backend_pid()` trägt nicht, verlässlich ist `ProcessID` ≠ `pg_backend_pid()`, entschieden: jeder Pooler wird abgewiesen (D59). e) aus dem Runner-Manifest gelesen, der Probe-Job in T5 misst `buildx`, `binfmt` und die Service-Aliase.

- a) Npgsql auf ICU-Collations (postgres:18): Wie werden `Contains`, `StartsWith`, `EndsWith` und `IndexOf` übersetzt, und läuft das auf nicht-deterministischen Collations? Dazu Entwurf des Tests, der verbotene Übersetzungen findet. → [features/DATABASE.md](features/DATABASE.md)
- b) jellyfin-ffmpeg: Paketquelle und Paketname für noble amd64 und arm64 → [DEPLOYMENT.md](DEPLOYMENT.md), Grundlage für `tools/install-jellyfin-ffmpeg.sh`
- c) PG 19: GA (angekündigt für den 19.11.2026), `postgres:19`, `postgresql-client-19` im PGDG-Repo. Wenn alles da ist, `allow_failure` aus DATABASE und DEPLOYMENT streichen.
- d) Pooler-Erkennung: zweimal `pg_backend_pid()` gegen PgBouncer mit `pool_mode=transaction` und ohne Pooler.
- e) Runner-Fähigkeiten (siehe oben).

**Fertig:** Jedes Ergebnis steht im Zieldokument, mit Quelle oder Messung. Der Spike-Code wird zum Test oder gelöscht.

### T2: Solution-Gerüst ✅ (2026-11-18)
Projekte und Abhängigkeiten laut ARCHITECTURE §3, je Projekt ein `*.Tests`, dazu `Snugshelf.IntegrationTests`. `global.json` (SDK 10), `Directory.Build.props` (Nullable, `TreatWarningsAsErrors`), zentrale Paketversionen, `packages.lock.json` (CI-Cache-Key laut DEPLOYMENT). Architekturtests (NetArchTest): Abhängigkeitsrichtung, Raw SQL nur in `Data.Postgres` und `Data.Sqlite`.
**Fertig:** `dotnet build` ohne Warnung, Architekturtests grün, und ein Test mit absichtlichem Verstoß schlägt fehl.

### T3: `web/`-Gerüst ✅ (2026-11-18, `openapi-typescript` erst in T5: 7.13 erwartet TypeScript 5, das Gerüst nutzt 6.0, weil `typescript-eslint` 8.73 TypeScript 7 noch nicht trägt)
Vite, React, TS, Node 24, TanStack Router und Query, i18next (de/en), `base: './'`, Leser für den `Http:BaseUrl`-JSON-Block (ARCHITECTURE §8), `web/src/platform/secure.ts` mit ESLint-Regel `no-restricted-properties` (D36), Vitest. Den API-Client erzeugt `openapi-typescript` aus `docs/api/openapi.json`, angebunden in T5.
**Fertig:** `npm run lint`, `typecheck` und `test` grün. Eine Testdatei mit `navigator.locks` außerhalb von `secure.ts` lässt den Lint scheitern.

### T4: `.claude/verify.js` ✅ (2026-11-18, roter Test → exit 2, ohne Docker und ohne `SNUGSHELF_TEST_PG` → exit 3)
Baut und testet Server und Web. Postgres kommt aus `SNUGSHELF_TEST_PG`, sonst über Testcontainers (D58). Die Zeile `BITTE PRUEFEN UND FERTIGSTELLEN` wird entfernt.
**Fertig:** grün auf sauberem Stand, `exit ≠ 0` bei einem roten Test (einmal absichtlich geprüft), ohne Docker eine klare Meldung.

### T5: Host-Grundgerüst, Pipeline und Image ✅ (2026-11-18, Pipeline auf `main` grün ab `5dac5ab`)
**Stand:** Host, CLI, Health, `/system/info`, problem+json, OpenAPI-Export, `web/src/api` (openapi-typescript 7.13 per npm-`overrides` auf TS 6, dazu `openapi-fetch`), Dockerfile, `.gitlab-ci.yml` mit `probe:runner`, Tools und Lizenzprüfung sind da, `verify.js` grün. Das Image ist lokal (arm64) und in der Pipeline (amd64 und arm64, `smoke:image`, Trivy ohne HIGH/CRITICAL) geprüft, `probe:runner` ist gemessen und steht nur noch auf manuell (DEPLOYMENT). Zwei Korrekturen aus den ersten Läufen: DOCKER_HOST/TLS setzt die Pipeline selbst (Vorlage `.dind`), buildx braucht einen Docker-Context. Abweichungen vom Entwurf: `test:server` als zwei Jobs statt Matrix (nur PG 19 mit `allow_failure`), .NET portabel statt je RID veröffentlicht, Smoke-Test `smoke:image` bis `e2e` (T14) kommt, `THIRD-PARTY-NOTICES.md` vorerst nur als CI-Artefakt (ins Image mit T14), eigenes TLS ohne Reload (T9), `Logging:MinimumLevel` neu in der Tabelle.

- Optionen für jede Einstellung aus der Tabelle in ARCHITECTURE §9 (D39) samt `_FILE`, Validierung beim Start. Zeitzone. Serilog (JSON nach stdout, Datei mit Rotation, Maskierung von `st`, `token` und `/stream/`-Segment).
- CLI-Abzweig vor dem Host (Schritt 0) mit `healthcheck`. `/health/live` und `/health/ready` ohne BaseUrl. Startschritte 1 bis 3 und 16. Graceful Shutdown als Gerüst (§9).
- `GET /system/info` (Version, `minClientVersion`, `license`, `sourceUrl`), `problem+json`-Grundlage, OpenAPI-Export (`tools/export-openapi.sh` → `docs/api/openapi.json`).
- `.gitlab-ci.yml`: `test:server` (Matrix PG 18/19), `test:web`, `migrations:check` (ab T6), `openapi:check`, `license:check` (erzeugt `THIRD-PARTY-NOTICES`), `build:image`, `scan:trivy`, `e2e` (ab T14), `publish:edge`. Die `needs` prüft der CI-Lint.
- Dockerfile laut DEPLOYMENT (Cross-Build, Node 24, Ordner mit UID 1000, Wrapper `snugshelf`, `HEALTHCHECK`).
**Fertig:** Die Pipeline ist auf `main` grün, das Image startet (noch ohne DB) und läuft als UID 1000, `snugshelf healthcheck` meldet gesund. Tests: kein `st` im Request-Log, Abbruch mit `chown`-Hinweis bei nicht schreibbarem Ordner, `healthcheck` ohne Host.

### T6: DB-Schicht (Spike a vorher) ✅ (2026-11-18, lokal `verify.js` grün, auf `main` mit der CI-Pipeline grün)
**Stand:** `IDatabaseProvider` mit Postgres- und SQLite-Provider, Migrationen `InitialCreate` (Meta-Tabelle `DatabaseInfo`, `pg_trgm`, Collation `snugshelf_ci`) in beiden Provider-Projekten, `tools/add-migration.sh` und `tools/check-migrations.sh` (auch in `verify.js`), Modell-Regeln, `AllDatabaseKinds`/`TestDatabase`/`TestHost` in den Integrationstests, Startschritte 4 bis 6 und 8 in `DatabaseStartup` (Host und CLI), `InstanceLockMonitor`, `db upgrade`, `InProcessJobLock`, `deploy/docker-compose*.yml`, `migrations:check`, `smoke:image` mit beiden Providern. Entscheidung vorab: D59 (jeder Pooler wird abgewiesen). Abweichungen vom Entwurf: Fähigkeiten über Fabrikmethoden des Providers statt `RegisterServices` (DATABASE), PgBouncer und `postgres:17` per Testcontainers statt als CI-Service, `verify.js` braucht seitdem immer Docker, neue Exit-Codes 65, 69, 70, 75.
`IDatabaseProvider`, beide Provider, getrennte Migrations-Projekte, `tools/add-migration.sh` und `check-migrations.sh`, Modell-Regeln (GUIDv7, `DateTimeOffset` in UTC bzw. als Ticks, `Version` als Concurrency Token), Fixture mit `DatabaseKind` für beide Provider. Startschritte 4 bis 6 und 8: Versionsprüfung, Pooler-Erkennung, Warnung zu SQLite auf Netz-FS, `IInstanceLock` beider Provider samt Prüfung alle 30 s und Verhalten bei Verlust, `database.lock`, `pg_trgm`, `AutoMigrate=false` mit Abbruch. Schema-Prüfung der CLI (D50) und `db upgrade` ohne Backup (D58). `IJobLock` (in-process). compose-Beispiele für Postgres (PGDATA ab PG 18) und SQLite.
**Fertig:** Der Container startet mit Postgres und mit SQLite. Eine zweite Instanz startet nicht (beide Provider). Abbruch bei fehlendem Connection-String, bei anderem Provider, bei falscher PG-Major-Version und hinter PgBouncer. `has-pending-model-changes` ist in der CI grün.

### T7: Admin-Hinweise, SSE-Basis und Timer (D58) ✅ (2026-11-19, lokal `verify.js` grün, auf `main` mit der CI-Pipeline grün)
**Stand:** `AdminNotice` (Migration `AddAdminNotice`, `AdminNoticeService` in Data mit `IAdminNotices` in Core), `GET /admin/notices` und `ack` unter der Policy `admin`, `IEventBus` (Core) mit `InProcessEventBus`, `EventHub` (Puffer, Wiederaufnahme, `CloseUser` für T10), `/events`, `IEventVisibility`, `TimerScheduler` mit `IScheduledTimer` und `CronSchedule`. Auth bis T10: Platzhalter `PendingBearerHandler` (jede geschützte Route 401), die Tests ersetzen ihn durch `TestAuthHandler`. Abweichungen vom Entwurf: `server-updated` wird an der Version in der `Last-Event-ID` erkannt (ARCHITECTURE §7), noch kein Timer registriert. Nebenbei behoben: Serilog setzte je Host das statische `Log.Logger`, mehrere Hosts in einem Testprozess schrieben in fremde Senken (`preserveStaticLogger`, Request-Log mit dem Logger des Hosts).
`AdminNotice` mit Dedupe über (Code, Scope), `GET /admin/notices`, `ack`. `IEventBus` (in-process), `/events` mit Header-Auth (Prüfung zunächst gegen einen Test-Auth-Handler, die echte kommt in T10), Heartbeat alle 15 s, Boot-ID in der Event-ID, `resync`, `IEventVisibility` mit den Typen `notice`, `server-updated` und `resync`. Timer-Infrastruktur mit Cronos in `Server:TimeZone`.
**Fertig:** `/events` ohne Header → 401. Je Event-Typ ein Empfänger-Test. Unbekannte `Last-Event-ID` → `resync`. Test für die Zeitumstellung in beide Richtungen.

### T8: Schlüsselverwaltung (Infrastruktur) ✅ (2026-11-19, lokal `verify.js` grün, auf `main` mit der CI-Pipeline grün)
**Stand:** `KeyStore` in `src/Snugshelf.Server/Keys/` mit Data Protection (`FileSystemXmlRepository` in `/config/keys`), `signing.protected` (JWT- und HMAC-Ring mit `kid`) und `pseudonym.protected`, `AtomicFile` (temporäre Datei, `fsync`, `rename`, Reste beim Laden entfernt), Lock `keys`, Timer `key-rotation` (stündliche Prüfung, Rotation nach 90 Tagen, 48 h Überlappung) mit `KeysRotated`/`source=timer` über `ISecurityAudit` (bis T10 `LoggingSecurityAudit`). `IKeyRotation` kennt schon `Immediate` für T12. Abweichungen vom Entwurf: Laden nach Startschritt 8 (unter dem Start-Lock), neuer Exit-Code 74 für unlesbare Schlüssel.
Data Protection in `/config/keys`, JWT- und HMAC-Schlüssel mit `kid`, Pseudonym-Schlüssel (D37, rotiert nie), atomares Schreiben, Lock `keys`, Timer `key-rotation` mit 48 h Überlappung und Audit `KeysRotated` (`source=timer`, die Audit-Tabelle kommt in T10, bis dahin hinter einer Schnittstelle).
**Fertig:** Rotation und Überlappung mit Fake-Clock getestet. Ein Neustart behält die Schlüssel. Die Dateien sind nie halb geschrieben (Abbruch-Test).

### T9: Öffentlich betreibbar (D10) ✅ (2026-11-19, lokal `verify.js` grün, auf `main` mit der CI-Pipeline grün)
**Stand:** `NetworkPolicy`, Forwarded-Header nur von `Http:TrustedProxies` samt Warnung (D58), `Admin:AllowedNetworks` in der Policy `admin`, Rate-Limit-Policies, `IFailedAttemptThrottle` für T10/T11, Security-Header und CSP, CORS, HSTS, SPA-Auslieferung mit Datenblock und `<base>`, `TlsCertificateStore` mit Watcher, Startschritt 14 und Timer `certificate-check` (ARCHITECTURE §8, §11). Abweichungen vom Entwurf: Die progressive Verzögerung antwortet mit 429 `auth.too_many_attempts` und `Retry-After` statt zu warten, `<base href>` zusätzlich zum Datenblock, neuer Exit-Code 66, die Grenzen der Policies sind feste Werte in `RateLimitOptions` statt Einstellungen. Die Policy `auth` hängt erst an den Endpunkten aus T10/T11.
Forwarded-Header nur von `Http:TrustedProxies`, die Warnung beim ersten Request mit `X-Forwarded-For` (D58), `Http:LocalNetworks`, `Admin:AllowedNetworks`, Rate-Limit-Policies `auth`, `api`, `media`, `hooks` und `search` samt progressiver Verzögerung je (User, IP) bzw. je IP, Security-Header und CSP ohne `unsafe-inline`, BaseUrl als JSON-Block in `index.html`, CORS, HSTS nur auf HTTPS, `Cache-Control` für gehashte Assets, eigenes TLS mit Reload und Timer `certificate-check` (Startschritt 14).
**Fertig:** Tests für Spoofing ohne `TrustedProxies`, für Rate-Limits, für die CSP (kein Inline-Script in `index.html`), für den TLS-Reload und für den Hinweis 14 Tage vor Ablauf (Fake-Clock).

### T10: Auth ✅ (2026-11-19, lokal `verify.js` grün, auf `main` mit der CI-Pipeline grün)
**Stand:** Entities `User`, `Device`, `RefreshToken`, `SecurityAudit`, `Invitation`, `PasswordResetCode` mit Migration `AddAuth` (beide Provider), Argon2id (`IPasswordHasher`), `AccessTokenService` und `AccessTokenHandler` statt `PendingBearerHandler`, `UserAuthStateCache` mit Test-Hook `UserAuthStateCacheHooks`, `AuthRevocation` als zentraler Dienst für Generation und Device-Widerruf, `AuthService` (Login, Refresh, `logout`, `logout-all`), `RefreshReuseCache`, `ActivityBuffer`, `SecurityAuditService` (Data) statt `LoggingSecurityAudit`, Startschritt 13 (`SetupBootstrap`) und `POST /setup` (ARCHITECTURE §7 „Umsetzung (M0 T10)“, §11). Tests: `tests/Snugshelf.IntegrationTests/Auth/` gegen beide Provider, `tests/Snugshelf.Server.Tests/AuthUnitTests.cs`. Abweichungen vom Entwurf: neue Spalten `User.NameKey`, `RefreshToken.RevokedAt` und `CreatedAt` an Device, RefreshToken, Invitation, PasswordResetCode; `AdminNotice.AcknowledgedBy` ohne FK (DATA_MODEL); User-Felder späterer Meilensteine noch nicht angelegt; neuer Problem-Code `auth.token_expired`; Timer `activity-flush`. `/auth/reset` und `/auth/invite` (Einlösen) kommen mit T11, weil erst dort Codes entstehen.
Entities und Migrationen: `User`, `Device`, `RefreshToken` (Indexe `Hash` unique und `FamilyId`, FKs laut D57), `SecurityAudit`, `Invitation`, `PasswordResetCode`. Argon2id. Startschritt 13 (Setup-Token, Admin per Env) und `POST /setup`. Login mit `deviceId` (D56), JWT mit `sub`, `role`, `gen`, `did`, `iat`, `iatms` und `kid`. `IUserAuthStateCache` mit Zähler gegen den Wettlauf und Verwerfen nach dem Commit (D45). Refresh mit Rotation, Reuse-Erkennung und Reuse-Intervall (D29), `logout`, `logout-all`. **Ein zentraler Dienst erhöht `TokenGeneration`.** Er verwirft den Cache, löscht den Klartext des Nachfolgers und schreibt das Audit. M3 hängt dort das Beenden der Sessions ein (D41). `LastActivityAt` über einen Schreibpuffer (höchstens einmal je Stunde). Das SSE schließt Streams bei Sperre oder Generation.
**Fertig:** die Auth-Tests aus der Liste unten, dazu E-9 mit Fake-Clock und `/setup` ohne bzw. mit falschem Token → 403.

### T11: User-Verwaltung (Admin) ✅ (2026-11-19, lokal `verify.js` grün, auf `main` mit der CI-Pipeline grün)
**Stand:** `Users/UserAdminService` (Admin-Endpunkte unter `/users`, alles unter `admin-set`), `Auth/AccessCodes` und `Auth/AccountCodeService` (`POST /auth/reset`, `POST /auth/invite`), `AuthService.ChangePasswordAsync` (`PUT /users/me/password`), `AuthRevocation` um `DisableUser`, `EnableUser`, `ChangeRole` und `UserDeleted` erweitert, Löschschritte `IUserDeletionStep` in `Snugshelf.Data/Users`, Systemuser `deleted` per Migration `AddSystemUserDeleted`, CLI `admin reset-password` und `admin list` (ARCHITECTURE §7 „Umsetzung (M0 T11)“). Tests: `tests/Snugshelf.IntegrationTests/Users/` gegen beide Provider (`UserAdminTests`, `UserDeletionTableTests`), `tests/Snugshelf.Server.Tests/AccessCodeTests.cs`. Neue Problem-Codes `user.not_found`, `user.last_admin`, `user.self_lockout`, `auth.code_invalid`. Rollenwechsel über `PATCH /users/{id}` (`role`). `purgeHistory` wirkt erst mit den Wiedergabe-Tabellen (M3). Bekannte Grenze: Sperren und Löschen eines anderen Admins können `user.last_admin` über die API nie auslösen (der Handelnde ist selbst aktiver Admin), die Prüfung bleibt als Schutz, erreichbar ist nur das Herabstufen des letzten Admins.
Einladung (Code nur einmal in der Antwort, D42), Reset-Code, Sperren und Entsperren, Rollenwechsel (Herabstufen erhöht die Generation, D43), Löschen mit und ohne Historie samt Systemuser `deleted`. Die Löschtabelle aus ARCHITECTURE §7 gilt für die Tabellen, die es in M0 gibt. Schutz des letzten Admins unter `admin-set` (D38), `PUT /users/me/password`, CLI `admin reset-password` und `admin list`.
**Fertig:** Tests aus der Liste unten. Zur Löschtabelle ein Test, der für jede vorhandene User-Tabelle eine Regel verlangt, damit spätere Tabellen nicht durchrutschen.

### T12: Sofort-Rotation ✅ (2026-11-19, lokal `verify.js` grün, auf `main` mit der CI-Pipeline grün)
**Stand:** `Keys/KeyRotationService` hinter `POST /admin/keys/rotate` (Policy `admin` und `auth`, Passwort mit `IFailedAttemptThrottle` je User und IP, falsches Passwort 403 `auth.invalid_credentials`), `revokeLogins` fehlt = `true`. `AuthRevocation.RaiseAllGenerationsAsync` erhöht die Generation aller User per `ExecuteUpdate` in der Transaktion des Audits `KeysRotated` (`source=api|cli`, `revokeLogins`, neue `kid`s), nach dem Commit leert `AllUsersChange.Committed` Cache, Reuse-Intervall und alle Event-Streams (`EventHub.CloseAll`). Danach eine `AdminNotice` `keys.rotated`. CLI `Cli/KeysCommand` (`keys rotate --now [--keep-logins]`) holt den Start-Lock (läuft der Server: Exit 75) und baut die Schlüssel über dieselbe Verdrahtung wie der Host (`AddSnugshelfKeys`). Tests: `tests/Snugshelf.IntegrationTests/Keys/KeyRotationTests.cs` gegen beide Provider. Abweichungen vom Entwurf: Die Schlüssel rotieren vor der DB-Transaktion (scheitert sie, sind die alten Tokens trotzdem ungültig, ein zweiter Aufruf holt den Widerruf nach). Bild-Tokens gibt es erst mit T13, geprüft ist hier nur, dass die alte `kid` des HMAC-Schlüssels sofort nicht mehr gilt.
`POST /admin/keys/rotate` mit Passwort und `revokeLogins` (D33), CLI `keys rotate --now [--keep-logins]` bei gestopptem Server.
**Fertig:** Alte Access- und Bild-Tokens → 401, mit `revokeLogins` auch jeder Refresh. Das CLI bricht bei laufendem Server ab.

### T13: Signierte Medien-URLs ✅ (2026-11-19, lokal `verify.js` grün, auf `main` mit der CI-Pipeline grün)
**Stand:** `Snugshelf.Core.Security.MediaUrlSigner` (`IMediaUrlSigner`, in `MediaUrls.cs`) und `Snugshelf.Core.Playback.ISessionLiveness` samt `SessionEndReason`. Formate, Prüfreihenfolge und Status in ARCHITECTURE §7 „Umsetzung (M0 T13)“. Test-Doubles `FakeSessionLiveness` und `FakeSigningKeys` in `tests/Snugshelf.Core.Tests/Fakes.cs`, Unit-Tests in `MediaUrlSignerTests`, die Rotation mit dem echten `KeyStore` in `tests/Snugshelf.Server.Tests/MediaUrlKeyRotationTests.cs`. Abweichungen vom Entwurf: Der Signierer ist noch nicht im DI registriert, eine echte `ISessionLiveness` kommt mit den Sessions (M3), die ersten Aufrufer mit `/images` (M1) und `/stream` (M3). Die Generation steht nicht im Bild-Token, der Aufrufer liest die UserId per `ReadImageToken` und prüft gegen die aktuelle Generation.
`IMediaUrlSigner` (Session-Token, Bild-Token in 24-h-Fenstern, gültig bis N+1), `ISessionLiveness` in Core mit Test-Double (D17).
**Fertig:** Unit-Tests für Signatur, fremde Ressource, fremden User, Generation, Bildfenster und `kid` nach `keys/rotate`.

### T14: WebUI in M0 (D58) ✅ (2026-11-19, lokal `verify.js` grün samt E2E, auf `main` mit der CI-Pipeline grün inkl. `e2e`)
**Stand:** Seiten, Token-Handling und Event-Stream laut ARCHITECTURE §8 „Umsetzung (M0 T14)“. Server-Ergänzungen (API-first, auch für Apps): `setupRequired` in `/system/info`, `GET /users/me`, `GET /system/licenses` (`Api/ThirdPartyLicenses.cs`, Dateien aus `tools/check-licenses.sh`). `THIRD-PARTY-NOTICES.md` und `third-party-programs.json` kommen über `license:check` ins Image, `SOURCE_URL` als Build-Arg aus der CI-Variable `SNUGSHELF_SOURCE_URL`. E2E `web/e2e/onboarding.spec.ts` (Projekte `prefix` und `lan`, axe), lokal in `verify.js`, in der CI als Job `e2e` gegen das Image. Abweichungen vom Entwurf: eigener SSE-Parser statt `@microsoft/fetch-event-source`, auf macOS läuft der LAN-Lauf mit Google Chrome (ARCHITECTURE §8). Offen: `sourceUrl` zeigt bis zum Setzen der CI-Variable auf den internen Host.
Ersteinrichtung (Setup-Token, Admin), Login mit „Code eingeben“, Einladung und Reset einlösen (Code aus dem Fragment), eigenes Passwort, „Abmelden auf allen Geräten“, „Über“ (AGPL §13, `THIRD-PARTY-NOTICES`, Quell-Version von jellyfin-ffmpeg), Admin-Seiten für User und Hinweise. Token-Handling: Access-Token nur im Speicher, Refresh-Token in IndexedDB, `deviceId` in IndexedDB, Refresh unter Web Lock mit Fallback, Ablauf nach `auth.token_revoked`. Ein SSE-Stream je Browser über Web Locks und `BroadcastChannel`, ohne Secure Context je sichtbarem Tab. Banner ohne Secure Context.
**Fertig:** Playwright-E2E Setup → Login → Einladung → Annahme, dazu je ein Lauf mit BaseUrl-Präfix und über `http://` auf einer Nicht-Loopback-Adresse (inkl. „Einladungslink kopieren“). E2E: Passwortwechsel in Tab A, Tab B bleibt angemeldet.

### T15: Abnahme M0 ✅ (2026-11-19, lokal `verify.js` grün, auf `main` mit der CI-Pipeline grün)
**Stand:** Jedes Ausstiegskriterium und jeder Sicherheitstest unten ist einem Test zugeordnet (Klassen in `tests/Snugshelf.IntegrationTests`, wenn nicht anders genannt, alle gegen beide Provider). Am Image prüft `smoke:image` (beide Plattformen): Start mit SQLite und Postgres, zweite Instanz → Exit 75 (beide Provider), UID/GID 1000, `/setup` ohne Token → 403 (neu, per `busybox` im Netz des Containers, das Image hat kein curl) und `docker exec … snugshelf admin reset-password admin` (neu). Beim ersten Lauf in der CI gefunden und behoben: Das Image lieferte die WebUI nicht (ohne `WORKDIR /app` war das Content-Root `/`), und `e2e` startete nach `smoke:image [linux/arm64]` die arm64-Variante unter QEMU (jetzt `--platform linux/amd64`, amd64 ist Hauptplattform). Lücken, die die Abnahme geschlossen hat: der Notzugang per `docker exec` im Smoke-Test, `admin list` gegen einen anderen Migrationsstand (`Database/StartupTests.Admin_list_against_another_schema_state_fails`, vorher nur der allgemeine CLI-Modus) und der Code von `admin reset-password` nach `AutoMigrate=false` und `db upgrade` (`Without_auto_migrate_start_aborts_until_db_upgrade`).
Ausstiegskriterien aus der ROADMAP: Start mit Postgres und SQLite, keine zweite Instanz, `/setup` ohne Token → 403, die M0-Sicherheitstests unten grün, UID 1000. Dazu `CLAUDE.md` nachziehen (Stand, Struktur, Verweise) und die Liste hier abhaken.

## Sicherheitstests aus ARCHITECTURE §10, die zu M0 gehören

Stand T15: alle Punkte grün, hinter ✅ steht der Test. Alle anderen Tests aus §10 brauchen Sessions (M3), Bibliotheken (M1), Restore (M1), Import (M3.5), Löschregeln (M4) oder API-Keys und Geräte-Verwaltung (M5).

- **T9:** Forwarded-Header-Spoofing ohne `Http:TrustedProxies`, Rate-Limits. ✅ Server.Tests `ForwardedHeaderTests`, `RateLimitTests`
- **T7:** `/events` ohne Header → 401, je Event-Typ ein Empfänger-Test. ✅ Server.Tests `EventStreamTests`, `EventHubTests.Recipients_per_type`
- **T5:** Das Request-Log enthält kein `st`. ✅ Server.Tests `HostEndpointTests.Request_log_contains_no_tokens`, `LogMaskingTests`
- **T10:**
  - Zwei parallele Refreshes → derselbe Nachfolger, keine `AdminNotice`. ✅ `Auth/RefreshTests`
  - Wiederholung nach 31 s oder ein älteres Token der Familie → die Familie ist widerrufen. ✅ `RefreshTests`
  - Refresh, `logout-all`, danach das alte Token nach 5 s → 401 `auth.refresh_revoked`. ✅ `RefreshTests`
  - Neustart innerhalb des Reuse-Intervalls → 401 `auth.refresh_retry_unavailable` ohne Widerruf. ✅ `RefreshTests`
  - Gesperrter User mit altem Access-Token → sofort 401. ✅ `Auth/AccessTokenTests`
  - Gelöschter User mit altem Access-Token → 401. ✅ `AccessTokenTests`
  - Reuse-Erkennung, danach das alte Access-Token des Devices → 401, auch nach einem Neustart. Ein anderes Device → 200, eine neue Anmeldung desselben Devices → 200. ✅ `RefreshTests`
  - Logout, danach das alte Token → 401, eine neue Anmeldung in derselben Sekunde → 200. ✅ `AccessTokenTests`
  - Sperre während eines Cache-Fehltreffers (Test-Hook) → 401. ✅ `AccessTokenTests`
  - Ersteinrichtung komplett: `/setup` 403, Env-Admin überschreibt nichts. ✅ `Auth/SetupTests`, `smoke:image`
- **T11:**
  - Herabgestufter Admin mit altem Token → `/users` 401. ✅ `Users/UserAdminTests`
  - Herabstufen scheitert mit 409 → das alte Token gilt weiter. ✅ `UserAdminTests`
  - Sperren und Entsperren → Login ohne Neustart. ✅ `UserAdminTests`
  - Falscher Reset-Code 20× → progressive Verzögerung. Ein zweiter Code macht den ersten ungültig, ein eingelöster Code gilt kein zweites Mal. ✅ `UserAdminTests`, Server.Tests `FailedAttemptThrottleTests`
  - Letzter Admin: alle 409-Fälle, dazu parallele Sperren. ✅ `UserAdminTests`
  - CLI `admin reset-password` bei laufendem Server: Code über `/auth/reset` einlösbar, die Generation steigt, der Code steht nicht im Log. ✅ `UserAdminTests`
  - `deleted`: verweigert bzw. 404, Notzugang → `ResetViaCli` und `AdminNotice`. ✅ `UserAdminTests`
  - Admin sperrt User, beide werden gelöscht → beide Pseudonyme in `Detail`. ✅ `UserAdminTests.Deleting_follows_the_table_and_pseudonymizes_the_audit`
  - User löschen → keine verwaisten Zeilen, `SecurityAudit.UserId = null`. ✅ ebenda, `UserDeletionTableTests`
  - Admin löschen, der eingeladen hat → Einladung bleibt gültig, `CreatedBy` und `AcknowledgedBy = null`. ✅ ebenda
  - E2E `docker exec … snugshelf admin reset-password admin` → Code, keine Migration im Log. ✅ `smoke:image`
- **T6/T11:**
  - `admin list` gegen einen anderen Migrationsstand → Exit ≠ 0. ✅ `Database/StartupTests`
  - `AutoMigrate=false` mit neuem Image → Abbruch, `db upgrade`, Start, danach liefert `admin reset-password` einen Code. ✅ `StartupTests`
- **T12:**
  - `POST /admin/keys/rotate` → alte Tokens 401, mit `revokeLogins` auch der Refresh. ✅ `Keys/KeyRotationTests`
  - CLI `keys rotate --now` bei laufendem Server → Abbruch. ✅ `KeyRotationTests`
- **T13:** Signatur, Generation, Bildfenster (Teil von D17 ohne `PlaybackSession`). ✅ Core.Tests `MediaUrlSignerTests`, Server.Tests `MediaUrlKeyRotationTests`
- **T14 (E2E):** Passwortwechsel mit zwei Tabs. ✅ `web/e2e/onboarding.spec.ts`
- **Später ergänzt:**
  - `admin reset-password` neben 10 simulierten Streams ohne `SQLITE_BUSY` (M3).
  - Device nach 91 Tagen von `housekeeping` gelöscht (M1).
  - Widerruf eines einzelnen Devices (M5).
