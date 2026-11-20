# Datenmodell

> Teil von [../ARCHITECTURE.md](../ARCHITECTURE.md) §4, von dort am 2026-11-17 wörtlich ausgelagert. Entscheidungen: [../OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md). Abschnittsverweise (§5, §7 …) meinen ARCHITECTURE.md.


Das Modell ist **generisch und hierarchisch**, damit spätere Typen ohne Schemabruch dazukommen.

```
DatabaseInfo (Id, Provider, CreatedAt, Version)   Meta-Tabelle, genau eine Zeile (T6): Provider, für den die DB angelegt wurde. Gegenstück zu /config/database.lock (DATABASE.md)
Library (Id, Name, Type, RatingCountry, Settings JSON (u. a. `EpisodeOrdering` und `FileNumbering` = Paar der Datei-Nummerierung, Standard `tvdb.aired`, bei Serien, D48), ScanSchedule, ArrInstanceId?, HistoryBaselineAt?, DeletingAt?)   `DeletingAt` (D53): Bibliothek wird gelöscht (Job `library-delete`), für User unsichtbar, schreibende Anfragen → 409 `library.deleting`
 ├─ LibraryFolder (Id, LibraryId, Path, InitialScanCompletedAt?)   eigene Tabelle, weil danach gefiltert wird; Erst-Scan (§5). `Path` absolut, ohne abschließenden Trenner, über alle Bibliotheken eindeutig, Ordner dürfen sich nicht überlappen (409 `library.folder_overlap`, D62)
 ├─ UserLibraryAccess (UserId, LibraryId)   Zugriff pro User (D10), Schlüssel aus beiden, beide FKs `CASCADE`. Admins sehen alle Bibliotheken ohne Zeile
 └─ Item (Id, LibraryId, ParentId?, Kind, Title, SortTitle, OriginalTitle, Year,
          IndexNumber, ParentIndexNumber, AddedAt, AddedAtSource=Import|Arr|Nfo|MTime|Scan, UpdatedAt, ReleaseDate,
          Summary, Rating (0–100), ContentRating, AgeRating?, EffectiveAgeRating?, Runtime, LockedFields JSON, ExtraJson (bei Serien optional `EpisodeOrdering`, D48),
          RemovedAt?, ReactivatedAt?)
     ├─ ExternalId   (ItemId, Provider, Value)              tmdb/tvdb/imdb …
     ├─ Image        (ItemId, Kind=Poster|Backdrop|Logo|Thumb, Path, BlurHash)
     ├─ Person/Credit, Genre, Tag, Collection (n:m)   M1 Welle 1: `Genre`/`Tag` (Name, NameKey eindeutig) mit `ItemGenre`/`ItemTag`, `Person` (Name, NameKey, TmdbId? eindeutig) mit `Credit` (ItemId, PersonId, Kind=Actor|Director|Writer|Producer, Role, Order), `Collection` (Name, NameKey, TmdbId? eindeutig) mit `ItemCollection`. Zuordnungen `CASCADE` am Item, verwaiste Stammzeilen räumt `housekeeping` (Welle 2)
     └─ MediaVersion (Id, ItemId, Name, Container, Bitrate, Resolution, HDR …, RemovedAt?)   mehrere Versionen, z. B. 1080p + 4K. `RemovedAt`: entfernte Version, bleibt nur als Grabstein für Sessions und Kandidaten, wird nirgends mehr angezeigt oder abgespielt. Mit `RemovedAt` löscht dieselbe Transaktion ihre `MediaFile`- und `MediaStream`-Zeilen, der Grabstein bleibt ohne Dateien, Discover vergleicht nur mit Dateien nicht entfernter Versionen (D53). Eine wiederkehrende Datei legt immer eine neue Version an
         └─ MediaFile   (Path, Size, MTime, Hash?, MissingSince?, LibraryFolderId?)   `LibraryFolderId` → `SET NULL` (D62): Wird ein Ordner entfernt, bleiben seine Dateien mit `MissingSince` stehen
             └─ MediaStream (Index, Type=Video|Audio|Subtitle, Codec, Lang, Channels, Default, Forced, External?)
```

`Item.Kind` für Phase 1: `Movie`, `Show`, `Season`, `Episode`. Später kommen `Artist`, `Album`, `Track`, `Audiobook`, `Chapter`, `Podcast`, `PodcastEpisode`, `Book`, `ComicSeries` und `ComicIssue` hinzu. Typspezifisches landet in `ExtraJson` oder in eigenen 1:1-Tabellen, wenn darauf gefiltert wird.

**Benutzerbezogen**

```
User (Id, Name, Email?, PasswordHash, Role=Admin|User, Locale, IsGuest, IsSystem, MaxAge?, UnratedPolicy,
      MaxStreams?, MaxTranscodes?, MaxRemoteBitrate?, MaxKeepMarks? (Limits: leer oder `0` = unbegrenzt, negativ → 400, D39), PlaybackPrefs JSON, Disabled, DisabledAt?,
      LastLoginAt?, LastActivityAt?, TokenGeneration, CreatedAt)
      **Stand M0 T10:** angelegt mit Id, Name, `NameKey` (Name getrimmt, NFC, Großbuchstaben, unique: Vergleich ohne Groß-/Kleinschreibung in beiden Providern ohne Collation), Email?, PasswordHash (Argon2id, PHC-Format), Role (Text), Locale, IsGuest, IsSystem, Disabled, DisabledAt?, LastLoginAt?, LastActivityAt? (Schreibpuffer, höchstens einmal je Stunde, ohne `Version`), TokenGeneration, CreatedAt, Version. MaxAge, UnratedPolicy, die Limits, MaxKeepMarks und PlaybackPrefs kommen mit ihren Meilensteinen (M1, M3, M4). **M0 T11:** Systemuser `deleted` (feste ID `00000000-0000-7000-8000-00000000de1e`, `NameKey` `system:deleted` in Kleinbuchstaben, damit kein echter Name ihn trifft) per Migration `AddSystemUserDeleted` in beiden Providern
UserShowPrefs (UserId, ShowId, AudioLang?, SubtitleMode?)   Spurwahl pro Serie (PLAYBACK §Spurwahl)
UserLibraryAccess (UserId, LibraryId)
Device (Id, UserId, Name, Platform, AppVersion, CreatedAt, LastSeenAt, AccessRevokedAt?)   jede App/jeder Browser = ein Device. `AccessRevokedAt` (D56): Widerruf, Reuse-Erkennung und Logout setzen ihn, Access-Tokens des Devices mit `iatms` (Ausstellzeitpunkt in Millisekunden) bis dahin sind ungültig
RefreshToken (Id, DeviceId, FamilyId, Hash, UserTokenGeneration, CreatedAt, ReplacedAt?, ReplacedById?, RevokedAt?, ExpiresAt)   Rotation mit Reuse-Erkennung und Reuse-Intervall (§7, D29). `Hash` = SHA-256 (hex) von 256 Bit Zufall. `RevokedAt` (M0 T10): Logout, Reuse-Erkennung (ganze Familie) und Widerruf des Devices setzen ihn, eine neue Generation macht das Token ohne Schreiben ungültig (`UserTokenGeneration`). `ReplacedById` ohne FK
UserItemState (UserId, ItemId, PositionTicks|Locator, PlayCount, LastPlayedAt, Watched, WatchedChangedAt, Rating, Favorite, Version)
KeepMark (Id, ItemId, UserId, Locked, Reason?, ExpiresAt?, CreatedAt)   Behalten-Markierung, Locked = Admin-Schutz.
            Höchstens ein Admin-Schutz je Item (partieller Unique-Index auf `ItemId` mit `Locked`), ein zweiter Admin ändert den bestehenden
AdminNotice (Id, Severity, Code, Scope, Message, Count, CreatedAt, LastSeenAt, AcknowledgedAt?, AcknowledgedBy?)
            Admin-Hinweise, dedupliziert über (Code, Scope): Wiederholungen erhöhen Count/LastSeenAt,
            eine bestätigte Notiz öffnet sich erst bei erneutem Auftreten wieder. `Severity` = Info|Warning|Error (als Text),
            `Scope` leer = der ganze Server (nie `null`, sonst greift der Unique-Index auf (Code, Scope) nicht). Jede Änderung sendet SSE `notice` (M0 T7)
PlaybackSession (Id, UserId, DeviceId, ItemId, MediaVersionId, Mode, StartedAt, LastStreamedAt, PausedSince?, EndedAt?,
                 EndReason?=Stopped|Timeout|Replaced|Revoked, …)
            nur die technische Session (live und abgeschlossen), keine Historie. `EndReason` (D35): `Stopped` = `DELETE /sessions/{id}` (vom Player beim Stop, von einem anderen Device des Users oder vom Admin),
            `Timeout` = ohne Aktivität seit `Playback:StreamIdleHours`, `Replaced` = neue Session desselben Devices, `Revoked` = Widerruf
            (Sperre, Generation, Reuse-Erkennung, einzeln widerrufenes Device, gelöschter API-Key oder gelöschter User). Der Client liest ihn über `GET /sessions/{id}`. Aktiv/ruhend folgt aus `LastStreamedAt` (= letzter Progress oder Medien-Abruf, eine Pause nur bis `Playback:PausedActiveMinutes` ab `PausedSince`, D30), kein eigenes Feld. `PausedSince` setzt der erste Progress mit `paused: true`, `paused: false` löscht es, so überlebt der Pausenbeginn Neustart (D32) und `decide` mit `sessionId`. Aufbewahrung `Playback:SessionRetentionDays` (Standard 90).
            FK `PlayEvent.PlaybackSessionId` mit `ON DELETE SET NULL` (beide Provider, `DeleteBehavior.SetNull`):
            das Aufräumen löscht nie Historie. Provider-Test: alte Session löschen, PlayEvent bleibt
PlayEvent (Id, UserId, ItemId?, PlayedAt, DurationTicks?, Origin=Session|Import|Manual,
           PlaybackSessionId?, ImportSourceId?, SourceKey?, SourceItemKey?)   Wiedergabe-Historie, Schlüssel siehe D28 unten.
           `ItemId` ist nur bei `Origin=Import` nullbar (geparkt: Import-Event eines Quell-Items ohne Treffer, aus einem Lauf oder einem Neuabgleich, zählt nirgends, D31, D47). Als CHECK-Constraint in beiden Providern (`HasCheckConstraint`), mit Provider-Test
```

**Import und Integrationen** (Details: [IMPORT.md](IMPORT.md), [DELETION_RULES.md](DELETION_RULES.md))

```
ImportSource (Id, Type, Name, SourceInstanceKey, ConfigEncrypted, PathMappings JSON, Schedule?,
              ParallelMode, MaxImportAgeHours (Standard 6), LastRunAt, LastSuccessAt, ArchivedAt?)   archiviert statt gelöscht (D44), unique `(Type, SourceInstanceKey)` über alle Quellen, archivierte eingeschlossen, Reaktivieren darüber (D46), FK `PlayEvent.ImportSourceId` mit `RESTRICT`
ImportSourceLibrary (ImportSourceId, LibraryId, SourceLibraryKey)   Bibliotheks-Zuordnung, eigene Tabelle, unique (ImportSourceId, SourceLibraryKey): eine Quell-Bibliothek → genau eine Bibliothek, mehrere Quell-Bibliotheken dürfen auf dieselbe zeigen. FK `LibraryId` `CASCADE`
ImportAccountMap (ImportSourceId, SourceAccountKey, UserId?)        null = Account überspringen
ImportSourceItem (Id, ImportSourceId, SourceItemKey, SourceLibraryKey, Kind, ItemId?, Status=Matched|Unmatched|Conflict, MatchedBy=Auto|Manual,
                  SourceExternalIds JSON, SourcePath?, IdentityHash)
             unique (ImportSourceId, SourceItemKey)   ein Eintrag je Quell-Item, unabhängig vom User (D40).
             Quell-Abbild: `SourceExternalIds` = eigene externe IDs, bei Episoden zusätzlich die IDs der Serie,
             Staffel- und Episodennummer und die Episodenordnung der Quelle. `SourceLibraryKey` = Quell-Bibliothek, über
             `ImportSourceLibrary` auf eine Snugshelf-Bibliothek abgebildet. `SourcePath` = roher Pfad der Quelle, der beim
             Abgleich über das aktuelle `PathMapping` (`IPathMapper`) läuft. `ItemId` und `Status` sind das Match-Ergebnis, `MatchedBy=Manual` hält eine bestätigte Zuordnung oder ein bewusstes „ohne Treffer“ (`Unmatched`) fest und nimmt das Quell-Item aus Lauf und Neuabgleich (D49),
             für alle User dieses Quell-Items gleich. `IdentityHash` = Hash über das Abbild. Kein Personenbezug, bleibt beim
             Löschen eines Users. Ein Quell-Item ohne `ImportRecord` und ohne Import-Events entfernt der Aufräum-Job
             `cleanup-import-orphans` (nächtlich), außer bei `MatchedBy=Manual`: Eine bewusste Entscheidung „ohne Treffer“ bleibt, auch wenn ihr letzter Record wegfällt (D49). Bei `Conflict` ist `ItemId` leer (kein eindeutiger Treffer, die Kandidaten stehen nur im
             Bericht), der Neuabgleich findet solche Quell-Items über Schlüssel und Pfad.
             **FKs** (vollständig, je Provider getestet): `ImportSourceItem → ImportSource` `RESTRICT`, `ImportSourceItem.ItemId → Item` `RESTRICT`,
             `PlayEvent.ItemId → Item` `RESTRICT`, `ImportRecord → ImportSourceItem` `CASCADE`, `ImportRecord.UserId` `CASCADE` (D37),
             `ImportSourceItemKey → ImportSourceItem` `CASCADE`, `ImportSourceLibrary.LibraryId` `CASCADE`, `ImportSourceLibrary.ImportSourceId` und
             `ImportAccountMap.ImportSourceId` `CASCADE` (greift nie, Quellen werden nur archiviert, D44), `ImportAccountMap.UserId` `SET NULL` (D37),
             `ImportRun.ImportSourceId` `RESTRICT`. CHECK: `Status = Matched` ⇔ `ItemId` gesetzt.
             **Harte Löschung eines Items (D53)** läuft immer über `IItemPurger` (Core, Implementierung in `Data`). Er löscht rekursiv von den Blättern
             zur Wurzel und ruft in derselben Transaktion jeden registrierten `IItemPurgeParticipant` auf (Interface in `Data/Items`, nicht Core, weil er im Kontext des Purgers arbeitet, D61; je Fachmodul eine
             Implementierung, Anlass `ItemPurge`, `LibraryDelete` oder `FolderRemove`). Der Kern greift so in keine Tabelle eines Fachmoduls:
             `Import` parkt die Import-Events (`ItemId = null`) und setzt die Quell-Items auf `Unmatched` mit `MatchedBy=Auto`, Offset 0 und geleertem `Hash` (D47).
             `Streaming` lehnt ab, solange eine offene Session auf das Item oder ein Kind zeigt (409 `item.in_use`), und löscht dessen beendete Sessions.
             `Cleanup` lehnt bei Admin-Schutz (`KeepMark.Locked`) am Item oder an einem Kind ab (409 `item.protected`), sonst löscht es Behalten-Markierungen
             und Kandidaten (`CleanupAuditEntry.CandidateId` → `SET NULL`, das Lösch-Audit bleibt). Der Kern löscht Session- und Manual-Events, den
             Suchindex-Eintrag und das Item, die Bilddateien in `/cache/images` nach dem Commit.
             Auslöser ist nur `DELETE /items/{id}?purge=true` (nur Admins, nur Items mit `RemovedAt`, sonst 409 `item.not_removed`, ohne `purge=true` 400 `item.purge_required`),
             Antwort `202 { jobId }`, Job `item-purge`. Abgelehnt wird synchron und im Job erneut.
             Anlass `LibraryDelete` (`DELETE /libraries/{id}`, ARCHITECTURE §5): Der Admin-Schutz hält nicht auf, die Quell-Items fallen samt Records
             und Import-Events ganz weg, offene Sessions der Bibliothek lehnen in der Route ebenfalls mit 409 `item.in_use` ab.
             **Im Job lehnt kein Teilnehmer ab**, ablehnen dürfen sie nur bei `ItemPurge`: `Streaming` beendet offene Sessions mit `EndReason=Revoked`,
             `Cleanup` behandelt Kandidaten in `EXECUTING` wie einen Abbruch beim gespeicherten Schritt (ist eine Datei gelöscht, läuft zuerst der Unmonitor).
             Die Route prüft synchron, setzt `Library.DeletingAt` und antwortet mit `202 { jobId }`, Job `library-delete`. Ab `DeletingAt` ist die Bibliothek
             für User unsichtbar (also keine neue Session). Jede schreibende Anfrage, die die Bibliothek oder eines ihrer Items als Ziel nennt, → 409 `library.deleting`
             (Ausnahmen unten: erneutes `DELETE` und `cancel-delete`). Import-Lauf und Neuabgleich übergehen die Bibliothek, ein Lauf wartet nicht auf ihren Scan.
             Der Job löscht in Batches, jeder Batch in eigener Transaktion mit allen Teilnehmern, zuletzt die Bibliothek selbst. Findet der Start eine
             Bibliothek mit `DeletingAt` ohne aktiven Job, stellt er `library-delete` neu ein (ARCHITECTURE §9 Startreihenfolge) und meldet das per `AdminNotice`,
             außer der letzte `library-delete` der Bibliothek ist `Failed` oder vom Nachlauf eines Restores unterbrochen (`Interrupted` mit `Error = db.restored`, D52).
             Scheitert ein Batch (FK-Fehler, Platte voll), endet der Job mit `Failed`, `DeletingAt` bleibt, eine `AdminNotice` (`library.delete_failed`, Scope = Bibliothek) nennt den Fehler.
             In beiden Fällen entscheidet der Admin, solange kein `library-delete` der Bibliothek `Queued` oder `Running` ist (sonst 409 `library.deleting`):
             Ein erneutes `DELETE /libraries/{id}` stellt den Job neu ein. `POST /libraries/{id}/cancel-delete` (Admin) hebt `DeletingAt` auf und stellt einen `scan` ein,
             Sicherheits-Audit `LibraryDeleteCancelled`. Was frühere Batches schon gelöscht haben, findet der Scan als neue Items wieder, ohne Historie.
             **Batches (A-1, M1 Welle 1):** 500 Items je Batch, Items ohne Kinder zuerst (so fallen Kinder immer vor den Eltern), der letzte Batch ohne Items löscht die Bibliothek. Gemessen mit 50.500 Items samt Versionen, Dateien, Spuren und externen IDs: SQLite 2,4 s, Postgres 2,1 s, längster Batch 62 ms (`LibraryDeleteBenchmark`). Die Bilddateien eines Batches löscht der Purger nach dessen Commit.
             **Locks:** `item-purge` und `library-delete` holen **vor** der Transaktion bzw. dem ersten Batch, in dieser Reihenfolge: den Scan-Lock der Bibliothek,
             den Lauf-Lock der Lösch-Regeln, dann die `IJobLock`s aller Quellen mit Quell-Items am Item bzw. an Items der Bibliothek, aufsteigend nach
             `ImportSourceId` (wie IMPORT §Ablauf). Gelöscht wird bei `ItemPurge` nur per `WHERE RemovedAt IS NOT NULL`. Trifft das null Zeilen (z. B. weil ein
             Scan das Item reaktiviert hat, während der Job wartete), endet der Job mit `Failed` und dem Grund `item.not_removed`.
             **Audit:** Der Kern schreibt ein Sicherheits-Audit (`SecurityAudit`, Tabelle im Kern, `ActorId` = Admin, ohne User-Namen, D37). `ItemPurged` entsteht in der
             Transaktion der Löschung, `Detail` mit Item-Id, Titel und den Zählern, die jeder Teilnehmer zurückmeldet (gelöschte und geparkte Events,
             Behalten-Markierungen, Quell-Items). `LibraryDeleted` entsteht schon in der Route zusammen mit `DeletingAt` (umkehrbar ab da nur per `cancel-delete`,
             schon gelöschte Batches ohne Historie), `Detail` mit Bibliotheks-Id, Name und Zahl der Items, ohne Zähler der Teilnehmer.
             Anlass `FolderRemove` (Ordner aus der Bibliothek entfernen, ARCHITECTURE §5): dieselben Teilnehmer in der Transaktion der Ordner-Entfernung.
             Nur `Cleanup` tut dabei etwas (`TrashEntry`-Zeilen des Ordners löschen, Admin-Hinweis), Items werden nicht gelöscht, sie bekommen `MissingSince`.
             **FKs auf `Item`** (vollständig, je Provider getestet): `CASCADE` nur für Bestandteile des Items: `ExternalId`, `Image`, die Zuordnungen zu
             Person/Credit, Genre, Tag und Collection, `MediaVersion` → `MediaFile` → `MediaStream`, `UserItemState`, `UserShowPrefs.ShowId`.
             `RESTRICT` für alles mit fachlicher Entscheidung: `Item.ParentId`, `KeepMark`, `CleanupCandidate`, `PlaybackSession.ItemId`,
             `PlayEvent.ItemId`, `ImportSourceItem.ItemId`. Diese räumen nur der Purger und seine Teilnehmer ab, ein vergessener Fall scheitert mit FK-Fehler statt still mitgelöscht zu werden.
             **FKs auf `Library`, `LibraryFolder`, `MediaVersion`** (vollständig): `LibraryFolder`, `UserLibraryAccess`, `CleanupRuleLibrary`, `ImportSourceLibrary` → `CASCADE`
             (eine Regel ohne Bibliothek geht in den DryRun, mit `AdminNotice`). `Item.LibraryId` → `RESTRICT` (nur über die Teilnehmer).
             `TrashEntry.LibraryFolderId` → `RESTRICT`: Bibliothekslöschung und Ordner-Entfernung löschen die Zeilen des Ordners ausdrücklich (Teilnehmer `Cleanup`, bei der Ordner-Entfernung mit dem Anlass `FolderRemove`),
             die Dateien in `.snugshelf-trash` bleiben liegen, der Admin-Hinweis nennt Pfad und Zahl (gelöscht wird nie außerhalb der Bibliotheksordner).
             `MediaVersion` wird bei Scope `MediaVersion` nicht hart gelöscht, sondern bekommt `RemovedAt`. `PlaybackSession.MediaVersionId` und
             `CleanupCandidate.MediaVersionId` → `RESTRICT`. Hart fällt eine Version nur weg über `IItemPurger` als Bestandteil (die Teilnehmer räumen Sessions und
             Kandidaten vorher ab) oder durch `housekeeping`, sobald keine Session und kein Kandidat mehr auf sie zeigt.
ImportSourceItemKey (ImportSourceItemId, Provider, Value)   Suchschlüssel des Abbilds (D40), FK mit ON DELETE CASCADE, Index (Provider, Value). Treffer gelten nur, wenn `ImportSourceItem.Kind` zur Art des Items passt (`tmdb`/`603` gibt es als Film und als Serie).
             Je eigene externe ID ein Schlüssel (`tmdb`/`603`), bei Episoden zusätzlich `Provider = show-<provider>`,
             `Value = <Serien-ID>:<Staffel>:<Episode>:<Episodenordnung>`, die Ordnung als neutrales Paar `<Anbieter>.<Typ>` (D48, Abbildung durch den Quell-Handler). Wird beim Schreiben aus `SourceExternalIds` abgeleitet,
             gefiltert wird nur hier, nie im JSON (DATABASE.md)
ImportRecord (ImportSourceItemId, UserId, Hash, ImportedAt, ImportedPlayOffset, SourceState JSON)
             unique (ImportSourceItemId, UserId)   ein Record je Quell-Item und User. `SourceState` = der übernommene Zustand
             (`watched`, `watchedAt`, `lastPlayedAt`, `playCount`, `positionTicks`, `rating`, neutrale Namen wie in `ImportedState`, normalisiert wie im Kern: Rating 0–100, Zeitpunkte auf ganze Sekunden). `Hash` = Hash über `SourceState`, ein gleicher Hash überspringt nur den Merge des Zustands. Ändert sich `ItemId` des Quell-Items (Lauf, Neuabgleich, manuelle Zuordnung oder `IItemPurger`), werden die `Hash`-Werte seiner Records in derselben Transaktion geleert, damit der Zustand am neuen Item ankommt (D47).
             Quell-Items mit `Unmatched` oder `Conflict` werden in jedem Lauf neu gematcht, auch bei gleichem `IdentityHash`, außer bei `MatchedBy=Manual` (D49).
             Ist von einem Record mit `Matched`, `Unmatched` oder `Conflict` die Rede, gilt der Status seines Quell-Items.
             Über das Quell-Abbild gleicht Snugshelf ohne die Quelle neu ab (IMPORT.md, D31, D40)
ImportRun (Id, ImportSourceId, JobId, Trigger=Manual|Schedule|HistorySync, DryRun, Status, StartedAt, FinishedAt?, Report JSON)
ArrInstance (Id, Kind=Sonarr|Radarr, Name, BaseUrl, ApiKeyEncrypted, PathMappings JSON,
             RemoveEntryAfterDelete, WebhookSecretHash)
```

`PathMappings` sind JSON, weil nie danach gefiltert wird. Alles, wonach gefiltert wird, ist eine eigene Tabelle (Modell-Regel in [DATABASE.md](DATABASE.md)).

**Betrieb, Auth und Lösch-Regeln**

```
Job (Id, Kind, State=Queued|WaitingForApproval|Running|Succeeded|Failed|Interrupted, TargetType?, TargetId?, Parameters JSON, CreatedAt, Progress, StartedAt?, FinishedAt?, Error?, Result JSON?)
             **M1 Welle 0 (D62):** `Progress` 0 bis 1 (gedrosselt: SSE `job` höchstens je Sekunde, DB alle 5 s und am Ende), `Error` = stabiler Code (`jobs.no_handler`, `jobs.shutdown`, `jobs.restarted` aus Startschritt 10, `jobs.unexpected_error` oder der Code des Handlers). Höchstens 4 Jobs zugleich, fest. `Parameters` erscheinen in keiner API.
             **`Result` (D65, M1 Welle 0b):** Zähler des Laufs als JSON-Objekt (`{"admin-notices": 12}`, Schlüssel kebab-case oder `<modul>.<zähler>`, höchstens 100), gemeldet über `IJobContext.SetResult` (der letzte Aufruf gilt), geschrieben mit dem Endzustand, auch bei `Failed`/`Interrupted`. Erscheint in `/jobs` und im SSE `job`. Ins Log schreibt der Handler zusätzlich selbst.
             `TargetType`/`TargetId` sind die gefilterte Spalte (z. B. `Library`/Id für `scan` und `library-delete`, `Item`/Id für `item-purge` und `metadata-refresh`), gefiltert wird nie im JSON.
             `Parameters` hält alles, was der Job zum Wiederaufnehmen braucht (Item-Liste von `import-rematch`, Ergebnis einer manuellen Zuordnung, Teil-Scan-Ordner).
             Partieller Unique-Index `(Kind, TargetType, TargetId)` für `State IN (Queued, WaitingForApproval, Running)` bei `library-delete` und `item-purge`:
             Ein zweiter Auftrag desselben Ziels legt keinen Job an und antwortet mit der `jobId` des vorhandenen (bei `library-delete` bleibt es bei 409 `library.deleting`).
             Bei `scan` gilt der Index nur für `Queued` (D62): Ein Auftrag während eines laufenden Scans legt einen wartenden an, weitere werden in ihn zusammengeführt (Ordner vereinigt, Voll-Scan gewinnt).
             `WaitingForApproval`: angehaltener `cleanup-run` (`CleanupRun.PausedReason`). Der Scheduler nimmt diesen Zustand nie auf, nur `POST /cleanup/runs/{id}/approve` setzt ihn auf `Queued`. `Queued`-Jobs liest der Scheduler nach einem Neustart wieder ein (ARCHITECTURE §9 Startreihenfolge).
             `metadata-refresh` und `import-rematch` in `Interrupted` stellt der Start mit denselben `Parameters` neu ein. Hat sie der Nachlauf eines Restores unterbrochen (`Error = db.restored`),
             verwirft er sie, ein ausstehender Wechsel der Episodenordnung wird dann per `AdminNotice` gemeldet
             `Kind` (vollständig, neue kommen hierher): `scan` (`POST /libraries/{id}/scan`, Zeitplan), `metadata-refresh` (`POST /items/{id}/refresh`),
             `cleanup-run` (Zeitplan), `import-run` (`POST /import/runs`, Zeitplan), `import-rematch` (`ItemIdentityChanged`, `PUT`/`DELETE …/match`, Sammel-Route `POST …/items/match`),
             `rebuild-playcounts`, `cleanup-import-orphans` (nächtlich), `backup` (nächtlich, vor jeder Migration), `db-maintenance` (`IDatabaseMaintenance`),
             `trash-purge` (nächtlich nach `Cleanup:TrashRetentionDays` oder für einen Eintrag per `DELETE /cleanup/trash/{id}`, `IJobLock` `trash`), `import-purge` (`DELETE /import/sources/{id}?purge=true`, baut `PlayCount` neu auf), `item-purge` (`DELETE /items/{id}?purge=true`, D53), `library-delete` (`DELETE /libraries/{id}`, D53),
             `housekeeping` (nächtlich, Job im Host `Snugshelf.Server`, ARCHITECTURE §3, **Aufbewahrung, vollständig**): beendete Sessions nach `Playback:SessionRetentionDays`, `SecurityAudit` nach `Audit:RetentionDays`, IP-Kürzung nach `Audit:IpTruncateDays`, `CleanupAuditEntry`, beendete `CleanupRun`s und `TrashEntry` mit `PurgedAt` oder `RestoredAt` nach `Cleanup:AuditRetentionDays`, `RefreshToken` erst nach ihrem `ExpiresAt` (auch ersetzte und widerrufene: die Reuse-Erkennung braucht die Zeile eines älteren Tokens, um die Familie zu widerrufen, D29; bei 20 Devices sind das rund 170.000 Zeilen, die Zahl wächst linear mit den Devices. Tragbar ist das nur mit den Indexen `RefreshToken(Hash)` unique und `RefreshToken(FamilyId)`, gemessen wird der Refresh-Pfad im Benchmark von M1 mit 1 Mio. Zeilen), abgelaufene oder eingelöste `PasswordResetCode`, `Invitation` und `DeviceCode` nach 30 Tagen (fest), beendete `Job`-Zeilen und `ImportRun`s samt Bericht nach `Jobs:RetentionDays` (der jüngste Lauf je Quelle, jeder Lauf mit offener Baseline-Bestätigung und der jüngste `library-delete` je Bibliothek mit `DeletingAt` bleiben (D66, sonst setzte `LibraryDeleteRecovery` nach einem gescheiterten Batch oder Restore von selbst fort, D53), `CleanupRun.JobId` und `ImportRun.JobId` → `SET NULL`), bestätigte `AdminNotice`s nach 90 Tagen (fest), `MediaVersion` mit `RemovedAt`, auf die keine Session und kein Kandidat mehr zeigt, `Device`-Zeilen ohne gültiges `RefreshToken` und ohne `ApiKey`, deren `LastSeenAt` älter als `Auth:RefreshDays` ist und auf die keine Session mehr zeigt (ihre Access-Tokens sind dann längst abgelaufen), `CleanupCandidate` in Endzuständen (`DELETED`, `RELEASED`, `KEPT`, `FAILED`) samt `CleanupCandidateRule` nach `Cleanup:AuditRetentionDays`, `KeepMark` mit `ExpiresAt` älter als 30 Tage (fest). Ein Wechsel der Episodenordnung läuft als
             `metadata-refresh`, danach `import-rematch` (D48). **Timer ohne Job-Zeile (D54)**, nicht auf der Aufgaben-Seite, ohne `IJobLock` und ohne
             `Interrupted`: `session-timeout` (minütlich, schließt idle Sessions), `key-rotation` (JWT/HMAC alle 90 Tage), `certificate-check` (eigenes TLS), `activity-flush` (minütlich, schreibt `LastActivityAt`/`LastSeenAt` aus dem Puffer, M0 T10).
             Ein Timer tut nur Kurzes und Wiederholbares, alles, was Dateien löscht oder lange läuft, ist ein `Job`.
             **Nächtliche Kette (D57):** „nächtlich“ heißt überall `Jobs:NightlyCron` (Standard 03:00 in `Server:TimeZone`). Die Jobs laufen nacheinander:
             `backup` → `housekeeping` → `trash-purge` → `cleanup-import-orphans` → `db-maintenance`. So hält das Archiv der Nacht den Stand vor dem endgültigen Löschen,
             und `pg_dump` läuft nicht neben `VACUUM`. Jedes Glied wird erst nach dem Ende des vorigen eingestellt (kein `Queued`-Vorrat), `Interrupted` zählt wie `Failed`.
             Nach einem Neustart läuft die Kette dieser Nacht nicht nach, sondern erst in der nächsten. Scheitert `backup`, setzen `housekeeping` und `trash-purge` in dieser Nacht aus (ein eigener Hinweis der Kette `nightly.housekeeping_skipped` nennt das, zählt die ausgesetzten Nächte in `Count` und steigt nach 7 auf Severity `Error`, D66; der Hinweis `backup.failed` des Backups bleibt davon unberührt),
             die beiden letzten Glieder laufen trotzdem. Die Kette ist eine feste Liste im Host, ein Glied ohne Handler (`trash-purge`, `cleanup-import-orphans` bis M3.5/M4) überspringt sie ohne Job-Zeile (D66). `import-purge` und `cleanup-import-orphans` laufen unter dem `IJobLock` jeder betroffenen Quelle
             (Reihenfolge wie beim Neuabgleich, IMPORT), also nie neben `import-run` oder `import-rematch` derselben Quelle.
             `cleanup-run` und `import-run` mit Zeitplan warten, solange `backup` läuft. Der Standard-Zeitplan der Lösch-Regeln ist 04:00, also nach der Kette.
             `POST /jobs` nimmt nur `rebuild-playcounts`, `cleanup-import-orphans`, `backup` und `db-maintenance` an, sonst 400 `jobs.kind_not_allowed`
SecurityAudit (Id, Kind, UserId?, ActorId?, Ip?, Detail JSON, At)                    Sicherheits-Audit (D51), `Kind` = Login|LoginFailed|RefreshReuse|ResetCodeCreated|ResetViaCli|ResetRedeemed|KeysRotated|RoleChanged|UserDisabled|UserEnabled|UserDeleted|PasswordChanged|LogoutAll|InviteCreated|InviteRedeemed|ApiKeyCreated|ApiKeyDeleted|DeviceRevoked|DeviceCodeApproved|SetupCompleted|DatabaseRestored|ItemPurged|LibraryDeleted|LibraryDeleteCancelled|LibraryAccessChanged|UserRestrictionsChanged|ArrWebhookSecretIssued. `LibraryAccessChanged` (D66, `PUT /users/{id}/libraries`, nur bei einer Änderung, `UserId` = Ziel, `ActorId` = Admin) mit `Detail.added`/`Detail.removed` (Bibliotheks-IDs). `UserRestrictionsChanged` (D66, Plan `m1-age`, `PATCH /users/{id}` mit `maxAge`/`unratedPolicy`) mit altem und neuem Wert in `Detail`, in derselben Transaktion wie die Änderung. `ArrWebhookSecretIssued` (M1, Anlegen oder Neusetzen des Webhook-Secrets einer *arr-Instanz, `ActorId` = Admin) mit `Detail.arrInstanceId` und `Detail.renewed`, nie mit dem Secret. `ItemPurged` und `LibraryDeleted` (D53, vom Kern bei harter Löschung, `ActorId` = Admin) in `Detail`: `ItemPurged` mit Id, Titel und den Zählern der Teilnehmer, `LibraryDeleted` mit Id, Name und Zahl der Items. Jede neue Stelle, die die `TokenGeneration` erhöht oder Zugang gewährt, braucht einen `Kind`. `KeysRotated` mit `Detail.source=api|cli|timer`. `DatabaseRestored` (D52, vom Nachlauf des Restores, `Ip` leer) mit `Detail.archivedAt`, `Detail.loginsRevoked` und `Detail.preRestoreArchive`. `LoginFailed` wird je (User bzw. versuchter Name, IP) und Stunde zu einer Zeile mit `Detail.count` zusammengefasst. `Detail` enthält nie Namen oder Mails von Usern, nur `UserId`/`ActorId` bzw. nach dem Löschen ein Pseudonym (HMAC mit Zweck `audit`, D37, vorhandene Zeilen in `Detail.subject` für `UserId` und in `Detail.actor` für `ActorId`). Einzige Ausnahme ist der versuchte Name bei `LoginFailed` ohne passenden User, er wird nach `Audit:IpTruncateDays` mit der IP entfernt. `Ip` fehlt beim CLI, Aufbewahrung `Audit:RetentionDays`, IPs gekürzt nach `Audit:IpTruncateDays` (§11). **M0 T10:** Index auf `At`, `Detail` als JSON-Text. Die offene `LoginFailed`-Zeile der laufenden Stunde merkt sich der Server im Speicher (eine Instanz, D26), nach einem Neustart beginnt eine neue Zeile. `Detail.reason` = `credentials` oder `disabled`
Invitation (Id, CodeHash, CreatedAt, ExpiresAt, UsedAt?, CreatedBy?, Role, IsGuest, MaxAge?, LibraryIds JSON)   Voreinstellungen des neuen Users. Eine inzwischen gelöschte Bibliothek übergeht die Annahme (mit Log-Eintrag)
PasswordResetCode (Id, UserId, CodeHash, CreatedAt, ExpiresAt, UsedAt?)   `CodeHash` unique. Tabellen `Invitation` und `PasswordResetCode` seit M0 T10, Anlegen und Einlösen seit T11 (ein neuer Reset-Code löscht die nicht eingelösten älteren des Users; `Invitation.MaxAge` und `LibraryIds` übernimmt die Annahme erst, wenn es die Felder am User gibt, M1)
             **FKs (M0 T10, D57, ARCHITECTURE §7):** `Device.UserId`, `RefreshToken.DeviceId` und `PasswordResetCode.UserId` `CASCADE`, `SecurityAudit.UserId`/`ActorId` und `Invitation.CreatedBy` `SET NULL`. `AdminNotice.AcknowledgedBy` bewusst ohne FK (unter SQLite hätte das Nachrüsten die Tabelle außerhalb einer Transaktion neu gebaut), das Löschen eines Users setzt ihn selbst auf `null` (seit T11 im Löschschritt für `AdminNotice`)
ApiKey (Id, UserId, DeviceId, Name, Hash, UserTokenGeneration, CreatedAt, LastUsedAt?)   ab M5. Jeder Key ist ein eigenes Device (`Platform=api-key`): Wiedergabe, eine Session pro Device und Limits gelten wie bei einer App.
            Jede Erhöhung der `TokenGeneration` des Users (ARCHITECTURE §7) macht den Key ungültig (D33)
DeviceCode (Id, DeviceCodeHash, UserCodeHash, DeviceName, ExpiresAt, ApprovedBy?)   ab M5, RFC 8628: das Gerät fragt mit dem Device-Code, der User tippt den User-Code; ApprovedBy = User des Geräts
CleanupRule (…)                                              Felder siehe [DELETION_RULES.md](DELETION_RULES.md)
CleanupRuleLibrary (RuleId, LibraryId)
CleanupRuleUser (RuleId, UserId, Mode=Include|Exclude)       Explicit: feste Zählmenge. Automatic: `Exclude` nimmt aus, `Include` zählt immer, auch inaktiv, aber nur für Items, die er sehen darf, gesperrt nie (D27)
CleanupRun (Id, JobId, StartedAt, FinishedAt?, State, PausedReason?)       `PausedReason=Limits|Restore`. `Limits`: `MaxItemsPerRun`/`MaxBytesPerRun` überschritten, `approve` setzt den Lauf fort. `Restore`: vom Nachlauf eines Restores angehalten (D52), `approve` wertet neu aus. Der Job steht solange in `WaitingForApproval`. Solange ein Lauf angehalten ist, startet kein weiterer
CleanupCandidate (Id, ItemId, MediaVersionId?, State, DeleteAt, Action, Step, FilesDeleted JSON, LastError?)
CleanupCandidateRule (CandidateId, RuleId)
CleanupAuditEntry (Id, CandidateId?, RunId?, Action, Bytes, Actor, At, Detail JSON)   Lösch-Audit, Aufbewahrung `Cleanup:AuditRetentionDays`, `CandidateId`/`RunId` → `SET NULL`, auch Behalten-Markierungen beim Löschen eines Users (`Action=KeepRemoved|KeepTransferred`, D51), `Detail` nur mit Pseudonym (D37)
TrashEntry (Id, LibraryFolderId, OriginalPath, TrashPath, Size, DeletedAt, RestoredAt?, PurgedAt?)
snugshelf_restore_pending (State, ArchivedAt, KeepLogins, PreRestoreArchive?, CreatedAt)   Restore-Marke (D52), höchstens eine Zeile, **außerhalb des EF-Modells** (Raw SQL in der Provider-Schicht), nie in einem Archiv. `State=InProgress|Ready`: `InProgress` vor dem Einspielen, `Ready` nach dem Abgleich mit dem Manifest. Mit `Ready` vom ersten Start nach der Migration abgearbeitet und gelöscht, bei `InProgress` bricht der Start ab
```

**Wiedergabe-Historie (D22):** Jede Wiedergabe ist ein `PlayEvent`, egal ob sie aus einer eigenen Session, einem Import oder einer manuellen Markierung stammt. `UserItemState.PlayCount` und `LastPlayedAt` werden aus den PlayEvents und den Import-Offsets abgeleitet (D28, D31 unten). Lösch-Regeln lesen `lastPlayed`/`watched` nur aus `UserItemState`/`PlayEvent`, nie aus `PlaybackSession`. `ImportSourceItem` mit `Status=Unmatched` (`ItemId = null`) merkt sich ungematchte Quell-Items für den nächsten Lauf und den Neuabgleich.

**Was ein `PlayEvent` ist (D28):** eine Wiedergabe, die die Gesehen-Schwelle erreicht hat, oder ein importierter View.
- **Session:** Das Event entsteht, sobald eine Session die Schwelle überschreitet (Fortschritt von < Schwelle auf ≥ Schwelle), höchstens eins pro Session. Ein Stop ist dafür nicht nötig, ein geschlossener Tab verliert das Play also nicht. Wer ab 92 % fortsetzt, überschreitet die Schwelle nicht erneut. Ein Seek über die Schwelle zählt auch (wie Plex, z. B. Sprung in den Abspann). `PlayEvent` und `Watched` werden sofort geschrieben, am Fortschrittspuffer vorbei. Spielt derselbe User dasselbe Item auf zwei Devices, laufen zwei Sessions, jede darf ihr Event erzeugen, beim Fortschritt gewinnt der letzte Schreiber (D30). Anspielen ab `Playback:ResumeMinSeconds` (2 min) setzt nur `UserItemState.LastPlayedAt`, nicht `PlayCount`.
- **Manual:** entsteht nur beim Übergang ungesehen → gesehen (`PUT /items/{id}/state`, `PlayedAt` = jetzt). Der Übergang zurück löscht das letzte `Manual`-Event des Users, Session- und Import-Events bleiben.
- **Import:** `SourceKey` ist die ID des Historie-Eintrags der Quelle (Plex: `historyKey`), `SourceItemKey` die ID des Quell-Items (Plex: `ratingKey`), also derselbe Schlüssel wie im `ImportSourceItem`. Hat die Quelle keine, gilt der synthetische Schlüssel `{itemKey}:{playedAt}`. `PlayedAt` wird auf ganze Sekunden normalisiert (Postgres speichert µs, SQLite Ticks, Plex Sekunden).
- **Schlüssel:** unique `(ImportSourceId, UserId, SourceKey)` für Import-Events, unique `(PlaybackSessionId)` für Session-Events (beides partielle Indexe bzw. NULL-distinct in beiden Providern). Ein Provider-Test spielt dasselbe Play zweimal ein.
- **`PlayCount` (D31):** `UserItemState.PlayCount` = Anzahl der PlayEvents + Summe der `ImportRecord.ImportedPlayOffset` des Users für das Item. Der Offset (je `ImportRecord`) = `max(0, Quell-playCount − Anzahl der Import-Events dieser Quelle mit diesem `SourceItemKey` für den User, die am Item seines Quell-Items hängen)` und wird bei jedem Import neu berechnet. Gezählt wird je Quell-Item, nicht je Snugshelf-Item: Matchen zwei Quell-Items auf ein Item (z. B. zwei Plex-Bibliotheken 1080p und 4K), rechnet jeder Record nur seine eigenen Events ab. Nur Records mit `Status=Matched` haben einen Offset, sonst ist er 0. Bekommt ein Item externe IDs oder ändern sie sich (Fix-Match, Refresh, NFO, Metadaten-Editor, Scan, erstes Match eines neuen oder reaktivierten Items: `ItemIdentityChanged`), gleicht Snugshelf die Quell-Items des Items und die passenden `Unmatched`- und `Conflict`-Quell-Items der Quell-Bibliotheken, die auf seine Bibliothek abgebildet sind, lokal neu ab (Job `import-rematch`, ohne Quell-Items mit `MatchedBy=Manual`, D49), hängt Events und Offsets um oder parkt sie und baut `UserItemState` des alten und des neuen Items neu auf. Wird ein Quell-Item `Matched`, ziehen seine geparkten Events mit (IMPORT.md, D31). Er fängt Quellen ab, deren `playCount` größer ist als ihre Historie. `PlayCount` ist ein Cache und lässt sich jederzeit aus Events und Offsets neu aufbauen. Neu aufgebaut wird nach jedem Import-Lauf für die betroffenen Items, nach einem Neuabgleich und im Notfall per `snugshelf db rebuild-playcounts`. Das CLI läuft nur bei gestopptem Server (Start-Lock wie bei `keys rotate`), im Betrieb gibt es denselben Neuaufbau als Admin-Job (`POST /jobs` mit `kind=rebuild-playcounts`). Nach `ReactivatedAt` zählt die Lösch-Bedingung `playCount` nur Events danach, ohne Offset. Bekannte Grenze: Melden zwei Quellen dieselben Plays (z. B. Plex und Tautulli desselben Servers), zählen sie doppelt.
- `LastPlayedAt` = Maximum aus dem letzten PlayEvent und dem letzten Anspielen ab `Playback:ResumeMinSeconds`.

**Bibliothek und *arr (D20):** Einer Bibliothek ist **höchstens eine** *arr-Instanz zugeordnet (`Library.ArrInstanceId`). Die Instanzen werden separat unter Integrationen angelegt. Wer z. B. 1080p und 4K in getrennten Instanzen führt, legt dafür getrennte Bibliotheken an.

**Altersfreigabe:** `Item.AgeRating` ist eine normalisierte Mindestaltersstufe (0/6/12/16/18). Sie entsteht aus dem Rohwert `ContentRating` („FSK 12“, „PG-13“, „TV-MA“) über eine Tabelle je Land, das Land ist pro Bibliothek einstellbar. Staffeln und Episoden erben die Stufe der Serie, wenn sie keine eigene haben. `User.MaxAge` begrenzt, was ein User sieht. Items ohne Freigabe behandelt `UnratedPolicy` (zeigen/verbergen, Standard: verbergen, sobald `MaxAge` gesetzt ist). Die wirksame Stufe steht materialisiert in `Item.EffectiveAgeRating` (eigene oder geerbte): Der Scan setzt sie für neue Kinder (`LibraryScanner`), der Match und der Refresh (`MetadataRefresher`, samt Nachkommen einer Serie) und `PATCH /items/{id}` mit `contentRating` rechnen sie neu, ein Wechsel von `Library.RatingCountry` stellt einen `metadata-refresh` der Bibliothek ein (D66: `ContentRating` ist schon der Rohwert des alten Landes, eine lokale Neuberechnung ergäbe meist keine Stufe), damit der Filter nicht zwei Ebenen hochjoinen muss. Gefiltert wird zentral in einem Filter `db.VisibleItemsFor(ItemViewer)` (`Data/Items/VisibleItems`, Bibliothekszugriff + Altersfreigabe, Admins ohne beides, nie entfernte Items oder Bibliotheken im Löschen), im Speicher dieselbe Regel als `ItemViewer.CanSee` mit der Sicht je User aus `IItemVisibilityCache` (M1 Welle 2.0). Alles, was einem User antwortet, nutzt ihn. Ein Architekturtest (`ItemVisibilityTests`, §10) erlaubt direkte Lesezugriffe auf `Item` nur diesen Klassen: der Filter selbst, `ItemPurger` (harte Löschung), `LibraryScanner` (Scan), `MetadataRefresher` und `MetadataRefreshJobHandler` (Refresh, Match), `ItemService` (Admin-Sicht von `/items`, die User-Sicht ab M2 über den Filter), `LibraryService` (Admin: Bibliotheken verwalten).

**Entfernte Items:** Items werden nie hart gelöscht. Fehlt die Datei endgültig oder hat eine Lösch-Regel sie entfernt, wird `RemovedAt` gesetzt, und die Wiedergabe-Historie bleibt. Ein späterer Scan mit derselben externen ID (z. B. weil *arr den Film neu lädt) reaktiviert das Item samt Historie und setzt `ReactivatedAt`. Lösch-Bedingungen rechnen dann `addedDaysAgo` ab `max(AddedAt, ReactivatedAt)`, und `lastPlayed`/`watched`/`playCount` zählen nur Events nach `ReactivatedAt` (`watched` nur, wenn `WatchedChangedAt > ReactivatedAt`, `LastPlayedAt` nur, wenn > `ReactivatedAt`). Die ältere Historie bleibt für Anzeige und Statistik. Sonst träfe ein bewusst neu geladener Film sofort wieder dieselbe Regel. Hart löschen kann nur ein Admin, und nur ein Item mit `RemovedAt` (`DELETE /items/{id}?purge=true`, `IItemPurger`, D53). **Bewusste Ausnahme:** `DELETE /libraries/{id}` entfernt Items samt Historie hart (§5, Job `library-delete`), die UI verlangt dafür eine Bestätigung.

**Indexe für die heißen Pfade:** `Item(LibraryId, Kind, SortTitle)`, `Item(ParentId, IndexNumber)`, `UserItemState(UserId, LastPlayedAt)`, `UserItemState(ItemId, Watched)`, `PlayEvent(ItemId, PlayedAt)`, `PlayEvent(UserId, ItemId, PlayedAt)`, `PlayEvent(ImportSourceId, SourceItemKey, UserId)` (Mitziehen geparkter Events über alle User, Offset, Aufräum-Job; kein FK auf `ImportSourceItem`, weil gematchte Events ein `purge` überleben), `ImportSourceItem(ImportSourceId, Status)`, `ImportSourceItem(ImportSourceId, SourcePath)`, `ImportSourceItem(ItemId)`, `ImportSourceItemKey(Provider, Value)` (Neuabgleich, D40), `MediaFile(Path)` unique, `RefreshToken(Hash)` unique (Refresh), `RefreshToken(FamilyId)` (Widerruf der Familie, D29).

**Bewertungen:** `Item.Rating` und `UserItemState.Rating` sind auf 0–100 normalisiert. Import und Metadaten-Provider rechnen ihre Skala um (TMDB 0–10, Plex 0–10), damit `rating < 50` überall dasselbe heißt.

**Migrationsreihenfolge:** `PlayEvent` entsteht in M2 (für `Manual`, Gesehen/Ungesehen) ohne FK auf `PlaybackSession` und `ImportSource`. `PlaybackSessionId` samt FK kommt mit M3, `ImportSourceId` samt FK und Import-Index, `ImportSourceItem` samt `ImportSourceItemKey` (D40) und `PlayEvent.ItemId` nullbar (CHECK: nur bei `Origin=Import`) kommen mit der M3.5-Migration.

**Fortschritt ist generisch.** Bei Zeit-Medien zählt `PositionTicks`, bei Büchern und Comics ein `Locator` (Seite oder EPUB-CFI). So passt dasselbe Endpunkt-Paar zu jedem Typ.

**IDs:** GUIDv7 (zeitlich sortierbar). Das ist gut für Pagination und Delta-Sync.

