# CLAUDE.md: Snugshelf (selbst gehosteter Medienserver, Plex-Alternative)

Selbst gehosteter Medienserver mit WebUI. Ein Typ pro Bibliothek. Phase 1: Filme und Serien. App-fähig (API-first), Lösch-Regeln mit Ausnahmen, eingebauter Import der Wiedergabe-Historie, Build per GitLab-CI, Auslieferung als Docker-Image.

**Stand 2026-11-18: nur Planung, noch kein Code.** Repo angelegt (`main`, Remote `origin` = `https://gitlab.example.org/private/snugshelf.git`), `LICENSE.md` (AGPL-3.0) und `.gitignore` liegen. Noch keine `verify.js` und kein Solution-Gerüst, das gehört zu Meilenstein M0.

**Namen (D5):** Namespace `Snugshelf.*`, Image `snugshelf`, Env-Präfix `SNUGSHELF__`, CLI `snugshelf`, Papierkorb `.snugshelf-trash`, Port 8420. Kein „Plex" und kein „Echo" im Namen.

## Planungsdokumente (vor Arbeit dort lesen)

| Bereich | Datei |
|---|---|
| Stack, Module, API, WebUI, Sicherheit | `docs/ARCHITECTURE.md` |
| Datenmodell: Entities, Felder, Schlüssel, `PlayCount`, entfernte Items | `docs/features/DATA_MODEL.md` |
| Datenbank: Postgres/SQLite, Provider-Schicht, Migrationen | `docs/features/DATABASE.md` |
| Wiedergabe, Transcoding, Untertitel, Fortschritt | `docs/features/PLAYBACK.md` |
| Automatische Löschung, Ausnahmen, Sicherheitsnetze | `docs/features/DELETION_RULES.md` |
| Import der Wiedergabe-Historie (Plex zuerst) | `docs/features/IMPORT.md` |
| Dockerfile, GitLab-Pipeline, Betrieb | `docs/DEPLOYMENT.md` |
| Meilensteine M0 bis M5 (plus M3.5 „Umzug“ vor dem Löschen) | `docs/ROADMAP.md` |
| M0 in Schritten T0 bis T15 mit Fertig-Kriterien und M0-Sicherheitstests | `docs/M0_TASKS.md` |
| Reviews (Befunde, nicht der Plan selbst) | `docs/reviews/` |
| Entscheidungen D1 bis D58, offen nur Q7 (Apps) | `docs/OPEN_QUESTIONS.md` |

## Kernregeln des Projekts
- **Produkt, kein Homelab-Setup (D16):** Entscheidungen gelten für beliebige Betreiber. Die eigene Umgebung (unten) ist nur Machbarkeitsprüfung, nie Begründung.
- **API-first:** Die WebUI bekommt keine Sonder-Endpunkte. Was sie kann, muss auch eine native App über `/api/v1` können.
- **Bibliothekstypen über `ILibraryTypeHandler`, Import-Quellen über `IWatchHistorySource`.** Der Kern kennt keine typ- oder quellenspezifischen Begriffe.
- **Öffentlich betreibbar (D10):** Externe User greifen über einen Reverse Proxy oder ein VPN des Betreibers zu, einen Relay-Dienst gibt es nicht. Härtung (Rate-Limit, `Http:TrustedProxies`, Security-Header, Setup-Token D18) ist Teil von M0. Medien-URLs nur serverseitig signiert (`st`: Session-Token ohne festes Ablaufdatum für Streams, Zeitfenster für Bilder), kein Auth-Cookie, `/events` nur per Header (D17). Refresh mit 30-s-Reuse-Intervall (D29). Limits zählen nur aktive Sessions (D30), nach 401/429 entscheidet der Client über `GET /sessions/{id}` und `EndReason` (D35). Die WebUI läuft auch ohne Secure Context, z. B. unter `http://<LAN-IP>` (D36). Wer eine `TokenGeneration` erhöht (Server oder CLI), beendet die Sessions des Users, Herabstufen eines Admins erhöht sie (D41, D43). Jeder Request prüft `gen` und `Disabled` des Access-Tokens gegen einen Cache im Speicher, verworfen nach dem Commit, nie davor (D45). `db restore` sichert vorher den Stand (`pre-restore`, D55) und schreibt nur eine Restore-Marke in die DB (`InProgress` vor dem Einspielen, damit bricht der Start ab, `Ready` nach dem Abgleich), der erste Start danach widerruft standardmäßig alle Anmeldungen und hält die Löschläufe an (D52). Ein einzelnes Device wird über `did`, `iatms` und `Device.AccessRevokedAt` sofort ausgesperrt (D56). Reset- und Einladungscodes ≥ 128 Bit, Einlösen unter Policy `auth` (D42). CLI-Unterbefehle zweigen vor dem Host ab (D41) und brechen bei fremdem Schema-Stand ab, `db upgrade` migriert bei `AutoMigrate=false` (D50).
- **Dateizugriff nur über IDs**, nie über Pfade vom Client. Löschen nur unterhalb der Bibliotheksordner. Begriffe laut Glossar in `docs/ARCHITECTURE.md` §1.
- **DB:** Postgres ist Standard, SQLite optional. Raw SQL nur in `Data.Postgres` und `Data.Sqlite`, kein `if (isSqlite)` außerhalb. Jede Modelländerung braucht Migrationen für **beide** Provider (`tools/add-migration.sh`).
- Lösch-Regeln: neue Regeln starten im DryRun, vor dem Löschen wird erneut geprüft, Ausnahmen schlagen Regeln. Bei *arr-verwalteten Bibliotheken ist `DeleteViaArr` Standard (D12), es gibt nie einen stillen Rückfall auf direktes Löschen. *arr löscht nur auf Dateiebene nach Pfad- und Größenabgleich, nie `deleteFiles=true` auf `/movie` oder `/series` (D20). Historien-Regeln erst nach `HistoryBaselineAt` (D19). „Alle User“ = Zählmenge pro Regel, automatisch über `LastActivityAt` oder feste Auswahl, im ParallelMode zählen User mit zugeordnetem Account immer, Gesperrte nie, Gäste standardmäßig nicht, `Include` zählt immer, je Item nur User, die es sehen dürfen (D27).
- Import: nur lesend gegenüber der Quelle, wiederholbar (`ImportRecord`), überschreibt nie neuere Snugshelf-Daten. Historie = `PlayEvent` (D22), nie `PlaybackSession`. Ein PlayEvent entsteht beim Überschreiten der Gesehen-Schwelle, höchstens eins pro Session (D28). `PlayCount` ist ein Cache aus Events + `ImportedPlayOffset` (D31). Jede Identitätsänderung eines Items (`ItemIdentityChanged`, auch das erste Match eines neuen Items) gleicht lokal über das Quell-Abbild im `ImportSourceItem` neu ab (D40, Suche über `ImportSourceItemKey`, nie im JSON), auch gegen `Unmatched`/`Conflict`, außer Quell-Items mit `MatchedBy=Manual` (D49), als Job unter dem Lock der Quelle, und löscht nie Import-Events (D31). Harte Löschungen eines Items nur über `IItemPurger` und seine `IItemPurgeParticipant`s, nur mit `RemovedAt` (Anlass `ItemPurge`). `DELETE /libraries/{id}` läuft als Job `library-delete` über dieselben Teilnehmer (Anlass `LibraryDelete`), ohne `RemovedAt`-Pflicht und ohne Halt am Admin-Schutz (D53), im Job lehnt kein Teilnehmer ab. Nach einem gescheiterten Batch oder einem Restore stellt der Start ihn nicht neu ein, der Admin setzt per erneutem `DELETE` fort oder holt die Bibliothek per `cancel-delete` zurück. Löschen eines Users folgt der Tabelle in ARCHITECTURE §7 (D37), der Admin-Schutz (`KeepMark.Locked`) bleibt dabei wirksam. „Sperren“ heißt nur das Sperren eines Users. Der letzte aktive Admin lässt sich nicht sperren, löschen oder herabstufen (Prüfung serialisiert), Notzugang per CLI `admin reset-password` (D38). Eine Import-Quelle wird beim Entfernen nur archiviert, `purge` behält gematchte Events (D44). Wieder eingeschaltet wird sie über Reaktivieren, nie über Neuanlegen (`SourceInstanceKey`, über alle Quellen eindeutig und bei Test, Lauf, `PUT` und Reaktivieren geprüft, D46).
- **Jobs und Timer (D54, D57):** Was Dateien löscht oder lange läuft, ist ein `Job` und antwortet mit `202 { jobId }`, Timer nur für Kurzes und Wiederholbares. Nächtliche Jobs laufen als Kette ab `Jobs:NightlyCron`, Aufbewahrungsfristen nur in `housekeeping`. `Queued` übersteht einen Neustart, ein angehaltener Lösch-Lauf steht in `WaitingForApproval` und wird nie automatisch aufgenommen. Startreihenfolge: Nachlauf eines Restores vor Sessions, `EXECUTING`, Scheduler und Port (ARCHITECTURE §9). `Job` trägt Ziel und `Parameters`, `housekeeping` und der Nachlauf liegen im Host `Snugshelf.Server` (die Kernregel gilt für `Core` und `Data`).
- Genau eine Server-Instanz pro DB (D26). Postgres 18/19 (D25). Image läuft als fester `USER 1000:1000` (D24).
- API-Behauptungen über Fremdsysteme (Sonarr/Radarr, Plex) vor dem Übernehmen gegen die Quelle prüfen: *arr über `src/*.Api.V3/openapi.json` im jeweiligen GitHub-Repo, Plex zuerst über die offizielle OpenAPI-Doku `developer.plex.tv/pms` (seit 15.09.2025, unvollständig), für dort fehlende Endpunkte über die Community-Spec `LukeHagar/plex-api-spec` (D34).

## <redacted> (nur Machbarkeitsprüfung, aus `<redacted>-cluster`)
- `/config`, das Postgres-Datenverzeichnis und `/transcode` gehören auf **<redacted>** (schnelle NVMe). <redacted> hat fsync ~0,5 s.
- `/transcode` nie als emptyDir (Plex wurde dadurch evicted).
- Medien liegen auf mehreren Platten (<redacted> … g), deshalb braucht eine Bibliothek mehrere Ordner.
- GPU: RTX 3060 auf worker-sensitive (NVENC). Registry-Push geht an Cloudflare vorbei (100-MB-Limit). Video-Streaming über den Cloudflare-Proxy ist nur mit Stream/R2 oder im Enterprise-Plan erlaubt, also auch nicht in Pro/Business (Quellen in `docs/DEPLOYMENT.md`).
- Bestehend: Sonarr/Radarr (+4K), Overseerr, Maintainerr (wird durch die Lösch-Regeln abgelöst), Tautulli, plexautolanguages (wird durch die Spurwahl-Präferenzen abgelöst), Plex (Parallelbetrieb bis zur Ablösung, D13).
