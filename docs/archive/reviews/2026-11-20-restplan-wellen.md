# Plan Review — 2026-11-20 (Restplan M1 Rest bis M5 in Wellen)

**Reviewed documents:**
- `docs/ROADMAP.md` (ungecommittet: Abschnitt „Paralleles Arbeiten (Wellen)“, Absätze „Wellen“ je Meilenstein, Checkbox „Vorbereitung paralleles Arbeiten (Welle 2.0)“)
- `CLAUDE.md` (Verweiszeile Z. 51, Kernregeln)
- Bezug: `docs/ARCHITECTURE.md` §3, §5, §7, §8, §9, §10, §11, §12; `docs/features/DATA_MODEL.md`; `docs/features/IMPORT.md` (Matching, Neuabgleich); `docs/features/DELETION_RULES.md` (Grundsätze, Lebenszyklus); `docs/OPEN_QUESTIONS.md` D56 bis D62; `.claude/plans/m1-metadata.md`; `docs/reviews/2026-11-20-m1-welle1-plans.md`; Session-Logs `2026-11-20_welle-vier-plaene-parallel-per.md`, `2026-11-20_welle-nacheinander-auf-main-mergen.md`; Modul-`CLAUDE.md` von `Snugshelf.Metadata`, `Snugshelf.Scanning`, `Server/Backup`
- Code: `Core/Jobs/JobContracts.cs`, `Core/Data/JobLockKeys.cs`, `Core/Events/IClientEvent.cs`, `Core/Events/DomainEvents.cs`, `Core/Security/ISecurityAudit.cs`, `Core/Entities/{Item,User,Library}.cs`, `Core/Paths/PathMapping.cs`, `Core/Configuration/SnugshelfSettings.cs`, `Data/IDatabaseProvider.cs`, `Server/SnugshelfHost.cs`, `Server/Events/{EventVisibility,EventSubscriber}.cs`, `Server/Startup/StartupSequence.cs`, `Server/Backup/RestoreFollowUp.cs`, `Server/Api/ItemEndpoints.cs`, `Metadata/Items/ItemService.cs` (`ItemPatch`), `Metadata/Images/ImageService.cs`, `Scanning/AddedAtRules.cs`, `tests/Snugshelf.ArchitectureTests/Layering.cs`, `web/src/router.tsx`, `web/src/i18n/locales/en.json`, `web/playwright.config.ts`, `.claude/verify.js`

**Reviewer:** plan-reviewer agent (opus)
**Scope note:** gezielte Prüfung des Wellen-Zuschnitts auf Parallelisierbarkeit, fehlende Welle-0-Verträge, Roadmap-Abdeckung, Engpass-Tabelle und Widersprüche (Prüffragen 1 bis 5 des Auftrags).

Schweregrade: **Hoch** = vor der Welle 0 des betroffenen Meilensteins klären (sonst Fremdänderung, Doppelbau oder Widerspruch zu einer Entscheidung), **Mittel** = vor dem Anlegen der Pläne der Welle klären, **Niedrig** = Nachtrag/Klarstellung.

## Summary

- **Verdict:** ready-with-reservations für M1 Welle 2.0 (nach H-1 und H-2), not-ready für die Wellen-Vorschläge M2 bis M4 (H-3 bis H-6 verlangen zusätzliche Verträge in deren Welle 0, die der Text heute nicht nennt)
- **Hoch:** 6 · **Mittel:** 13 · **Niedrig:** 10
- **Top 3:**
  - H-1: `IHousekeepingStep`/`IRestoreFollowUpStep` kehren D57 (ausdrücklich „ohne `IRetentionParticipant`/`IRestoreParticipant`“) und die Kernregel in CLAUDE.md um, ohne Entscheidung, und die neue Doku-Regel verschiebt D-Nummern in den Nachzug.
  - H-2: Der Vertrag `VisibleItemsFor` reicht nicht: Ein „scharfer“ Architekturtest wird sofort rot, der Cache muss für `Cleanup` und SSE erreichbar sein, und `IEventVisibility.CanSee` ist synchron mit nur `(UserId, IsAdmin)`.
  - H-3: In M3 bauen `m3-sessions`, `m3-direct` und `m3-transcode` an derselben `decide`-Route und an den Limits (D30), und D41 (Sessions beenden bei jeder Generation) verlangt Änderungen in `AuthRevocation` (M0-Code), die keine Welle 0 nennt.

## Hoch

### H-1: Erweiterungspunkte für `housekeeping` und Restore-Nachlauf widersprechen D57 und der Kernregel [Hoch]
- **Fundstelle:** ROADMAP Engpass-Tabelle Zeile „`Server/Startup/StartupSequence.cs`, `Backup/RestoreFollowUp`, `housekeeping` … über Erweiterungspunkte (`IHousekeepingStep`, `IRestoreFollowUpStep` …), Pläne registrieren nur“ und Checkbox Welle 2.0; dagegen OPEN_QUESTIONS D57 (Z. 71): „`housekeeping` liegt im Host `Snugshelf.Server` … (abweichend vom Reviewer ohne `IRetentionParticipant`/`IRestoreParticipant`)“; ARCHITECTURE §3 Z. 95: „ein neues Fachmodul trägt seinen Teil dort nach (D57)“; CLAUDE.md Kernregel „`housekeeping` und der Nachlauf liegen im Host `Snugshelf.Server`“; `Server/Backup/CLAUDE.md`: „Neue Pflicht des Nachlaufs … in `RestoreFollowUp.RunAsync` vor `DeleteMarkerAsync`“.
- **Befund:** Der Zuschnitt ist fachlich sinnvoll (sonst ändern `m3-sessions`, `m4-candidates` und jeder Plan mit Aufbewahrung dieselbe Methode im Host), aber er kehrt eine dokumentierte Entscheidung um. Dazu verlangt die neue Regel „Doku“: „neue Entscheidungen (D-Nummern) vergibt der Nachzug“. Für eine Welle-0-Entscheidung, auf der die Pläne aufbauen, ist das zu spät. Offen ist außerdem, wo die Interfaces liegen: Module dürfen `Server` nicht referenzieren (`Layering.cs`), ein Nachlauf-Schritt muss im Kontext und in der Transaktion von `RestoreFollowUp` arbeiten (Seiteneffekte im Speicher erst nach dem Commit, wie `AllUsersChange.Committed()`).
- **Vorschlag:** Vor Welle 2.0 eine neue Entscheidung D63 anlegen: „`IHousekeepingStep` und `IRestoreFollowUpStep` liegen in `Snugshelf.Data` (wie `IUserDeletionStep`, D61): `RunAsync(SnugshelfDbContext db, …)` im Kontext des Aufrufers, Rückgabe eines `IAfterCommit` für Seiteneffekte im Speicher. Der Host behält Reihenfolge, Transaktion und Audit. Ersetzt den Satz ‚ohne `IRetentionParticipant`/`IRestoreParticipant`‘ in D57.“ ARCHITECTURE §3 Z. 95, DATA_MODEL `housekeeping` und die CLAUDE.md-Kernregel in derselben Änderung nachziehen. In der Regel „Doku“ ergänzen: „Entscheidungen, die eine Welle 0 braucht, vergibt die Welle 0 selbst.“

### H-2: Vertrag `VisibleItemsFor` ist für die späteren Nutzer unvollständig [Hoch]
- **Fundstelle:** ROADMAP M1 Welle 2.0: „Vertrag `VisibleItemsFor(user)` (Signatur in `Data/Items`, Architekturtest aus §10 scharf, bis zur Umsetzung nur Bibliothekszugriff)“; M2 Welle 0: „Client-Events ‚Item geändert/hinzugefügt‘ mit Sichtbarkeit über `VisibleItemsFor`“; `Server/Events/EventVisibility.cs` (`bool CanSee(EventSubscriber, IClientEvent)`, `EventSubscriber(Guid UserId, bool IsAdmin)`); `Metadata/Images/ImageService.cs` Z. 64 (`VisibleImagesQuery` im Metadaten-Modul); ARCHITECTURE §7 Z. 186 (Cache je User, verworfen bei Zugriffs-, `MaxAge`-, `EffectiveAgeRating`- und `RemovedAt`-Änderungen), §11 Z. 359 (gilt für Suche, Hubs, „Bald gelöscht“, Bilder, Behalten-Markierungen, SSE).
- **Befund:**
  1. „Architekturtest scharf“ heißt nach §10 „jede Item-Abfrage läuft über `VisibleItemsFor`“. Heute lesen `LibraryScanner`, `MetadataRefreshJob`, `ItemPurger`, `LibraryService` und die Admin-Sicht in `ItemService` Items direkt, und das zu Recht (Jobs sehen alles). Ein scharfer Test ohne festgelegte Ausnahmen ist sofort rot, oder jeder Plan erfindet seine eigene Ausnahme.
  2. Der Cache gehört laut §7 zu `/images`, `m1-age` baut ihn also wahrscheinlich in `Snugshelf.Metadata` neben `ImageService`. `Cleanup` („Bald gelöscht“, Kandidaten-Events, M4) kann `Metadata` nach `Layering.cs` nicht referenzieren.
  3. Item- und Kandidaten-Events (M2, M4) brauchen je Empfänger eine Sichtbarkeitsprüfung. `CanSee` ist synchron und kennt nur `UserId`/`IsAdmin`. Ohne Cache im Speicher hieße das eine DB-Abfrage je Event und Stream, synchron.
- **Vorschlag:** Welle 2.0 legt den ganzen Vertrag fest, nicht nur die Signatur: (a) `IQueryable<Item> VisibleItemsFor(this IQueryable<Item>, ItemViewer viewer)` in `Data/Items`, `ItemViewer` = (UserId, IsAdmin, LibraryIds, MaxAge, UnratedPolicy). (b) `IItemVisibilityCache` (Core-Interface, Implementierung in `Data/Items`) mit `bool CanSee(Guid userId, Guid itemId)` aus dem Speicher und `Invalidate…`-Methoden, die `LibraryAccessService`, `UserAdminService`, Match und Scan nach dem Commit rufen. (c) `EventVisibility` nimmt diesen Cache per DI, ein Item-Event trägt `LibraryId`, `ItemId`, `EffectiveAgeRating`. (d) Architekturtest mit einer festen Liste erlaubter Direktleser (Namespaces `*.Jobs`, `Data.Items.ItemPurger`, `Scanning`, `Metadata.Refresh`, Admin-Endpunkte über `ItemViewer.Admin`), die Liste steht im Test und in DATA_MODEL „Altersfreigabe“.

### H-3: M3 Welle 1 baut `decide`, Limits und das Beenden von Sessions an mehreren Stellen [Hoch]
- **Fundstelle:** ROADMAP M3 Welle 1: `m3-sessions` („Register, Limits D30, `EndReason` …“), `m3-direct` („Entscheidungs-Engine, Direct Play …“), `m3-transcode` („… `MaxRemoteBitrate`“); Checkbox „Remux und Transcode …, Limits server-weit und pro User über aktive Sessions (D30)“ und Checkbox „Sessions: … `decide` mit `sessionId` samt Prüfungen (D30)“; ARCHITECTURE §7 Z. 188 („Wer eine Generation erhöht (Server oder CLI), beendet in derselben Transaktion die Sessions des Users“), §9 Z. 320 (`keys rotate --now` schließt Sessions), §10 („Spurwechsel Direct Play → Transcode bei vollem `MaxTranscodes` → 429“).
- **Befund:**
  1. `POST /playback/decide` (Datei `PlaybackEndpoints` aus Welle 0) ist Entscheidung (m3-direct), Session-Anlage und -Ersatz mit 409/429 (m3-sessions) und Transcode-URL (m3-transcode) zugleich. Drei Pläne brauchen dieselbe Methode, genau der Fall der Regel „Brauchen zwei Pläne eine Änderung derselben Methode, fehlt ein Vertrag“.
  2. Die Limits stehen in `m3-sessions` und in der Transcode-Checkbox. `MaxTranscodes` hängt vom Modus ab, den `m3-direct` entscheidet. Das gibt einen Doppelbau oder eine stille Lücke.
  3. D41 verlangt das Schließen der Sessions in `AuthRevocation` (Sperre, `logout-all`, Herabstufen, Reuse-Erkennung, `RaiseAllGenerationsAsync`/`…InDatabaseAsync` für das CLI), in `UserAdminService` (Löschen) und im Restore-Nachlauf. Das ist M0-Code in `Server/Auth`. Die M3-Welle-0 nennt nur den Nachlauf als Erweiterungspunkt, der Rest landet beim Plan `m3-sessions` als Verhaltensänderung an Welle-0-Code (verboten nach der Regel „Welle-0-Code nur ergänzen“).
- **Vorschlag:** M3 Welle 0 ergänzen: „`decide` als Ablauf in `Streaming/Playback/DecideFlow` mit drei Verträgen: `IPlaybackDecider` (m3-direct), `ISessionRegistry.StartOrReplaceAsync(…, mode)` mit Limitprüfung (m3-sessions, einzige Stelle für 409/429 und D30-Limits), `IStreamUrlFactory` je Modus (Direct: m3-direct, HLS: m3-transcode). Die Route gehört `m3-sessions`.“ Dazu: „Erweiterungspunkt `IGenerationRaisedStep` (Data, im Kontext der Transaktion von `AuthRevocation`) samt Aufruf an allen Stellen, die heute eine Generation erhöhen oder ein Device widerrufen, Umsetzung Sessions schließen in `m3-sessions`.“ Die Limits aus der Transcode-Checkbox in die Sessions-Checkbox verschieben.

### H-4: M2 Welle 1 teilt Detailseiten, Item-API und Startseite, ohne Andockstellen [Hoch]
- **Fundstelle:** ROADMAP M2 Welle 0 („Bereiche `browse`, `search`, `item`“) und Welle 1 (`m2-browse` „Detailseiten Film/Serie/Staffel“, `m2-state` „Gesehen/Ungesehen, Favoriten, Bewertung“, `m2-metadata-editor` „Admin-Editor auf `PATCH /items/{id}`“); `Server/Api/ItemEndpoints.cs` Z. 26 bis 29 (Gruppe `/items` komplett `AdminPolicy`); `Metadata/Items/ItemService.cs` Z. 89 („User-Sicht mit `VisibleItemsFor` folgt in Welle 2“); `ItemPatch` (Z. 64 bis 77, keine externen IDs); M3 `m3-progress` („Hubs in `/home`“), M4 `m4-candidates` („Hub ‚Bald gelöscht‘“), `m4-web` („Behalten-Schalter auf den Detailseiten“), ARCHITECTURE §8 Z. 233 (Detail Film: Versionsauswahl, Spurwahl, ▶/Fortsetzen, Behalten, Lösch-Hinweis).
- **Befund:**
  1. Drei Pläne derselben Welle schreiben in den WebUI-Bereich `item` (Seite und Locale-Datei): Detailseite (browse), Status-Knöpfe darauf (state), Editor darauf (metadata-editor).
  2. Die User-Sicht von `/items` (Raster, Detail) verlangt eine Änderung der Gruppe in `ItemEndpoints.cs` und in `ItemService` (Metadaten-Modul). Wer das tut, sagt weder M1 Welle 2.1 (`m1-age` nennt nur `VisibleItemsFor` und `/images`) noch M2. Der Editor braucht dieselbe Datei, falls er externe IDs bearbeiten soll (die Checkbox verlangt „sendet `ItemIdentityChanged`“, `ItemPatch` kennt keine IDs, heute meldet nur der Fix-Match).
  3. `/home` bekommt Hubs aus M3 und M4, die Detailseite Teile aus M3 (▶, Spuren) und M4 (Behalten, Lösch-Hinweis). Die M2-Welle 0 legt dafür keinen Erweiterungspunkt an, spätere Pläne ändern dann `HomeEndpoints` und die Detailseite von M2.
- **Vorschlag:** M2 Welle 0 ergänzen: „`/items` für User: Gruppe in `ItemEndpoints` auf `RequireAuthorization()` mit `ItemViewer` (H-2), Admin-Felder nur für Admins; `IHomeHub` (Core, `Key`, `Order`, `GetAsync(viewer, …)`) mit Registrierung je Modul, `HomeEndpoints` sammelt nur; Detailseite mit Slots (`web/src/item/slots.ts`: `actions`, `panels`), Status-Knöpfe und Editor als eigene Komponenten in eigenen Dateien; Bereiche `item` (browse), `item-state` (state), `item-edit` (editor) mit je eigener Locale-Datei.“ Entscheiden, ob der Editor externe IDs bearbeitet; sonst in der M2-Checkbox „sendet `ItemIdentityChanged`“ streichen (der Fix-Match deckt es ab).

### H-5: M4 braucht Änderungen am Scanner, die keine Welle 0 nennt [Hoch]
- **Fundstelle:** ARCHITECTURE §5 Z. 114 („Dateien, die die Lösch-Regeln selbst gelöscht haben (`FilesDeleted`), überspringen die Frist. Fehlen sie beim Teil-Scan, gelten sie sofort als entfernt … zählen nicht in diese Quote“), §3 Z. 95 (Event `FilesDeleted`); `Core/Events/DomainEvents.cs` (nur `ItemIdentityChanged`, `ItemsScanned`); `ScanJobParameters.Merge` (`JobContracts.cs` Z. 145 bis 154: ein Voll-Scan gewinnt „samt Auslöser“, ein Teil-Scan behält den Auslöser des wartenden); ROADMAP M4 Welle 0/1 (`m4-actions` „Teil-Scan nach dem Löschen“, `m4-arr-delete` ebenso über `DeleteViaArr`).
- **Befund:** Ohne Kenntnis der gelöschten Dateien bricht der nächste Scan nach einem großen Löschlauf (über 10 % und über 50 Dateien) mit `scan.mass_loss` ab, und die Frist von 7 Tagen gilt auch für absichtlich gelöschte Dateien. Der Scanner (`Snugshelf.Scanning`, Besitzer `m1-scan`) muss das lernen, aber M4 nennt dafür weder ein Domain-Event noch einen Plan, der `Scanning/` in `touches` hat. `m4-actions` und `m4-arr-delete` würden es beide brauchen. Außerdem verliert `Merge` den Auslöser `cleanup`, sobald der Teil-Scan in einen wartenden Scan aufgeht. Ein Merkmal am Auslöser würde also nicht reichen.
- **Vorschlag:** M4 Welle 0 ergänzen: „Domain-Event `FilesDeleted(LibraryId, IReadOnlyList<Guid> MediaFileIds)` nach dem Commit; `ScanJobParameters` um `DeletedFileIds` erweitern, `Merge` vereinigt sie auch bei einem Voll-Scan; Scanner: diese Dateien sofort entfernt, ohne Frist, nicht in der Massenverlust-Quote, Test je Provider. Gehört in Welle 0, weil beide Aktions-Pläne es nutzen.“ Zeile in DATA_MODEL „Job“ (Teil-Scan-Parameter).

### H-6: M3.5 Welle 1 baut gemeinsame Fachlogik dreifach oder erreicht sie nicht [Hoch]
- **Fundstelle:** ROADMAP M3.5 Welle 0 („Matching-Kern“) und Welle 1 (`m35-merge` „`ImportedPlayOffset`, `AddedAt`, `HistoryBaselineAt` …“, `m35-sources` „`rebuild-playcounts` samt CLI, `import-purge`“, `m35-plex` „`SourceInstanceKey`“); DATA_MODEL Z. 159 („`import-purge` … baut `PlayCount` neu auf“), Z. 197 (`PlayCount` = Events + Offsets); D46 (Prüfung des `SourceInstanceKey` „bei Test, Lauf, `PUT` und Reaktivieren“); `Scanning/AddedAtRules.cs` (Namespace `Snugshelf.Scanning`); `Layering.cs` (Fachmodule kennen einander nicht).
- **Befund:**
  1. Den Neuaufbau von `PlayCount` mit Offsets brauchen `m35-merge` (nach jedem Lauf), `m35-sources` (`rebuild-playcounts`, `import-purge`) und `m35-rematch`. M2 baut vorher nur Events ohne Offsets. Welle 0 nennt nur den Matching-Kern.
  2. `AddedAt` aus dem Import folgt der Rangfolge aus D19, die heute in `Snugshelf.Scanning.AddedAtRules` steckt. `Snugshelf.Import` darf `Scanning` nicht referenzieren, der Plan müsste die Regel kopieren.
  3. Die Prüfung des `SourceInstanceKey` steht bei Test, `PUT` und Reaktivieren (`m35-sources`), beim Lauf (`m35-merge`) und beim Lesen von der Quelle (`m35-plex`).
- **Vorschlag:** M3.5 Welle 0 ergänzen: „`IPlayCountRebuilder.RebuildAsync(db, userIds?, itemIds)` (Data, Events + `ImportedPlayOffset`, ersetzt die M2-Fassung), `AddedAtRules` nach `Snugshelf.Core/Items` verschieben (Tests ziehen mit), `ISourceInstanceGuard.CheckAsync(source, reported, acceptNewInstance)` (Import, einmal umgesetzt in Welle 0, weil drei Pläne es rufen).“

## Mittel

### M-1: Aufbewahrung und Löschschritte wachsen über Meilensteine, keine spätere Welle 0 nennt sie [Mittel]
- **Fundstelle:** ROADMAP M1 Welle 2.1 `m1-nightly` („`housekeeping` mit allen Fristen“); DATA_MODEL Z. 160 (Fristen für `PlaybackSession` M3, `CleanupAuditEntry`/`CleanupRun`/`TrashEntry`/`CleanupCandidate`/`KeepMark` M4, `DeviceCode` M5, `MediaVersion`-Grabsteine „auf die keine Session und kein Kandidat mehr zeigt“, `Device` „ohne `ApiKey` … auf die keine Session mehr zeigt“); ARCHITECTURE §7 Z. 192 (Anonymisieren: `PlayEvent.SourceKey` → `{SourceKey}#{Pseudonym}`, geparkte Import-Events löschen); M3/M4/M5 Welle 0 (nennen nur Löschschritte und Purge-Teilnehmer).
- **Befund:** „Alle Fristen“ geht in M1 nicht, ein Teil der Tabellen entsteht erst in M3 bis M5. Die Schritte für `Device` und `MediaVersion` aus M1 müssen in M3 (Sessions, `PlaybackSession.DeviceId` `RESTRICT`) und M5 (`ApiKey`) ihre Bedingung ändern, sonst scheitert `housekeeping` an einem FK. Ebenso ändert M3.5 den M2-Löschschritt für `PlayEvent`. Keine dieser Welle-0-Listen sagt das. Außerdem stellt die nächtliche Kette in M1 `trash-purge` und `cleanup-import-orphans` ein, für die es bis M3.5/M4 keinen Handler gibt (jede Nacht `Failed` mit `jobs.no_handler`).
- **Vorschlag:** In „Ablauf je Meilenstein“ Schritt 1 ergänzen: „… dazu je neuer Tabelle mit Frist ein `IHousekeepingStep` und die Anpassung bestehender Schritte, deren Bedingung von der Tabelle abhängt (z. B. `Device`, `MediaVersion`, Löschschritt `PlayEvent`)“. `m1-nightly`: „Fristen der Tabellen aus M0 und M1; Kettenglieder ohne registrierten Handler überspringt die Kette ohne Job-Zeile.“

### M-2: Checkboxen, die mehrere Pläne teilen, und wer sie abhakt [Mittel]
- **Fundstelle:** Regel „Roadmap-Häkchen setzt der Plan auf seinem Branch“; `plan-cli.js new … --roadmap` (eine Zeile je Plan).
- **Befund:** Geteilt sind mindestens: M1 „Job-System + Admin-Seite ‚Aufgaben‘ …“ (`m1-web-admin` + `m1-nightly`); M2 „Gesehen/Ungesehen …, Metadaten-Editor …, Einstellungen Altersfreigabe“ (`m2-state` + `m2-metadata-editor`); M3 „Remux und Transcode …, Limits“ (`m3-transcode` + `m3-sessions`), „Untertitel (WebVTT, Einbrennen), Spurwahl“ (`m3-direct` + `m3-transcode`), „Fortschritt …, Admin ‚Aktivität‘“ (`m3-progress` + `m3-player-web`); M3.5 „Eingebauter Import …“ (`m35-plex`, `m35-merge`, `m35-sources`, `m35-web`), „Datenmodell …“ (Welle 0 plus Verhalten aus `m35-sources` und `m35-rematch`); M4 „Aktionen …“ (`m4-actions`, `m4-arr-delete`, Papierkorb-UI `m4-web`), „Lösch-Audit, Limits …“ (`m4-candidates`, `m4-actions`). Wer zuerst abhakt, meldet im Portal Fortschritt für unfertige Teile.
- **Vorschlag:** Regel ergänzen: „Eine Checkbox, die mehrere Pläne teilen, hakt der Nachzug ab, die Pläne nennen sie mit `--roadmap` nur zur Erinnerung. Besser: geteilte Checkboxen vor dem Anlegen der Pläne in eine Zeile je Plan aufteilen (gleicher Inhalt, kein Text streichen).“

### M-3: Pflege des Suchindex ist keinem Plan zugeordnet [Mittel]
- **Fundstelle:** ROADMAP M2 Welle 0 („Such-Index je Provider (Migration mit Raw SQL …)“, „`ISearchIndex` (Core)“), Welle 1 `m2-search`; DATA_MODEL Z. 87 („Der Kern löscht … den Suchindex-Eintrag“); `Data/IDatabaseProvider.cs` (kein Zugang zu einer Provider-Implementierung außer über den Provider).
- **Befund:** Titel ändern Scan (`Snugshelf.Scanning`), Refresh, Fix-Match und Editor (`Snugshelf.Metadata`), das Löschen macht `Data/Items/ItemPurger`. Pflegt `m2-search` den Index per Aufruf, ändert der Plan drei fremde Module. Die Implementierung liegt in den Provider-Projekten, die nur der Server kennt.
- **Vorschlag:** In M2 Welle 0 festlegen: „Der Index wird per Trigger in der Migration gepflegt (Postgres: `tsvector`-Spalte mit Generated Column bzw. Trigger, SQLite: FTS5 mit `content=`-Tabelle und Triggern), kein Aufruf aus den Modulen; `ISearchIndex` nur lesend, Zugang über `IDatabaseProvider.CreateSearchIndex()`.“ Test „Titel ändert sich per Refresh → Suche findet neuen Titel“ je Provider in Welle 0.

### M-4: Felder für Limits und Präferenzen fehlen im Schema der M3/M4-Welle 0, für die Limits gibt es keine API [Mittel]
- **Fundstelle:** `Core/Entities/User.cs` (kein `MaxStreams`, `MaxTranscodes`, `MaxRemoteBitrate`, `PlaybackPrefs`, `MaxKeepMarks`); DATA_MODEL Z. 33 („die Limits, MaxKeepMarks und PlaybackPrefs kommen mit ihren Meilensteinen (M1, M3, M4)“); ROADMAP M3 Welle 0 („Schema `PlaybackSession`, FK …, `UserShowPrefs`“), M4 Welle 0 (Tabellenliste ohne `User.MaxKeepMarks`); ARCHITECTURE §7 (`PATCH /users/{id}` nur Rolle; `GET/PUT /users/me` mit Spurwahl-Präferenzen).
- **Befund:** Ohne die Spalten in Welle 0 braucht `m3-sessions` (Limits) und `m3-direct` (Spurwahl) je eine Migration, und es darf nur ein Plan migrieren. Wo ein Admin die Limits setzt (API und UI), steht in keinem Plan.
- **Vorschlag:** M3 Welle 0: „`User.MaxStreams`, `MaxTranscodes`, `MaxRemoteBitrate`, `PlaybackPrefs`, `PATCH /users/{id}` um die Limits erweitern (Prüfung nach D39), `PUT /users/me` um `PlaybackPrefs`“; Admin-UI für Limits als Zeile in `m3-player-web` oder im Nachzug. M4 Welle 0: „`User.MaxKeepMarks`, `PATCH /users/{id}` um `maxKeepMarks`“.

### M-5: M1 Welle 2.1: offene TMDB-Frage, versteckte Abhängigkeit und überlappende `touches` [Mittel]
- **Fundstelle:** ROADMAP M1 „Offen: TMDB-Key per WebUI in der DB …“; `m1-web-admin` („Admin-Seiten Bibliotheken …“); `m1-age` („… beim Wechsel von `RatingCountry` neu“); en.json `library.rating_country_invalid` („ISO 3166-1 two-letter country code“); DATA_MODEL Z. 19 („verwaiste Stammzeilen räumt `housekeeping` (Welle 2)“); Metadata `CLAUDE.md` (Genre/Tag/Person/Collection im Modul).
- **Befund:** (a) Landet der TMDB-Key in `m1-web-admin`, braucht der Plan eine Tabelle (Migration) und eine Änderung im Metadaten-Modul (`TmdbClient` liest heute nur `Metadata:TmdbApiKey`). Braucht `m1-age` ebenfalls eine Migration (z. B. Index für `EffectiveAgeRating`), sind es zwei. (b) Die Bibliotheks-Seite braucht eine Liste der Länder, für die `m1-age` eine Tabelle `ContentRating → AgeRating` mitbringt, die API dafür entsteht erst dort. (c) `m1-age` (Match setzt `AgeRating`, `ImageService`, `ItemService.PatchAsync` mit `ContentRating`) und `m1-nightly` (Aufräumen verwaister Genre/Tag/Person/Collection) arbeiten beide in `src/Snugshelf.Metadata/`. Steht dort der ganze Ordner in `touches`, lehnt `claim` den zweiten Plan ab.
- **Vorschlag:** Die TMDB-Frage vor Welle 2.0 entscheiden (Vorschlag: M2 mit der Ersteinrichtung, ARCHITECTURE §8, dann ohne Migration in M1). In Welle 2.0 `GET /libraries/rating-countries` als Endpunkt-Stub mit DTO anlegen (Umsetzung `m1-age`). `touches` in Welle 2.1 dateigenau für `src/Snugshelf.Metadata/` (`m1-nightly`: nur `Metadata/Housekeeping/`).

### M-6: M3: Player in Welle 1 ohne Sessions und Fortschritt, Einbrennen und Aktivitäts-API ohne Besitzer [Mittel]
- **Fundstelle:** ROADMAP M3 Welle 1 `m3-player-web` („Player mit hls.js, Retry nach D35, Spurwechsel, Admin ‚Aktivität‘“), Welle 2 `m3-progress`; Checkbox „Untertitel (WebVTT, Einbrennen)“; §7 Admin `/activity`.
- **Befund:** Der Retry nach D35 setzt „an der letzten Position“ fort und fragt `GET /sessions/{id}` ab (m3-sessions), Weiterschauen und Progress-Meldungen kommen erst mit `m3-progress`. Der Player ist in Welle 1 nur gegen Mocks testbar, die E2E aus dem Nachzug finden die Lücken spät. Einbrennen von Untertiteln (nur per Transcode) steht in keinem Plan, ebenso die Server-Seite von `/activity` (`IActiveSessions`).
- **Vorschlag:** `m3-player-web` in Welle 2 mit `depends_on: [m3-sessions, m3-direct]`, Progress-Aufruf über den Vertrag aus Welle 0. `m3-transcode`: „Einbrennen von Bild- und erzwungenen Untertiteln“. `m3-sessions`: „`GET /activity` über `IActiveSessions`“.

### M-7: Offene Punkte aus M1 Welle 1 und M1/M2 ohne Plan [Mittel]
- **Fundstelle:** Metadata `CLAUDE.md` „Offen: Reaktivierung über externe ID … ist nicht umgesetzt“ (Review Welle 1 GAP-8, DATA_MODEL Z. 204); ROADMAP M1 A-1 („Die 1 Mio. `PlayEvent`s folgen mit M2“); ARCHITECTURE §7 `POST /libraries/{id}/history-baseline`; Review Welle 1 Suggestion „TMDB-Quellenangabe auf der ‚Über‘-Seite“.
- **Befund:** Keiner der Punkte steht in einem Plan oder Nachzug. Die Reaktivierung trifft M4 (`ReactivatedAt` steuert die Lösch-Bedingungen) und M3.5 (erstes Match eines reaktivierten Items). Die Route `history-baseline` hat keine Endpunkt-Datei (weder in M3.5 noch in M4 Welle 0), ohne sie lassen sich Historien-Regeln ohne Import nie scharf schalten (DELETION_RULES Z. 11).
- **Vorschlag:** Reaktivierung über externe ID in `m1-age` oder als eigener kleiner Plan `m1-reactivate` in Welle 2.1 (Metadaten-Modul, eigener Lock `scan:{lib}`), vorher Entscheidung nach Review GAP-8. A-1 mit 1 Mio. `PlayEvent`s in den M2-Nachzug. `history-baseline` in M3.5 Welle 0 (Datei `LibraryHistoryEndpoints`, Umsetzung `m35-merge`). TMDB-Quellenangabe in `m1-web-admin`.

### M-8: `DeleteViaArr` in `Integrations` widerspricht §3 [Mittel]
- **Fundstelle:** ROADMAP M4 Welle 1 `m4-arr-delete` („Zustandsautomat `DeleteViaArr` nach D20 in `Integrations`“); ARCHITECTURE §3 Z. 95 („`Cleanup` nutzt `IArrClient` (Implementierung in `Integrations`)“); DATA_MODEL `CleanupCandidate.Step` (Zustand im Kandidaten).
- **Befund:** Der Zustandsautomat schreibt `CleanupCandidate.Step`, `FilesDeleted` und `LastError`, also Tabellen von `Cleanup`. Liegt er in `Integrations`, greift ein Fachmodul in die Tabellen eines anderen. `m4-actions` und `m4-arr-delete` setzen beide Aktionen um, der Vertrag „Aktion je `Action`“ aus Welle 0 muss das trennen.
- **Vorschlag:** Text ändern: „`m4-arr-delete`: `IArrClient` (Unmonitor, Datei löschen nach Pfad- und Größenabgleich, `RemoveEntryAfterDelete`) in `Integrations` und die Aktion `DeleteViaArr` als `ICleanupAction` in `Cleanup/Actions/DeleteViaArr*.cs`“, beide Dateien in dessen `touches`.

### M-9: Zeitpläne entstehen je Modul neu [Mittel]
- **Fundstelle:** `Snugshelf.Scanning/CLAUDE.md` („`ScanSchedule` (Cronos, Zeitzone wie der Host)“, weil Module `IScheduledTimer` nicht kennen); M3.5 `m35-merge` („Zeitplan“), M4 Lösch-Regeln (Standard 04:00, DATA_MODEL Z. 170); ARCHITECTURE §9 Z. 318 (Test für Sommer- und Winterzeit).
- **Befund:** Import und Cleanup brauchen dasselbe wie der Scan: Cron je Zeile in `Server:TimeZone`, DST-Regel, Warten auf `backup`. Ohne gemeinsamen Baustein kopiert jeder Plan die Logik samt Zeitzonen-Test (gegen „Avoid duplicate code“).
- **Vorschlag:** M3.5 Welle 0 (oder schon Welle 2.0): Cron-Auswertung mit DST-Regel nach `Snugshelf.Core/Scheduling` ziehen, `ScanSchedule` und `Server/Timers/CronSchedule` nutzen sie, ein Test für beide Richtungen.

### M-10: Engpass-Tabelle unvollständig [Mittel]
- **Fundstelle:** ROADMAP Engpass-Tabelle.
- **Befund:** Es fehlen Dateien, die mehrere Pläne über die Meilensteine brauchen:
  - `src/Snugshelf.Data/IDatabaseProvider.cs` und die DI der Provider-Projekte (`db-maintenance` in `m1-nightly` braucht `IDatabaseMaintenance`, das es noch nicht gibt; Suchindex M2; `db migrate` M5).
  - `src/Snugshelf.Data/Items/ItemPurger.cs` (der Kern löscht Manual-Events und den Suchindex-Eintrag ab M2, Locks der Quellen ab M3.5, Trickplay-Dateien M5).
  - `src/Snugshelf.Server/Auth/AuthRevocation.cs`, `UserAuthStateCache.cs` (H-3, API-Keys M5), `Server/Api/UserEndpoints.cs`, `Users/UserAdminService.cs` (`m1-age`, M3/M4-Limits, `m2-state`, `m5-devices`).
  - `web/src/i18n/index.ts` (lädt heute `de.json`/`en.json`), die Navigation in `RootLayout` (steckt in `router.tsx`), `web/e2e/serve.mjs`, `web/playwright.config.ts`, `.claude/verify.js` (Welle 2.0).
  - `tests/Snugshelf.Server.Tests/CliTests.cs` (die Regel „Tests mitzählen“ nennt sie, die Tabelle nicht; `db migrate` M5, `rebuild-playcounts` M3.5).
  - `Core/Jobs/JobContracts.cs` gilt als „vollständig bis M4“, aber IMPORT Z. 50 („Die Events eines Scans werden je Bibliothek gesammelt und in einem Job abgearbeitet“) verlangt einen Eintrag `ImportRematch` in `MergeWhileQueued`.
- **Vorschlag:** Zeilen ergänzen (IDatabaseProvider/ItemPurger/AuthRevocation/UserAdminService: „Welle 0, Pläne nur über Erweiterungspunkt“; Web-Infrastruktur: „Welle 2.0, danach Welle 0“; `CliTests.cs`: „wer einen CLI-Befehl ändert“). Bei `JobContracts.cs` „vollständig bis M4 außer `MergeWhileQueued[import-rematch]` (M3.5 Welle 0)“.

### M-11: Migrations-Regel passt nicht zu handgeschriebenem SQL und zum Merge-Befehl [Mittel]
- **Fundstelle:** Regel „Migration: … Vor dem Merge die Migration auf dem gemergten Stand mit `tools/add-migration.sh` neu erzeugen, den Migrations-Commit des Plans verwerfen“; Ablauf 4 („`--no-ff --no-commit`“); M2 Welle 0 („Migration mit Raw SQL“); Session-Log Merge („metadata: nur 72c0836 gemergt, 3a2f7c7 verworfen“).
- **Befund:** Neu erzeugen verwirft handgeschriebene `migrationBuilder.Sql(...)`-Teile (FTS5, Trigger, CHECK). Ein `--no-ff`-Merge des Branches nimmt alle Commits, der Migrations-Commit lässt sich nur verwerfen, wenn er der letzte ist.
- **Vorschlag:** „Die Migration ist der letzte Commit des Plans und nur erzeugt. Handgeschriebenes SQL gehört nach Welle 0 oder in eine eigene, nicht neu erzeugte Migration (Name mit Suffix `Sql`). Gemergt wird `<branch>~1`, danach `tools/add-migration.sh`.“

### M-12: M5: versteckte Abhängigkeit `oasdiff` → Release, fehlende Welle-0-Teile [Mittel]
- **Fundstelle:** ROADMAP M5 Welle 0/1, „Vorziehbar: `m5-release` … neben jeder früheren Welle, in der kein anderer Plan `.gitlab-ci.yml` in `touches` hat“; Ausstiegskriterium „`oasdiff` meldet gegen das letzte Release keinen Breaking Change“; Regel „Native Abhängigkeiten … `.gitlab-ci.yml` steht dann in seinen `touches`“.
- **Befund:** (a) `oasdiff` in `m5-sync` braucht ein veröffentlichtes Release als Vergleich, das erst `m5-release` erzeugt. (b) `.gitlab-ci.yml` haben auch `m3-transcode` (FFmpeg-Prüfungen in `smoke:image`), `m5-sync` (oasdiff) und jeder Nachzug, `m5-release` läuft also nicht neben M3, M5 Welle 1 oder einem Nachzug. (c) M5 Welle 0 nennt keine Pakete für Metriken (Prometheus/OpenTelemetry), keine Namen der Messwerte (die Metriken kommen aus Jobs, Sessions, Scans, also aus mehreren Modulen), keinen Lock und keine Route für `trickplay`, keine Drosselung des Device-Codes (siehe N-9).
- **Vorschlag:** `m5-sync` `depends_on: [m5-release]` oder Vergleich gegen eine eingecheckte Basis `docs/api/openapi.release.json`. Welle 0 M5 ergänzen: Pakete, `Core/Metrics/SnugshelfMeters` mit allen Instrument-Namen, Lock für `trickplay` (Vorschlag `scan:{lib}`), Endpunkt-Datei `TrickplayEndpoints`, Trickplay-Dateien im Purger.

### M-13: Purge-Teilnehmer und Löschschritte in Welle 0 tragen Fachlogik der Pläne [Mittel]
- **Fundstelle:** Ablauf Schritt 1 („Zu jeder neuen Tabelle in derselben Änderung: `IUserDeletionStep` …, `IItemPurgeParticipant`“); DATA_MODEL Z. 84 bis 93 (`Streaming` lehnt bei offener Session ab und beendet im Job mit `Revoked`, `Cleanup` lehnt bei Admin-Schutz ab, behandelt `EXECUTING` wie einen Abbruch), DELETION_RULES Z. 53 (gelöschter User → Regel in den DryRun).
- **Befund:** Die Teilnehmer von M3 und M4 sind mehr als FK-Aufräumen: Ablehnen, Sessions beenden, Kandidaten-Zustand, Regel in den DryRun. Baut Welle 0 sie vollständig, nimmt sie den Plänen Fachlogik vorweg. Baut sie nur das Aufräumen, ändern die Pläne Welle-0-Verhalten.
- **Vorschlag:** „Welle 0 legt Teilnehmer und Löschschritt mit dem FK-sicheren Aufräumen und dem Test ‚harte Löschung ohne FK-Fehler‘ an. Die Fachregel (Ablehnen, Beenden, DryRun) steht als eigener Dienst des Plans in dessen `touches`, der Teilnehmer ruft ihn über ein Interface aus Welle 0 (`ISessionPurgePolicy`, `ICleanupPurgePolicy`).“

## Niedrig

### N-1: Welle-2.0-Checkbox und Metadaten-Notiz sind schon teilweise erledigt [Niedrig]
- **Fundstelle:** ROADMAP Z. 90 („samt den fehlenden Texten der Welle-0-Codes (`library.*`, `jobs.*`, `request.*`, `auth.refresh_*`)“); `src/Snugshelf.Metadata/CLAUDE.md` „Fehlercodes für die WebUI (Welle 2, noch ohne Texte in den Locales)“; `web/src/i18n/locales/en.json` Z. 141 bis 266 (alle genannten Gruppen samt `item.*`, `image.*`, `media.*`, `metadata.*`, `scan.*`, `arr.*` vorhanden, Commit `11d2424`).
- **Vorschlag:** In der Checkbox „samt den fehlenden Texten …“ ersetzen durch „Texte beim Aufteilen in die Bereiche übernehmen (Test auf gleiche Schlüssel je Datei)“, die Überschrift in der Metadata-`CLAUDE.md` auf „(Texte vorhanden)“ ändern.

### N-2: Startschritte 11 und 12 kommen an zwei Stellen [Niedrig]
- **Fundstelle:** Engpass-Tabelle („ab M1 Welle 2.0 über Erweiterungspunkte (… Startschritte 11 und 12)“) gegen Checkbox Welle 2.0 (nennt nur `IHousekeepingStep`, `IRestoreFollowUpStep`) und M3/M4 Welle 0 („Startschritt 11 …“, „Startschritt 12 … als Erweiterungspunkte“).
- **Vorschlag:** Eine Stelle wählen. Vorschlag: Welle 2.0 legt `IStartupStep` mit `Order` an (11, 12 als reservierte Plätze in `StartupSequence`), M3/M4 Welle 0 registrieren nur.

### N-3: „Nur anhängen“ erzeugt sichere Merge-Konflikte [Niedrig]
- **Fundstelle:** Regel „Welle-0-Code nur ergänzen … höchstens Zeilen an“, Engpass-Zeile `DomainEvents.cs`/`SecurityAuditKind` („Pläne hängen höchstens an“).
- **Befund:** Zwei Pläne, die am Ende desselben Enums oder derselben JSON-Datei anhängen, kollidieren bei git immer (benachbarte Änderungen, bei JSON zusätzlich das Komma).
- **Vorschlag:** „Neue Werte alphabetisch einsortieren statt am Ende anhängen; Konflikte in Engpass-Dateien beim Merge mit ‚beide Seiten übernehmen‘ lösen (wie bei den Roadmap-Häkchen).“ Für JSON: eine Datei je Bereich (Welle 2.0) löst es für die Locales.

### N-4: Testlast paralleler Läufe nur halb geregelt [Niedrig]
- **Fundstelle:** Regel „Prüfkommando parallel … Testcontainers-Postgres läuft mit `max_connections=500`“; Session-Log Merge „Offenes: CI-Lauf nach Push: max_connections des Postgres-Services“; `.claude/verify.js` (Testcontainers PgBouncer, `postgres:17`, ggf. `postgres:18` je Lauf).
- **Befund:** Die CI nutzt `SNUGSHELF_TEST_PG` (Service), dessen `max_connections` die Regel nicht nennt. Vier Worktrees starten je bis zu drei Container plus zwei E2E-Server, auf colima mit Standard-Ressourcen wird das knapp.
- **Vorschlag:** „Der Postgres-Service in `.gitlab-ci.yml` läuft mit `-c max_connections=500`. Lokal colima mit mindestens 6 CPU/12 GB, sonst `verify.js` per `lockf` serialisieren (wie Welle 1).“

### N-5: Locales je Bereich: tiefes Zusammenführen von `errors` [Niedrig]
- **Fundstelle:** Engpass-Zeile `web/src/i18n/locales/`; en.json (alle Fehlertexte unter einem Schlüssel `errors`).
- **Vorschlag:** „Bereichsdateien werden per `import.meta.glob` geladen und tief zusammengeführt (`errors.<gruppe>` aus mehreren Dateien), ein Test verlangt, dass kein Schlüssel in zwei Dateien steht.“ Dann braucht auch ein neuer Bereich keine Änderung an `i18n/index.ts`.

### N-6: `m1-bench` hängt nur an `m1-age` und braucht Hardware, die ein Agent nicht hat [Niedrig]
- **Fundstelle:** ROADMAP M1 Welle 2.2 (`depends_on: [m1-age]`, „auf der Referenz-Hardware“, „10 simulierte Streams“).
- **Vorschlag:** `depends_on: [m1-age, m1-nightly]` (Abnahme nach der ganzen Welle). Festhalten, wer auf welcher Maschine misst (Benchmark-Skript im Plan, Lauf auf der Referenz-Hardware durch den User), und dass „Streams“ in M1 synthetische Schreiber auf `Job.Progress` und `LastActivityAt` sind.

### N-7: Audit-Arten für Zugang und Auskunft [Niedrig]
- **Fundstelle:** DATA_MODEL Z. 172 („Jede neue Stelle, die … Zugang gewährt, braucht einen `Kind`“); `PUT /users/{id}/libraries` (M1 Welle 0, kein `Kind`); M3.5 Welle 0 („Audit-Arten“ ohne Namen); `GET /users/{id}/export` (Admin liest fremde Daten).
- **Vorschlag:** In Welle 2.0 `LibraryAccessChanged` nachtragen (mit `m1-age`-Freigaben zusammen), M3.5 Welle 0 konkret: `UserDataExported` (Admin-Export), `ImportSourcePurged`.

### N-8: Land ohne Freigabe-Tabelle versteckt alles [Niedrig]
- **Fundstelle:** `library.rating_country_invalid` (jeder ISO-3166-1-Code erlaubt); DATA_MODEL Z. 202 (`UnratedPolicy` Standard verbergen bei gesetztem `MaxAge`).
- **Vorschlag:** In `m1-age`: „Land ohne Tabelle → 400 `library.rating_country_unsupported` oder Rückfall auf `US` mit Hinweis“, Test.

### N-9: Device-Code ohne Drosselung im M5-Vertrag [Niedrig]
- **Fundstelle:** ARCHITECTURE §7 Z. 221 („mindestens 8 Zeichen, 10 min gültig, Rate-Limit auf `/approve`“), §11 (Code-Prüfungen mit Policy `auth` und `IFailedAttemptThrottle`).
- **Vorschlag:** M5 Welle 0: „`/auth/device-code/approve` unter `RateLimitPolicies.Auth` plus `IFailedAttemptThrottle` je IP; User-Code mindestens 8 Zeichen aus Crockford-Base32 (40 Bit), Begründung in §11.“

### N-10: Plan-IDs und Bereichsnamen [Niedrig]
- **Fundstelle:** Planname-Regel „`m<Meilenstein>-<Thema>` (`m35-…` für M3.5)“; Welle 2.0 nennt die Bereiche `libraries`, `jobs`, `metadata`, `m1-web-admin` braucht aber auch die Einladung im bestehenden Bereich der User-Verwaltung (`pages/admin.tsx` › `AdminUsersPage`).
- **Vorschlag:** Bereich `users` (bestehende Seiten `admin/users`, `admin/notices`) in Welle 2.0 ausdrücklich mit aufteilen, sonst schreibt `m1-web-admin` in die Gemeinschaftsdatei `pages/admin.tsx`.

## Abdeckung der offenen Checkboxen (Prüffrage 3)

| Meilenstein | Checkbox | Zuordnung | Befund |
|---|---|---|---|
| M1 | WebUI Bibliotheken + Auswahl beim Einladen | `m1-web-admin` | ok (N-10) |
| M1 | Altersfreigabe, `VisibleItemsFor` | Welle 2.0 + `m1-age` | H-2 |
| M1 | Job-System + Aufgaben-Seite + `housekeeping` + Kette | `m1-web-admin` + `m1-nightly` | geteilt (M-2), M-1 |
| M1 | Vorbereitung paralleles Arbeiten | Welle 2.0 | N-1, H-1 |
| M1 | (ohne Checkbox) Reaktivierung über externe ID, TMDB-Quellenangabe | keine | M-7 |
| M2 | Hubs, Raster, Detail | `m2-browse` | H-4 |
| M2 | Suche | `m2-search` | M-3 |
| M2 | Gesehen, PlayCount, Favoriten, Editor, Altersfreigabe-UI | `m2-state` + `m2-metadata-editor` | geteilt (M-2), H-4 |
| M2 | WCAG, Secure Context | Nachzug | ok (Banner existiert schon in `router.tsx`) |
| M2 | (ohne Checkbox) A-1 mit 1 Mio. `PlayEvent`s | keine | M-7 |
| M3 | Direct Play, Engine | `m3-direct` | H-3 |
| M3 | Remux/Transcode, Limits, `MaxRemoteBitrate` | `m3-transcode` + `m3-sessions` | H-3, M-2, M-4 |
| M3 | NVENC + Fallback | `m3-transcode` | ok |
| M3 | Untertitel WebVTT + Einbrennen, Spurwahl | `m3-direct` (+ Einbrennen keiner) | M-6 |
| M3 | Fortschritt, Weiterschauen, Historie, Aktivität | `m3-progress` + `m3-player-web` | M-6 (Aktivitäts-API ohne Besitzer) |
| M3 | Sessions | `m3-sessions` | H-3 |
| M3 | Player-Retry | `m3-player-web` | M-6 |
| M3 | 3 Spikes | vor Welle 0 | ok |
| M3.5 | Vorab-Ermittlung | vor Welle 0 | ok |
| M3.5 | Eingebauter Import | `m35-plex` + `m35-merge` + `m35-sources` + `m35-web` | geteilt (M-2), H-6 |
| M3.5 | Datenmodell (inkl. Verhalten D44 bis D49) | Welle 0 + `m35-sources` + `m35-rematch` | geteilt (M-2) |
| M3.5 | Datenexport | `m35-sources` | ok (N-7) |
| M3.5 | Parallelbetrieb, `IHistorySync` | `m35-merge` | M-9 |
| M3.5 | `AddedAt`, `HistoryBaselineAt` | `m35-merge` | H-6, M-7 (Route) |
| M4 | Engine, Vorschau, DryRun | `m4-rules` | ok |
| M4 | Vor dem Löschen im Parallelbetrieb (D21) | `m4-candidates` | ok |
| M4 | Zählmenge, `arm` | `m4-rules` | ok |
| M4 | Lebenszyklus, Hub, Behalten | `m4-candidates` | H-4 (Hub-Andockstelle), M-4 (`MaxKeepMarks`) |
| M4 | Aktionen | `m4-actions` + `m4-arr-delete` + `m4-web` | H-5, M-8, M-2 |
| M4 | Prüfung `.snugshelf-trash` | vorher | ok |
| M4 | Lösch-Audit, Limits, Nachlauf, Sicherheitsnetze | `m4-candidates` + `m4-actions` | geteilt (M-2) |
| M4 | Regel-Vorlagen | `m4-rules` | ok |
| M5 | Device-Code, API-Keys, Geräte | `m5-devices` | N-9, M-10 (`AuthRevocation`/Cache) |
| M5 | Delta-Sync, ETags, `images/sign`, oasdiff | `m5-sync` | M-12; `POST /images/sign` existiert schon (`ItemEndpoints.cs` Z. 91), ETags kommen schon in M2 Welle 0 |
| M5 | Trickplay, Collections | `m5-media-extras` | M-12 (`Collection`-Tabelle existiert seit M1 Welle 1) |
| M5 | Prometheus | `m5-ops` | M-12 |
| M5 | `db migrate` | `m5-ops` | ok (`CliTests.cs`, M-10) |
| M5 | GHCR-Release | `m5-release` | M-12 |

## Widersprüche (Prüffrage 5), Kurzliste

| # | A | B | Befund |
|---|---|---|---|
| W-1 | ROADMAP Engpass-Tabelle `IHousekeepingStep`/`IRestoreFollowUpStep` | D57, ARCHITECTURE §3 Z. 95, CLAUDE.md Kernregel | H-1 |
| W-2 | Regel „neue D-Nummern vergibt der Nachzug“ | Welle-0-Entscheidungen (H-1, H-2, M-5) | H-1 |
| W-3 | „Architekturtest aus §10 scharf“ | heutige Direktleser in Jobs und Admin-Sicht | H-2 |
| W-4 | `m4-arr-delete` „in `Integrations`“ | ARCHITECTURE §3 (`Cleanup` nutzt `IArrClient`) | M-8 |
| W-5 | „`JobContracts.cs` … vollständig bis M4“ | IMPORT Z. 50 (Zusammenführen von `import-rematch`) | M-10 |
| W-6 | Checkbox Welle 2.0 „fehlende Texte“ | en.json seit `11d2424` | N-1 |
| W-7 | M2-Checkbox „Metadaten-Editor … sendet `ItemIdentityChanged`“ | `ItemPatch` ohne externe IDs | H-4 |

Layering: Keiner der Vorschläge verlangt eine verbotene Projektkante, solange H-2 (Cache in `Data`), H-6 (`AddedAtRules` nach Core), M-8 (Aktion in `Cleanup`) und H-1 (Interfaces in `Data`) so umgesetzt werden. Meilenstein-Reihenfolge: keine Rückwärts-Abhängigkeit gefunden, außer `oasdiff` → Release innerhalb von M5 (M-12).

## Suggestions (non-blocking)

- Welle 2.0 als eigenen Plan im Register führen (seriell, `migrations: false`), damit `claim` der Welle-2.1-Pläne über `depends_on` darauf wartet.
- Im Abschnitt „Paralleles Arbeiten“ ein Mini-Muster für Andockstellen festhalten: Interface in Core/Data, leere Standard-Implementierung, Registrierung je Modul, Sammelstelle im Host (wie `IItemPurgeParticipant`). H-1, H-3, H-4, H-5 und M-13 sind Fälle davon.
- Die Wellen-Absätze nennen Endpunkt-Dateien, aber keine DTOs. Regel 1 verlangt „DTOs, die in OpenAPI landen“, je Welle 0 lohnt eine Liste der DTOs, sonst entsteht `schema.gen.ts` erst mit den Plänen und `m*-web`-Pläne bauen gegen eine sich ändernde API.

## Scope of this review

- Documents read: ROADMAP (ganz), CLAUDE.md, ARCHITECTURE §3, §5, §7, §8, §9, §10 (Ausschnitte), §11, §12 (Anfang), DATA_MODEL (ganz bis Z. 210), IMPORT Z. 47 bis 50, DELETION_RULES (Überschriften, DryRun-Stellen), OPEN_QUESTIONS D56 bis D62, Plan `m1-metadata`, Review Welle 1, zwei Session-Logs, drei Modul-`CLAUDE.md`, Code wie oben gelistet.
- Documents explicitly skipped: PLAYBACK.md und DATABASE.md nur per Suche (Einstellungen), DEPLOYMENT.md, übrige Pläne `m1-scan`/`m1-backup`/`m1-arr` (abgeschlossen), ältere Reviews. `git diff` konnte ohne Shell nicht laufen, geprüft wurde der aktuelle Stand der Dateien.
- Web searches performed: none.
- Confidence: Engpass- und Abhängigkeitsbefunde hoch (gegen Code und `Layering.cs` geprüft); M3/M4-Befunde mittel bis hoch (aus ARCHITECTURE/DATA_MODEL abgeleitet, es gibt noch keinen Code); Ressourcenaussage N-4 niedrig (nicht gemessen).
