# Roadmap

> Jeder Meilenstein endet mit grüner Pipeline, lauffähigem Image, Tests und erfüllten **Ausstiegskriterien**. Reihenfolge = Abhängigkeiten. Die Zahlen in den Ausstiegskriterien sind Startwerte und werden im Meilenstein selbst geschärft.
>
> **Referenz-Hardware** (Produkt-Referenz, nicht die <redacted>, D16) für alle Leistungs-Kriterien: 4 CPU-Kerne, 8 GB RAM, NVMe-SSD für `/config`, DB und `/transcode`, NVIDIA-GPU ab Turing für NVENC.

## M0: Fundament
Zerlegt in umsetzbare Schritte mit Fertig-Kriterien: [M0_TASKS.md](M0_TASKS.md) (Zuschnitt D58).
- [x] Ordner `plex-clon` → `snugshelf` umbenennen, Repo (`git init -b main`, Remote `example.org.example.org/private/snugshelf`), `LICENSE.md` (AGPL-3.0 aus Nachbarrepo kopieren, D14), `.gitignore`, `CLAUDE.md`
- [x] Solution-Gerüst laut [ARCHITECTURE.md](ARCHITECTURE.md) §3, Test-Projekte, `Directory.Build.props` (Nullable, TreatWarningsAsErrors)
- [x] `web/`-Gerüst: Vite + React + TS (relative Assets, `Http:BaseUrl` zur Laufzeit), i18next (de/en), Routing, API-Client-Generierung, `web/src/platform/secure.ts` samt ESLint-Regel gegen Secure-Context-APIs außerhalb (D36)
- [x] `.claude/verify.js` baut und testet Server und Web
- [x] Dockerfile (Cross-Build, Volumes mit UID 1000) + `.gitlab-ci.yml` (test → build → verify → publish `:edge`, `needs` per CI-Lint prüfen), `openapi:check` + `tools/export-openapi.sh`, `license:check`
- [x] Spikes vor dem DB-Code (2026-11-18, Reste in [M0_TASKS.md](M0_TASKS.md) T1): Npgsql-Übersetzungen auf ICU-Collations (postgres:18), jellyfin-ffmpeg-Pakete für noble amd64 + arm64, Stand von PG 19 (GA, `postgres:19`, `postgresql-client-19`), Erkennung von Transaction-Poolern (`pg_backend_pid`, PgBouncer in der CI)
- [x] Konfiguration, Zeitzone, Serilog mit Rotation und Maskierung von `st`, Health-Endpunkte + `healthcheck`-Unterbefehl (ohne Host), Graceful Shutdown und feste Startreihenfolge (ARCHITECTURE §9), Startprüfung schreibbarer Ordner, `GET /system/info`, „Über“-Seite (AGPL §13)
- [x] Admin-Hinweise (`AdminNotice` mit Dedupe, SSE-Event `notice`), weil schon die `Http:TrustedProxies`-Warnung in M0 sie braucht. Dazu die SSE-Basis (`/events` mit Header-Auth, Heartbeat, Boot-ID, `resync`, `IEventVisibility`) und die Timer-Infrastruktur (Cronos, `Server:TimeZone`), D58
- [x] (2026-11-18, T6) DB-Schicht laut [features/DATABASE.md](features/DATABASE.md): `IDatabaseProvider`, Postgres 18/19 (Standard, D25) + SQLite, getrennte Migrations-Projekte, `tools/add-migration.sh`, `database.lock`, Start-Lock (D26, eigene Verbindung, Verhalten bei Verlust), Tests gegen beide Provider, compose-Beispiele (PGDATA-Pfad ab PG 18)
- [x] Schlüsselverwaltung: Data Protection in `/config/keys`, eigene JWT- und HMAC-Schlüssel mit `kid` und Rotation, Pseudonym-Schlüssel (D37), Sofort-Rotation über `POST /admin/keys/rotate` mit `revokeLogins` (D33), CLI `snugshelf keys rotate --now [--keep-logins]` nur bei gestopptem Server (beendet offene Sessions, D41), CLI-Wrapper `snugshelf` im Image, Unterbefehle vor dem Host (D41) mit Schema-Prüfung und `db upgrade` für `Database:AutoMigrate=false` (D50)
- [x] Auth: Ersteinrichtung mit Setup-Token bzw. Admin per Env (D18), Login, JWT + Refresh pro Device mit Prüfung von `gen` und `Disabled` je Request (Cache, verworfen nach dem Commit, D45), `did` und `iatms` im Token und `Device.AccessRevokedAt` (D56), Sicherheits-Audit `SecurityAudit` (D51), Reuse-Erkennung (`FamilyId`) und Reuse-Intervall (D29, nur ohne Widerruf, Web Locks in der SPA mit Fallback ohne Secure Context, D36), `TokenGeneration`, `LastActivityAt` (D27), „Abmelden auf allen Geräten“
- [x] User-Verwaltung (Admin): Einladung, Reset-Code (Codes im Body, D42), Sperren und Entsperren, Löschen mit/ohne Historie (Systemuser `deleted`), der letzte aktive Admin lässt sich nicht sperren, löschen oder herabstufen und CLI `snugshelf admin reset-password` als Notzugang, auch im Betrieb (D38). Das Löschen folgt der Tabelle in ARCHITECTURE §7 (D37), sie wächst mit jeder neuen User-Tabelle und wird dort mitgetestet (`PlayEvent` M2, `PlaybackSession` und `UserShowPrefs` M3, `ImportRecord` und `ImportAccountMap` M3.5, `KeepMark` (mit Admin-Schutz an `deleted`), `CleanupRuleUser` und `CleanupAuditEntry` M4, `ApiKey` und `DeviceCode` M5)
- [x] Signierte Medien-URLs (`IMediaUrlSigner`, D17): Session-Token ohne festes Ablaufdatum (Pfadsegment bei HLS) und Bild-Token in 24-h-Fenstern (gültig bis N+1), dazu `ISessionLiveness` (Core) mit Test-Double. Sicherheitstests, soweit sie ohne `PlaybackSession` gehen (Signatur, Generation, Bildfenster). Die echte `ISessionLiveness` über `PlaybackSession` samt ihren Sicherheitstests gehört zu M3. M1 (Bilder) und M3 (Wiedergabe) nutzen den Signierer nur noch
- [x] Öffentlich betreibbar (D10): Rate-Limit-Policies + progressive Verzögerung, `Http:TrustedProxies`/Forwarded-Header mit Startwarnung, `Http:BaseUrl` (als JSON-Datenblock), Security-Header mit CSP ohne `unsafe-inline`, Port 8420 (D15), eigenes TLS (`Http:CertificatePath`) mit Reload und Timer `certificate-check` (D54)
- [x] WebUI in M0: Ersteinrichtung, Login, Einladung/Reset, Admin-Seiten, Playwright-E2E ([M0_TASKS.md](M0_TASKS.md) T14, D58)
- [x] Abnahme M0: Ausstiegskriterien unten prüfen, `CLAUDE.md` nachziehen ([M0_TASKS.md](M0_TASKS.md) T15)

**Ausstiegskriterien:** Container startet mit Postgres und mit SQLite. Eine zweite Instanz auf derselben DB startet nicht. `/setup` ohne Token → 403. Alle Sicherheitstests aus ARCHITECTURE §10, die M0 betreffen, sind grün. Das Image läuft als UID 1000.

**Bei der Umsetzung klären** (Re-Review 1752): im M0-Durchgang entschieden. S-1 → ARCHITECTURE §9 (D54), S-4 → D57, E-9 → D56 (Device beim Login).

## M1: Bibliotheken und Scan (Filme, Serien)
Umsetzung in Wellen (D62): Welle 0 seriell (Schema, Verträge, Job-System-Kern, Lock-Katalog, Bibliotheks-API), Welle 1 parallel im Plan-Register (`m1-scan`, `m1-metadata`, `m1-backup`, `m1-arr`), Welle 2 danach: Altersfreigabe mit `VisibleItemsFor`, WebUI (Bibliotheken, Aufgaben-Seite), `housekeeping` und nächtliche Kette, Benchmarks der Ausstiegskriterien.
- [x] Bibliotheken anlegen (Typ, mehrere Ordner als `LibraryFolder`, Land für Altersfreigaben `RatingCountry`), Zugriff pro User
- [ ] WebUI: Admin-Seite „Bibliotheken“ (anlegen, Ordner, Zugriff pro User) und Bibliotheksauswahl beim Einladen
- [ ] Altersfreigabe: `AgeRating`, `EffectiveAgeRating`, `MaxAge`, `UnratedPolicy`, zentraler Filter `VisibleItemsFor(user)` mit Architekturtest
- [ ] Job-System + Admin-Seite „Aufgaben" mit SSE-Fortschritt, Abgrenzung Job/Timer (D54, `Job` mit Ziel und `Parameters`, `Queued` übersteht einen Neustart, `WaitingForApproval` nie, `housekeeping` als Job mit allen Aufbewahrungsfristen, nächtliche Kette `Jobs:NightlyCron`, D57), Job-Events über die SSE-Basis aus M0 (D58)
- [x] Backup-Job + `snugshelf db restore` (beide Provider, DB + Schlüssel, Manifest mit Schema-Stand, lehnt neueres Schema ab (D50), Restore-Marke `InProgress|Ready` in der DB und Nachlauf beim ersten Start: widerruft Anmeldungen, `DatabaseRestored` (D52), `pre-restore`-Archiv und CLI `db backup` (D55), optional mit Passphrase über Argon2id + AES-GCM mit Archiv-Header, Client je Postgres-Major), Backup vor jeder Migration, CI-Restore-Test
- [x] Scanner: Discover, Namens-Parser Film/Serie (Testtabelle!), ffprobe-Analyse, externe Untertitel, `AddedAt`-Rangfolge mit `AddedAtSource` (D19), Erst-Scan je Ordner (`InitialScanCompletedAt`), *arr-`dateAdded` per Massenabruf je Scan (kein Aufruf pro Datei, im Benchmark messen), Belege für alte MTimes aus realen Entpacker-Ausgaben (SABnzbd/NZBGet) in der Testtabelle
- [x] Missing-Handling (`MissingSince`, `RemovedAt`, Reaktivierung mit `ReactivatedAt`) + Massenverlust-Schutz
- [x] Metadaten: TMDB-Provider (optional), NFO-Provider, Bilder-Cache + feste Größen + SSRF-Schutz, Fix-Match, feste Felder (`LockedFields`), Domain-Event `ItemIdentityChanged` bei jedem Setzen oder Ändern externer IDs (Abonnent `Import` folgt in M3.5), `EpisodeOrdering` je Bibliothek und Serie und `FileNumbering` (Standard `tvdb.aired`) je Bibliothek samt UI und Neuzuordnung per `metadata-refresh` vor dem Event (D48), `IItemPurger` mit `IItemPurgeParticipant` je Fachmodul (D53). Die Teilnehmer wachsen mit ihren Modulen (`Streaming` M3, `Import` M3.5, `Cleanup` M4), je Teilnehmer ein Test „harte Löschung ohne FK-Fehler“ für beide Anlässe. `DELETE /items/{id}?purge=true` als Job `item-purge`, `DELETE /libraries/{id}` als Job `library-delete` mit `Library.DeletingAt`, Locks und Sicherheits-Audit `ItemPurged`/`LibraryDeleted` (D53)
- [x] *arr-Instanzen (D20): Anlegen, Verbindungstest, Pfad-Mapping (`IPathMapper`), Zuordnung zur Bibliothek, Webhook-Secret
- [x] Webhook `POST /api/v1/hooks/arr/{instanceId}` (Teil-Scan, 30 s entprellt)

**Ausstiegskriterien:** Testbibliothek mit 2.000 Dateien in < 5 min gescannt. Parser-Tabelle mit ≥ 300 realen Namen grün. Benchmark auf SQLite (Referenz-Hardware mit NVMe, Vollscan 50.000 Dateien + 10 simulierte Streams mit Fortschrittsmeldungen) ohne `SQLITE_BUSY`-Fehler. Im selben Benchmark gemessen: Speicher des `VisibleItemsFor`-Caches von `/images` (50.000 Items × N User) und Latenz einer Home-Seite mit ~100 Postern, dazu der Refresh-Pfad (Lesen über `RefreshToken(Hash)`, Widerruf über `FamilyId`) mit 1 Mio. `RefreshToken`-Zeilen (D57). Restore-Test grün.

**Bei der Umsetzung klären** (Re-Review 1752, ohne Text in den Feature-Docs). In Welle 0 entschieden: GAP-3/T-2 → D60, GAP-4 → D61, GAP-6 und GAP-8 → D62, P-3/S-7 und T-3 → ARCHITECTURE §1/§7. Offen für Welle 1: GAP-7, A-1, A-2, S-2, S-3, E-7 (Plan `backup` bzw. `metadata`), S-6 (Plan `metadata`).
- GAP-3 und T-2: Lock-Katalog mit Schlüsseln (`scan:{libraryId}`, `cleanup-run`, `import-source:{id}`, `trash`, `keys`, `admin-set` …) und globaler Reihenfolge; Quellen mit `ImportSourceLibrary` ohne Quell-Items, `trash` bei `library-delete`/Ordner-Entfernung, Teil-Scan nach `DeleteViaArr` einstellen statt abwarten, Haltedauer über alle Batches
- GAP-6: Startschritt 12 (`EXECUTING` fortsetzen) als `cleanup-run` unter dem Lauf-Lock statt außerhalb eines Jobs
- GAP-4: Signatur von `IItemPurgeParticipant` für Item-Mengen, Bibliothek und Ordner, Rückgabe der Zähler, Zeitpunkt der `TrashEntry`-Löschung bei `LibraryDelete`
- GAP-7: Betreiber-Anleitung „CLI bei gestopptem Server“ für compose (`run --rm --no-deps`) und Kubernetes (`replicas: 0`, einmaliger Pod), Neustart-Schleife nach `InProgress` → erledigt (m1-backup, DEPLOYMENT „CLI bei gestopptem Server“, „Restore“)
- GAP-8 (Rest): Was Admins in `GET /libraries` bei `DeletingAt` sehen (`deletingAt`, `jobId`)
- A-1: Ausstiegskriterium `library-delete` einer Bibliothek mit 50.000 Items und 1 Mio. `PlayEvent`s, Batch-Größe festlegen. **Welle 1:** Batch 500, 50.500 Items in 2,4 s (SQLite) bzw. 2,1 s (Postgres), Test `LibraryDeleteBenchmark` (`SNUGSHELF_BENCHMARK=1`). Die 1 Mio. `PlayEvent`s folgen mit M2.
- A-2: Leeren des Schemas bei Postgres mit einer Rolle, die nur ihre Tabellen besitzt (Spike, nur eigene Objekte leeren oder Rolle in DEPLOYMENT nennen) → erledigt (m1-backup: nur eigene Objekte, Rechte in DEPLOYMENT, Test `PostgresRestoreRoleTests`)
- S-2: Bei Postgres Leeren und Anlegen der Marke `InProgress` in einer Transaktion → erledigt (m1-backup)
- S-3: Test „viertes `pre-restore`-Archiv“ als „mit Start zwischen den Restores“ formulieren → erledigt (m1-backup, `BackupRestoreTests`)
- E-7: `dataAsOf` im Manifest, wenn das Backup eine `Ready`-Marke vorfindet → erledigt (m1-backup, wird `ArchivedAt` der nächsten Marke)
- P-3 und S-7: Routen-Tabelle §7 um `cleanup.trash_target_exists`, `library.deleting` für `scan`/`PUT` und `item.ordering_unavailable` für `PUT /libraries/{id}` ergänzen, Glossar „Harte Löschung“ um `library-delete`
- T-3: Glossar „entfernt“ um `MediaVersion.RemovedAt` (Grabstein ohne Dateien) ergänzen
- S-6: `FileNumbering` je Serie überschreibbar? Wechsel nur für Serien, deren wirksame Ordnung die Datei-Nummerierung ist. **Entschieden (Welle 1, D48):** nein, nur je Bibliothek.

## M2: WebUI Browse
- [ ] Home-Hubs, Bibliotheksraster (virtualisiert, Filter/Sortierung), Detailseiten Film/Serie/Staffel
- [ ] Suche über `ISearchIndex` (Postgres `pg_trgm`/`tsvector`, SQLite FTS5)
- [ ] Gesehen/Ungesehen mit `PlayEvent(Origin=Manual)` nach D28 (die Tabelle `PlayEvent` kommt dafür schon hier), `PlayCount` als Cache aus Events (D31), Favoriten, Metadaten-Editor (Admin, sendet `ItemIdentityChanged`), Einstellungen für die Altersfreigabe pro User
- [ ] Barrierefreiheit WCAG 2.2 AA als Grundlage, axe-Prüfung in der E2E-Stufe
- [ ] WebUI ohne Secure Context (D36): E2E-Test über `http://` auf einer Nicht-Loopback-Adresse (inkl. „Einladungslink kopieren“), Hinweis-Banner (clientseitig, kein `AdminNotice`)

**Ausstiegskriterien:** axe meldet keine Verstöße der Stufe „serious“ oder „critical“. Ein User mit `MaxAge` sieht in Suche, Hubs und Bildern nichts über seiner Altersgrenze (E2E-Test).

## M3: Wiedergabe
- [ ] Direct Play (Range), Geräteprofil im Browser, Entscheidungs-Engine mit Begründung
- [ ] Remux und Transcode nach HLS-fMP4, Seek, Drosselung, Aufräumen, Limits server-weit und pro User über aktive Sessions (D30), `MaxRemoteBitrate`
- [ ] NVENC-Unterstützung + Software-Fallback (auch pro Session bei Encoder-Startfehler)
- [ ] Untertitel (WebVTT, Einbrennen), Spurwahl-Präferenzen
- [ ] Fortschritt, Weiterschauen, Nächste Folge, Wiedergabe-Historie (`PlayEvent.PlaybackSessionId` mit `ON DELETE SET NULL`, noch ohne `ImportSourceId`), Admin „Aktivität"
- [ ] Sessions: `ISessionLiveness` über `PlaybackSession` samt den Sicherheitstests der Session-Tokens (ARCHITECTURE §10), aktiv/ruhend und eine Session pro Device (D30), `EndReason` und `GET/DELETE /sessions/{id}` samt Client-Ablauf nach jedem Abspielfehler (D35), `PausedSince`, `decide` mit `sessionId` samt Prüfungen (D30), offene Sessions beim Start laden (D32), Timer `session-timeout` (D54)
- [ ] Player-Retry nach Netzabbruch (erst `GET /sessions/{id}`, dann gleiche URL, letzte Position, ARCHITECTURE §7)
- [ ] Spike: Durchsatz großer 4K-Dateien per Direct Play hinter Reverse Proxy, dazu N parallele 4K-Remux-Sessions (CPU, Lese- und Schreibrate auf `/transcode`, Größenlimit), Ergebnis in PLAYBACK (Annahme zu Remux, D30)
- [ ] Spike: Sieht der Player den HTTP-Status eines Medien-Requests (hls.js, AVPlayer, ExoPlayer)? Ergebnis je Player in PLAYBACK
- [ ] Spike: Progress im Pausenzustand je Plattform (Chrome/Firefox/Safari im versteckten Tab mit Timer-Drosselung, iOS/Android im Hintergrund), dazu je Plattform (Chrome Android, Safari iOS, Firefox), ob `<video>` ohne Secure Context den Bildschirm bei Wiedergabe wach hält (Annahme zu Screen Wake Lock, ARCHITECTURE §8), Ergebnis in PLAYBACK festhalten

**Ausstiegskriterien:** Direct Play, Remux und Transcode haben je einen grünen E2E-Test. Transcode-Start < 3 s mit NVENC auf der Referenz-Hardware.

**→ Ab hier ist der Server für den Alltag mit Filmen und Serien brauchbar.**

## M3.5: Umzug (Import der Wiedergabe-Historie, D19)
Kommt vor M4, weil die Lösch-Regeln die Historie ab dem ersten Tag brauchen.
- [ ] Vorab: Tabelle „Plex-Account-Typ → lesbare Felder“ gegen einen echten Server ermitteln und in [features/IMPORT.md](features/IMPORT.md) festhalten, dazu die Herkunft von Plex-`addedAt`. Endpunkte zuerst gegen die offizielle Spec prüfen (D34), `historyKey` eindeutig und stabil über Accounts (Fixture mit zwei Accounts). Außerdem: Zählen Plex-`viewCount` und die Einträge in `/status/sessions/history/all` dasselbe (nur Scrobbles oder auch Teil-Wiedergaben), und ist `viewCount` für geteilte Accounts lesbar (D31)? Dazu Fixtures je Plattform des Plex-Servers (Windows, Synology, macOS) für die Pfad-Normalisierung (IMPORT §Datenmodell). Abbildungstabelle Plex-`SeasonType` → `EpisodeOrdering` aus echten Antworten (D48, offizielle Doku nennt `tmdbAiring`, `tvdbAiring`, `tvdbDvd`, `tvdbAbsolute` nur als Beispiel). Zwei frische Plex-Server vergleichen: Vergeben beide dieselben `ratingKey`s für verschiedene Filme (Begründung der Instanz-Prüfung, D46)? Eine Serie mit abweichender Ordnung: Welche Nummern tragen Sonarr-Dateinamen und Plex-`tvdbAiring` (Standard `tvdb.aired` der Datei-Nummerierung, D48)? `machineIdentifier` (`GET /identity`) vor und nach einem Umzug des Plex-Servers und nach einem Restore der Plex-DB, `ratingKey`/`historyKey` gleich? Belegt `acceptNewInstance` (D46).
- [ ] Eingebauter Import (D11): Schnittstelle `IWatchHistorySource`, Quelle **Plex**, User-Zuordnung, Pfad-Mapping (`IPathMapper`), DryRun-Bericht (auch als CSV)
- [ ] Datenmodell `ImportSourceItem` + `ImportSourceItemKey` (Quell-Abbild und Match-Ergebnis je Quell-Item, D40), `ImportRecord`, `ImportAccountMap`, `ImportSourceLibrary`, `ImportRun` (D22), `PlayEvent.ImportSourceId`/`SourceItemKey` + Import-Index (D28), `ImportedPlayOffset` je `ImportRecord` (Quell-Item und User, D31, D40), lokaler Neuabgleich bei `ItemIdentityChanged` als Job `import-rematch` unter dem Lock der Quelle, nullbares `PlayEvent.ItemId` für geparkte Events mit CHECK-Constraint (D31), geparkte Events ungematchter Quell-Items und Hash-Reset beim Wechsel der `ItemId` (D47), Wechsel der Episodenordnung und von `FileNumbering` als Auslöser (D48), manuelle Zuordnung mit `MatchedBy`, Lösen per `DELETE` mit lokalem Neuabgleich (D49), Quelle archivieren statt löschen samt `?purge=true` (D44), Reaktivieren und Prüfung des `SourceInstanceKey` bei Test, Lauf, `PUT` und Reaktivieren (D46), FK-Liste mit `RESTRICT` auf `Item` (D53), Neuaufbau `PlayCount` als Admin-Job (`POST /jobs`, `kind=rebuild-playcounts`) und CLI (nur gestoppt), Migrationen für beide Provider
- [ ] Datenexport `GET /users/me/export` (`scope=history|full`) und `GET /users/{id}/export` im Format aus [features/IMPORT.md](features/IMPORT.md)
- [ ] Wiederholbar im Parallelbetrieb (D13): Zeitplan, `ParallelMode`, `MaxImportAgeHours`, `IHistorySync` (inkrementell + laufende Sessions), ein Lauf pro Quelle
- [ ] `AddedAt` aus dem Import übernehmen (ersetzt `MTime`/`Scan`, sonst nur älter, D19), `HistoryBaselineAt` nach den Regeln in IMPORT.md setzen

**Ausstiegskriterien:** Zweimal importieren = einmal importieren (Test). Import gegen aufgezeichnete Plex-Antworten mit < 2 % Ungematchten bei Pfadgleichheit. Neuabgleich nach einem Scan mit 1.000 geänderten Identitäten bei 5.000 ungematchten Quell-Items und 5 Accounts (25.000 Records) < 60 s auf der Referenz-Hardware, beide Provider (D40).

## M4: Automatische Löschung
- [ ] Regel-Engine + Vorschau + DryRun ([features/DELETION_RULES.md](features/DELETION_RULES.md)), Historien-Regeln erst nach `HistoryBaselineAt` scharf (D19), Scope `MediaVersion`
- [ ] Vor dem Löschen im Parallelbetrieb: inkrementeller Import + Sessions der Quelle prüfen (D21), User mit zugeordnetem Account zählen als aktiv (D27)
- [ ] Zählmenge pro Regel: automatisch oder feste User-Auswahl (D27), `ExcludeGuests`, Vorschau mit „wartet auf“, `POST /cleanup/rules/{id}/arm`
- [ ] Kandidaten-Lebenszyklus mit Schonfrist, ein Kandidat pro Item, Hub „Bald gelöscht", Behalten-Markierungen (Kontingent für Gäste)
- [ ] Aktionen: NotifyOnly, MoveToTrash (+ Papierkorb-UI, `TrashEntry`, Restore ohne Überschreiben, Job `trash-purge` nächtlich und je Eintrag unter `IJobLock` `trash`, D54), DeleteFiles, DeleteViaArr mit Abgleich auf Dateiebene (D20) als fortsetzbarer Zustandsautomat
- [ ] Prüfen und dokumentieren, ob Plex/Jellyfin und Sonarr/Radarr `.snugshelf-trash` ignorieren ([DEPLOYMENT.md](DEPLOYMENT.md) §Parallelbetrieb), und zu Beginn von M4, vor `RemoveEntryAfterDelete`, ob *arr-Import-Listen unmonitored Einträge in Ruhe lassen
- [ ] Lösch-Audit (`CleanupAuditEntry`), Limits mit angehaltenem Lauf (`PausedReason=Limits|Restore`, `approve`), Nachlauf eines Restores für Kandidaten (D52), Sicherheitsnetze inkl. Tests
- [ ] Regel-Vorlagen für typische Maintainerr-Szenarien (gesehen + X Tage, nie gesehen + X Tage, Speicher knapp)

**Ausstiegskriterien:** Alle Testfälle aus DELETION_RULES §Tests grün. Ein Testlauf gegen aufgezeichnete Sonarr-/Radarr-Antworten sendet nie `deleteFiles=true` an `/movie` oder `/series`.

**Bei der Umsetzung klären** (Re-Review 1752, ohne Text in den Feature-Docs):
- E-1: Archiv mit angehaltenem `Limits`-Lauf → der Nachlauf soll ihn auf `PausedReason=Restore` setzen statt einen zweiten anzulegen
- E-8: Unmonitor für `DeleteViaArr`-Kandidaten mit gelöschten Dateien schon vor der Freigabe des angehaltenen Laufs (`UnmonitorOnly`)
- S-5: Angehaltenen Lauf verwerfen, ohne freizugeben (oder: geänderte Regel beendet ihn)
- S-9: Lösch-Audit `KeepTransferred` mit Pseudonym in `Detail.subject`

## M5: App-Bereitschaft und Feinschliff
- [ ] Device-Code-Login, API-Keys (`/users/me/api-keys`, jeder Key legt ein eigenes Device mit `Platform=api-key` an, D30, gebunden an die `TokenGeneration`, D33), Geräte-Verwaltung (Admin und `/users/me/devices`, einzelnes Gerät widerrufen)
- [ ] Delta-Sync (`updatedSince`), ETags (mit Nummer des Bildfensters, `TokenGeneration` und HMAC-`kid`, D17), `POST /images/sign`, Breaking-Change-Erkennung gegen das letzte Release (z. B. `oasdiff`)
- [ ] Trickplay-Thumbnails, Collections
- [ ] Prometheus-Metriken
- [ ] Migrationswerkzeug `snugshelf db migrate --to postgres|sqlite`
- [ ] Veröffentlichung auf GHCR (D23): Multi-Arch, Kopie per Digest, trivy und SBOM je Plattform, cosign, Release-Notes

**Ausstiegskriterien:** Device-Code-Login E2E grün. `oasdiff` meldet gegen das letzte Release keinen Breaking Change. Ein signiertes Multi-Arch-Release auf GHCR ist mit `cosign verify` prüfbar und trägt eine SBOM-Attestation. Migrationstest SQLite → Postgres grün.

## Danach (eigene Planungsrunden)
- Apps: iOS/macOS (SwiftUI, AVPlayer), Android/Android TV (Kotlin, Media3/ExoPlayer). Alternativ eine gemeinsame Flutter-Codebasis (siehe Q7).
- Neue Bibliothekstypen in dieser Reihenfolge: Hörbücher (Funktionsumfang von audiobookshelf, inkl. Import) → Podcasts → Musik → Comics/Manga → E-Books.
- Weitere Import-Quellen: Jellyfin/Emby, Tautulli, Trakt, Datei (Format des Datenexports).
- Intro-Erkennung, Downloads/Offline, Chromecast/AirPlay, SyncPlay, Overseerr-Integration, OIDC, Mail-/Push-Benachrichtigungen.
