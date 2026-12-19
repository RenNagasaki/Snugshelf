> German version, snapshot of 2026-11-30. The English [DELETION_RULES.md](DELETION_RULES.md) is the source.

# Automatische Löschung: Regeln und Ausnahmen

> Teil von [../ARCHITECTURE.md](../ARCHITECTURE.md). Modul `Snugshelf.Cleanup`. Ziel: der Funktionsumfang von Maintainerr, mit klaren Regeln und ohne Überraschungen.

## Grundsätze

1. **Nichts wird gelöscht, ohne vorher angekündigt zu sein.** Jeder Kandidat durchläuft eine **Schonfrist**. Währenddessen ist er für alle sichtbar und lässt sich behalten.
2. **Jede Regel hat eine Vorschau** („Diese Regel würde jetzt 37 Items / 412 GB treffen") mit der Liste der Items, bevor sie scharf geschaltet wird.
3. **Ausnahmen schlagen Regeln.** Eine Behalten-Markierung verhindert die Löschung immer.
4. **Alles wird protokolliert.** Wer, was, wann, welche Regel, wie viele Bytes. Dazu kommt optional ein Papierkorb.
5. **Keine Historien-Regel ohne Historie (D19).** Regeln, die Historie auswerten (`lastPlayed*`, `watched*`, `playCount`), lassen sich in einer Bibliothek erst scharf schalten, wenn `Library.HistoryBaselineAt` gesetzt ist. Das passiert durch einen abgeschlossenen Import für diese Bibliothek oder durch eine ausdrückliche Admin-Bestätigung „es gibt keine Vor-Historie“. Bis dahin laufen solche Regeln nur im DryRun.

## Regel-Aufbau

```
CleanupRule
  Id, Name, Enabled, Bibliotheken (Tabelle CleanupRuleLibrary)
  UserSet:      Automatic | Explicit   (Zählmenge für watchedBy, D27; Auswahl bzw. Ausschlüsse in CleanupRuleUser)
  ExcludeGuests: bool (Standard true)  (Gäste zählen nicht zur Zählmenge)
  ActivePlaybackDays: Standard 7   (Ausnahme „Aktiv in Wiedergabe“)
  Scope:        Movie | Show | Season | Episode | MediaVersion   (was eine Einheit ist; MediaVersion nur unter Movie/Episode)
  Conditions:   Baum aus AND/OR-Gruppen von Bedingungen
  Action:       DeleteFiles | DeleteViaArr | MoveToTrash | NotifyOnly
  GraceDays:    z. B. 7
  Schedule:     Cron (Standard täglich 04:00, also nach der nächtlichen Kette ab Jobs:NightlyCron, in der Server-Zeitzone SNUGSHELF__Server__TimeZone)
  Limits:       MaxItemsPerRun, MaxBytesPerRun
  DryRun:       bool (Standard true bei neuen Regeln)
```

### Bedingungen (Phase 1)

| Feld | Operatoren | Beispiel |
|---|---|---|
| `addedDaysAgo` | `>`, `<` | hinzugefügt vor > 90 Tagen |
| `lastPlayedDaysAgo` (beliebiger User) | `>`, `<`, `never` | seit > 60 Tagen von niemandem gesehen. Quelle: `UserItemState.LastPlayedAt` (D28) |
| `watchedBy` | `allUsers`, `anyUser`, `noUser` | von allen Usern der Zählmenge gesehen. Bezieht sich immer auf die Zählmenge der Regel, einzelne User wählt man über `UserSet: Explicit` |
| `watchedDaysAgo` | `>` | seit dem Gesehen-Zeitpunkt > 14 Tage. Zählt ab dem **spätesten** Gesehen-Zeitpunkt der User, die die `watchedBy`-Bedingung erfüllen (ohne `watchedBy`: aller User der Zählmenge) |
| `playCount` | `=`, `<`, `>` | `UserItemState.PlayCount` (D31), nach `ReactivatedAt` nur Events danach |
| `rating` (TMDB/User) | `<`, `>` | Skala 0–100 ([DATA_MODEL.md](DATA_MODEL.md)) |
| `releaseYear` | `<`, `>` | |
| `resolution` / `sizeGb` | `=`, `>` | 4K-Version > 40 GB (mit Scope `MediaVersion` wird nur diese Version gelöscht) |
| `hasNewerVersion` | bool | es gibt eine bessere Version (Duplikate) |
| `diskFreePercent` (Bibliotheks-Volume) | `<` | **Auslöser**: Regel läuft nur, wenn weniger als 10 % frei |
| `genre`, `tag`, `collection` | `in`, `notIn` | |
| `inArrMonitored` | bool | bei Sonarr/Radarr noch überwacht |

Nach einer Reaktivierung (`Item.ReactivatedAt`) zählen `addedDaysAgo` ab `max(AddedAt, ReactivatedAt)` und Historien-Bedingungen nur Events danach: `watched` nur, wenn `WatchedChangedAt > ReactivatedAt`, `LastPlayedAt` nur, wenn > `ReactivatedAt` ([DATA_MODEL.md](DATA_MODEL.md)).

Bei Scope `Show` oder `Season` werden die Kinder aggregiert. Beispiel: „Staffel gilt als gesehen, wenn alle Episoden gesehen sind." `lastPlayed` wird dann zum Maximum der Kinder. Bei der Aggregation zählen für jeden User nur die Kinder, die er sehen darf (`VisibleItemsFor`). Sieht er keines, fällt er für diesen Kandidaten aus der Zählmenge (D27).

**„Alle User“ (D27).** Jede Regel legt ihre **Zählmenge** fest:
- **Automatisch** (Standard): alle aktiven User mit Zugriff auf die Bibliothek, außer Gästen (`ExcludeGuests`, Standard an) und per `CleanupRuleUser` (`Exclude`) ausgeschlossenen. User mit `Include` zählen immer, auch wenn sie inaktiv oder Gäste sind (gesperrte nie, und nur für Items, die sie sehen dürfen, siehe „Je Item“). **Aktiv** = nicht gesperrt und `User.LastActivityAt` in den letzten `Cleanup:ActiveUserDays` (global, Standard 90). `LastActivityAt` ist das Maximum aus Login, Token-Refresh, eigenem Fortschritt und PlayEvents jeder Herkunft, also auch importierten. Geschrieben wird es über den Fortschrittspuffer höchstens einmal pro Stunde. Zusätzlich gilt jeder User mit einer `ImportAccountMap`-Zuordnung zu einer Quelle mit `ParallelMode`, die der Bibliothek über `ImportSourceLibrary` zugeordnet ist, **immer** als aktiv, weil er womöglich nur im anderen Server schaut. Ohne diese Regel fiele ein Plex-only-User nach `Cleanup:ActiveUserDays` still heraus, und Filme würden gelöscht, die er nie gesehen hat. Dafür blockiert ein zugeordneter User, der nirgends mehr schaut, `allUsers` dauerhaft. Abhilfe: Zuordnung entfernen oder feste Auswahl. Gesperrte User zählen nie, auch nicht im `ParallelMode`. `ExcludeGuests` und `Exclude` gelten vor der ParallelMode-Regel. Die Vorschau nennt je Item die User der Zählmenge, die es noch nicht gesehen haben („wartet auf: Anna, Ben“), so sieht der Admin, wer `allUsers` blockiert.
- **Feste Auswahl:** eine ausdrücklich gewählte User-Liste. Die Aktivitätsregel greift dann nicht. Gesperrte oder gelöschte User fallen heraus, die Regel geht dann zurück in den DryRun und erzeugt einen Admin-Hinweis (beim Löschen sofort, eine Sperre erkennt der nächste Lauf).

**Je Item:** Die Zählmenge eines Items besteht nur aus den Usern der Regel-Zählmenge, für die das Item in `VisibleItemsFor` liegt (Bibliothekszugriff und Altersfreigabe, [DATA_MODEL.md](DATA_MODEL.md)). Das gilt auch für `Include` und die feste Auswahl. `Include` hebt nur die Aktivitätsgrenze auf, nicht die Sichtbarkeit. Ein Kinderkonto mit `MaxAge=12` blockiert also keinen FSK-18-Film, und bei Regeln über mehrere Bibliotheken zählt jeder User nur in denen, auf die er Zugriff hat. Bei Scope `Show`/`Season` entscheidet die Sichtbarkeit des Kandidaten selbst (`EffectiveAgeRating`). Die Vorschau („wartet auf“) nennt nur diese User (D27).

**Leere Menge:** Bleibt kein User übrig (auch je Item), ist `watchedBy allUsers` **falsch**, nicht „trivial wahr“ (Testfall).

**Scope `MediaVersion`:** Bedingungen wie `resolution`, `sizeGb` und `hasNewerVersion` beziehen sich auf eine einzelne Version. Gelöscht werden nur deren Dateien, das Item bleibt mit den übrigen Versionen. Bei `DeleteViaArr` muss die Version die Datei sein, die die *arr-Instanz der Bibliothek kennt (Pfadabgleich), sonst `FAILED`.

## Ausnahmen (Behalten)

| Art | Wer | Wirkung |
|---|---|---|
| **Behalten-Markierung** am Item | jeder User, der das Item sehen darf (Bibliothekszugriff + Altersfreigabe, `VisibleItemsFor`) | auf Film, Serie, Staffel oder Episode. Gilt für **das Item und alle Kinder**. Optional mit Ablaufdatum („bis 31.03.") und Notiz |
| **Admin-Schutz** (UI „Geschützt“) | nur Admin | Behalten-Markierung mit `Locked`, höchstens einer je Item, darf nur ein Admin entfernen (`DELETE /items/{id}/keep?locked=true`) |
| **Tag / Collection-Ausschluss** | Admin, in der Regel | z. B. Tag `archiv` wird nie gelöscht |
| **Laufende Serie** | Regeloption | Serien mit `Item.SeriesStatus = continuing` ausnehmen (aus TMDB, D106) |
| **Aktiv in Wiedergabe** | automatisch | Items mit aktiver Session (D30, nur `ActiveSession.State = Active` aus `IActiveSessions`, ruhende nicht) oder Fortschritt in den letzten `ActivePlaybackDays` (Regel-Einstellung, Standard 7) werden übersprungen |

Pro User lässt sich ein Kontingent für Behalten-Markierungen festlegen (`User.MaxKeepMarks`), damit nicht alles markiert wird. Ist es erreicht, antwortet die API mit 409 `keep.quota_exceeded`. Gäste bekommen beim Anlegen 20 (aktive Markierungen ohne `Locked`), andere User bleiben leer (unbegrenzt, D39, D106 (9)), änderbar per `PATCH /users/{id}`. Der Hilfetext im UI sagt: „0 = unbegrenzt, Behalten verbieten geht nicht.“ Die Ausnahmen-Übersicht im Admin (`GET /cleanup/keeps`) zeigt, wer was behält. Wird ein User gelöscht, verschwinden seine Markierungen mit Audit-Eintrag (`CleanupAuditEntry`, `KeepRemoved`, D51). Ist er gesperrt, zählen sie nicht mehr ([../ARCHITECTURE.md](../ARCHITECTURE.md) §7 User-Lebenszyklus). **Der Admin-Schutz (`Locked`) gehört dem Server, nicht dem Admin:** Er zählt auch, wenn sein Admin gesperrt ist. Beim Löschen des Admins bleibt er erhalten, `KeepMark.UserId` geht an den Systemuser `deleted`, und der Eintrag im Lösch-Audit (`KeepTransferred`) hält fest, dass er von einem gelöschten Admin stammt (Pseudonym, D37) und wer gelöscht hat. Entfernen kann ihn jeder Admin (D37).

## Lebenszyklus eines Kandidaten

```
 [Regellauf] ──trifft──▶ PENDING (Schonfrist läuft, DeleteAt = jetzt + GraceDays)
      │                    │  • Banner auf Detailseite + Hub „Bald gelöscht" + SSE-Event
      │                    │  • User klickt „Behalten" → KEPT (raus)
      │                    │  • Regel trifft beim nächsten Lauf nicht mehr (z. B. erneut geschaut) → RELEASED
      │                    ▼
      │                 DeleteAt erreicht + Regel trifft noch + keine Ausnahme
      │                    ▼
      │                 EXECUTING ──▶ DELETED (Audit) | FAILED (Fehler, Retry, Admin-Hinweis)
```

Die Ausführung prüft **unmittelbar vor dem Löschen erneut** Regel, Ausnahmen und aktive Sessions (D30). Die Liste von gestern wird also nicht blind abgearbeitet.

**EXECUTING ist ein Zustandsautomat pro Kandidat** mit gespeichertem Schritt (`Step`, `FilesDeleted`, Unmonitor erledigt, Eintrag entfernt). Jeder Schritt ist idempotent. Nach Abbruch (SIGTERM, Crash, *arr-Timeout) und beim Retry setzt die Ausführung beim gespeicherten Schritt fort. Erneut geprüft (D21, Ausnahmen, Regel) wird beim Fortsetzen nur, solange noch nichts gelöscht ist; danach läuft der Kandidat ohne Prüfung zu Ende (D108). Wirft eine Aktion dreimal, wird der Kandidat FAILED (`cleanup.candidate_failed`, D109). Der Unmonitor läuft auch nach einem Teil-Fehler, sobald mindestens eine Datei gelöscht ist, sonst lädt *arr sie neu. Beim Retry werden nur noch die übrigen Dateien abgeglichen: Fehlen genau die als `FilesDeleted` gespeicherten, gilt das nicht als Abweichung. Antwortet *arr auf eine geprüfte Datei-ID mit 404 (z. B. Upgrade dazwischen, neue ID), wird neu abgeglichen, nie blind fortgesetzt.

**Änderungen während eines Laufs:** Regeländerung, `arm` und `disarm` antworten bei belegtem Lauf-Lock (`IJobLock` `cleanup-run`) mit 409 `cleanup.run_in_progress`, die Ordner-Entfernung mit 409 `library.busy` (kein Warten im Request, D62, D106 (8)). Die Bibliothekslöschung wartet als Job `library-delete`, ebenso die harte Löschung `item-purge` (Lock-Reihenfolge in [DATA_MODEL.md](DATA_MODEL.md), D53). Der Lauf gibt den Lock nur zwischen zwei Kandidaten frei, ein laufender Kandidat wird also zu Ende geführt oder beim gespeicherten Schritt angehalten.

- **Ein Kandidat pro Item:** Treffen mehrere Regeln dasselbe Item, gibt es nur einen aktiven Kandidaten. Es gelten die längste Schonfrist und die sanfteste Aktion (`NotifyOnly` < `MoveToTrash` < `DeleteViaArr` < `DeleteFiles`). Der Kandidat nennt alle treffenden Regeln. `NotifyOnly` wird nie fällig (kein `DeleteAt` an Karte und Event), als sanfteste Aktion hält eine meldende Regel damit auch das Löschen durch eine andere Regel am selben Item auf. Trifft eine sanftere Regel nicht mehr und wird die Aktion dadurch härter, gilt sie als neu angekündigt: `DeleteAt` frühestens jetzt plus die längste Schonfrist der übrigen Regeln.
- **Ebenen (D106 (4)):** Eine Behalten-Markierung blockiert auch Kandidaten an Vorfahren (ein behaltenes Kind hält Staffel und Serie auf). Neben einem aktiven Kandidaten eines Vorfahren entsteht keiner an einem Nachkommen, ein neuer oberer verdrängt die unteren (`RELEASED`, Grund `superseded`).
- **Lauf je Regel (D106 (1), (2)):** Jede Regel läuft nach ihrem Zeitplan als eigener `cleanup-run`, ein angehaltener Lauf hält nur seine Regel an. Ein wegen Backup oder Scan zurückgestellter Termin wartet höchstens bis zum nächsten und fällt dann mit Hinweis `cleanup.schedule_skipped` aus (D112). Eine Regel im DryRun legt keine Kandidaten an, ihr Ergebnis steht nur im Lauf (Admins).
- **Regel geändert:** Ihre Zeile verschwindet von den PENDING-Kandidaten, ein Kandidat ohne andere scharfe Regel wird RELEASED, sonst gelten Schonfrist und Aktion der übrigen. Die Regel geht zurück in den DryRun und erzeugt nach dem Scharfschalten neue Kandidaten mit frischer Schonfrist.
- **Letzte Bibliothek gelöscht:** Eine Regel ohne Bibliothek geht in den DryRun, mit `AdminNotice` (D53).
- **FAILED** erzeugt einen Admin-Hinweis (`AdminNotice`, SSE-Event `notice`). Ebenso ein angehaltener Lauf und ein ausgelöstes Sicherheitsnetz. Automatisch wiederholt wird nur `cleanup.arr_unavailable` (D111). Sind alle Dateien gelöscht und fehlt nur der Unmonitor, endet der Kandidat DELETED und die offene Pflicht wird je Lauf nachgeholt (D110).

**Nach einem Restore (D52):** Das Archiv kennt keine Wiedergaben seit dem Archiv-Zeitpunkt, und seine Kandidaten und `TrashEntry`-Zeilen sind älter als das Dateisystem. Der Nachlauf des Restores ([../ARCHITECTURE.md](../ARCHITECTURE.md) §9) setzt deshalb jeden Kandidaten in `EXECUTING` auf `PENDING` zurück (nur `Step` wird zurückgesetzt, vor dem Löschen wird ohnehin erneut geprüft) und legt je Regel mit scharfen Kandidaten einen angehaltenen Lauf mit `PausedReason=Restore` an (Job `cleanup-run` in `WaitingForApproval`, den der Scheduler nie aufnimmt, auch nicht nach einem Neustart). Enthält das Archiv schon einen angehaltenen Lauf (z. B. `Limits`), bekommt dieser `PausedReason=Restore`, ein zweiter entsteht nicht (D105). `FilesDeleted` bleibt erhalten. Für offene Unmonitors (`ArrUnmonitorPending`, D106 (3)) stellt der Nachlauf sofort einen `cleanup-run` mit Trigger `UnmonitorOnly` ein, der nur den Unmonitor dieser Kandidaten ausführt, nichts auswertet und nichts löscht, auch während der Lauf angehalten ist. Sonst lüde *arr die Datei bis zur Freigabe neu. Scheitert er, holt der freigegebene Lauf den Schritt vor jeder neuen Auswertung nach (D105). Solange der Lauf einer Regel angehalten ist, startet für diese Regel kein weiterer, ihre Kandidaten werden also nicht gelöscht (D106 (1)). Regeln ohne Kandidaten bekommen keinen angehaltenen Lauf, sie legen erst nach dem Restore Kandidaten mit frischer Schonfrist an. Erst `POST /cleanup/runs/{id}/approve` gibt ihn frei (Job zurück auf `Queued`), dann wertet er neu aus. Das gilt nach jedem Restore, auch mit `--keep-logins`. Der Admin-Hinweis nennt den Archiv-Zeitpunkt, damit der Admin vorher einen Import nachziehen kann. `trash-purge` gleicht vor dem Leeren `TrashEntry` gegen `.snugshelf-trash` ab: Zeilen ohne Datei bekommen `PurgedAt`, Dateien ohne Zeile löscht er nie, sondern meldet sie per `AdminNotice`.

**Parallelbetrieb (D21):** Ist für die Bibliothek eine Import-Quelle mit `ParallelMode` aktiv, schauen User womöglich gerade im anderen Server. EXECUTING prüft deshalb zuerst, ob ein erfolgreicher Import jünger als `ImportSource.MaxImportAgeHours` (Standard 6) ist. Sonst läuft für die Kandidaten ein **inkrementeller Import** über `IHistorySync.SyncItemsAsync` (Core, Implementierung in `Import` mit derselben Merge-Logik wie der volle Import). Den Lock der Quelle holt der Lauf nie selbst: `IHistorySync` prüft das Alter, holt den Lock und wartet bis zu 30 min, wenn ein anderer Import-Lauf ihn hält. Der Lauf gibt vorher den Lauf-Lock frei (D106 (8)), ruft `SyncItemsAsync` einmal je Lauf mit allen fälligen Items, holt den Lauf-Lock wieder und liest Regeln und Kandidaten frisch; meldet die Quelle `Busy`, bleibt der Kandidat PENDING (Hinweis `cleanup.source_unreachable` je Quelle). Danach fragt Snugshelf die laufenden Sessions der Quelle ab (aktive Sessions im Ergebnis von `IHistorySync.SyncItemsAsync`, bei Plex `/status/sessions`). Ist die Quelle nicht erreichbar, bleibt der Kandidat PENDING und wird nicht gelöscht, dazu gibt es einen Admin-Hinweis. **Nicht erreichbar** heißt auch: Nicht jeder zugeordnete Account ließ sich lesen (z. B. Plex-Server antwortet, plex.tv für die Home-User nicht). Sind der Bibliothek mehrere Quellen mit `ParallelMode` zugeordnet, wird jede einzeln geprüft (mit ihrem eigenen `MaxImportAgeHours`), und jede muss erreichbar sein. Wer den alten Server abschaltet, schaltet `ParallelMode` ab. Erst dann entfällt die Prüfung.

## Aktionen

| Aktion | Verhalten |
|---|---|
| `NotifyOnly` | nur Kandidatenliste und Hinweis, nichts wird gelöscht |
| `MoveToTrash` | Dateien nach `<Bibliotheksordner der Datei>/.snugshelf-trash/<Datum>/…` verschieben, und zwar in den Ordner, in dem die Datei liegt (eine Bibliothek kann mehrere Ordner auf verschiedenen Platten haben). Verschoben wird nur per `rename`. Scheitert das mit EXDEV (z. B. zwei Bind-Mounts desselben Host-Volumes), gilt `FAILED`, es wird nie kopiert. Jede Verschiebung ist ein `TrashEntry`. Der Papierkorb wird nach `Cleanup:TrashRetentionDays` (Standard 30) geleert, lässt sich im UI wiederherstellen und einzeln sofort leeren. Auch das einzelne Leeren ist der Job `trash-purge` (D54, `202 { jobId }`). Wiederherstellen und `trash-purge` teilen sich den `IJobLock` `trash`: Läuft ein Leeren, antwortet das Wiederherstellen mit 409 `cleanup.trash_busy`, so wird nie eine Datei wiederhergestellt, die gerade gelöscht wird. Der Restore überschreibt nie: Liegt am Originalpfad inzwischen eine Datei (z. B. hat *arr neu geladen), antwortet er mit 409 `cleanup.trash_target_exists` und einem Hinweis. **Nicht wählbar** bei Regeln mit `diskFreePercent`-Auslöser, weil der Papierkorb keinen Platz freigibt |
| `DeleteFiles` | Dateien und leere Ordner löschen, ohne Missing-Frist. `RemovedAt` bekommt das Item, sobald keine Datei mehr übrig ist, bei Scope `MediaVersion` wird nur die Version entfernt (`MediaVersion.RemovedAt`, [../ARCHITECTURE.md](../ARCHITECTURE.md) §5). Die Wiedergabe-Historie bleibt erhalten |
| `DeleteViaArr` | Über die **Sonarr/Radarr-API** löschen und *unmonitoren*. So lädt *arr die Datei nicht sofort neu herunter. Zuständig ist die eine Instanz der Bibliothek (D20). Gelöscht wird immer auf Dateiebene, Ablauf und Prüfungen siehe Sicherheitsnetze. Danach Teil-Scan des Ordners. Fehlt die Datei dort wirklich, gilt sie sofort als entfernt (`RemovedAt` nach der Regel in §5), die Missing-Frist gilt für `FilesDeleted` nicht ([../ARCHITECTURE.md](../ARCHITECTURE.md) §5). **Standard für *arr-verwaltete Bibliotheken (D12)**, Snugshelf braucht dafür nur read-only-Zugriff |

**Wer schreibt nach dem Löschen (D106 (6)):** Kein Lauf schreibt `MediaFile`, `MediaVersion` oder `Item`. Jede Aktion meldet gelöschte oder verschobene Dateien (`FilesDeleted`) und stellt einen Teil-Scan mit diesen Datei-IDs ein. Der Scanner nimmt sie sofort als entfernt, auch ein schon laufender Scan und der Teil-Scan eines *arr-Webhooks (er liest sie aus der DB). Eine aus dem Papierkorb wiederhergestellte Datei hebt `RemovedAt` ohne `ReactivatedAt` auf (D106 (7)). Ist bei `DeleteViaArr` die erste Datei gelöscht, steht der Unmonitor in `ArrUnmonitorPending`, bis er gelungen ist, auch wenn der Kandidat danach RELEASED oder das Item hart gelöscht wird.

**Welche Aktion gilt standardmäßig?** Ist einer Bibliothek eine Sonarr/Radarr-Instanz zugeordnet (Bibliotheks-Einstellung), schlägt der Regel-Editor `DeleteViaArr` vor. `DeleteFiles` und `MoveToTrash` sind dort nur mit ausdrücklicher Warnung wählbar, weil *arr die Datei sonst neu lädt. Bibliotheken ohne *arr nutzen `MoveToTrash` als Vorschlag.

## Sicherheitsnetze (nicht abschaltbar)

- Es werden nur Pfade unterhalb der Bibliotheksordner gelöscht, kanonisch geprüft und ohne Symlinks.
- Selbst gelöschte Dateien werden als `FilesDeleted` vorgemerkt und zählen beim folgenden Scan nicht in den Massenverlust-Schutz.
- `MaxItemsPerRun` und `MaxBytesPerRun` werden eingehalten. Bei Überschreitung wird der Lauf angehalten (`PausedReason=Limits`, Job in `WaitingForApproval`) und verlangt eine Admin-Bestätigung. `approve` setzt ihn fort (bei `Restore` wertet er dagegen neu aus). `discard` verwirft ihn ohne Freigabe, die Kandidaten bleiben `PENDING` (D105).
- Fehlt beim Lauf ein Bibliotheksordner oder ist er leer, bricht der Lauf ab, auch im DryRun (Lauf `Failed`, Hinweis `cleanup.mount_missing` je Bibliothek mit den Ordnern). Ein neu angelegter, noch leerer Ordner blockiert gewollt, bis er Inhalt hat.
- Neue oder geänderte Regeln starten im **DryRun** und müssen bewusst scharf geschaltet werden.
- Ist der Mount read-only, lässt sich eine Regel mit `DeleteFiles` oder `MoveToTrash` nicht aktivieren (klare Meldung im UI). `DeleteViaArr` und `NotifyOnly` funktionieren mit read-only.
- `DeleteViaArr` ohne erreichbare oder passende *arr-Instanz (keine ID-Zuordnung) führt zu `FAILED` mit Admin-Hinweis, nie zum Rückfall auf direktes Löschen.

**Zusätzlich für `DeleteViaArr` (D20).** Hier löscht *arr, Snugshelf sieht den Pfad sonst nie. Endpunkte geprüft gegen die `openapi.json` von Sonarr und Radarr (API v3, Stand 2026-11-17):

1. **Abgleich vor dem Löschen:** Snugshelf holt die Datei-Einträge zum Ziel aus *arr (`GET /api/v3/moviefile?movieId=`, `GET /api/v3/episodefile?seriesId=`) und bildet deren `path` über das `PathMapping` der Instanz auf Snugshelf-Pfade ab. Jede zu löschende *arr-Datei muss einer `MediaFile` des Kandidaten entsprechen (Pfad **und** `size`) und unterhalb eines Bibliotheksordners liegen. Bei jeder Abweichung → `FAILED`, kein Löschen. So kann ein Fehl-Match (falsche TMDB/TVDB-ID) nie einen anderen Film löschen.
2. **Nur auf Dateiebene:** `DELETE /api/v3/moviefile/{id}` bzw. `/episodefile/{id}`, nur für die geprüften IDs. `DELETE /movie/{id}` oder `/series/{id}` mit `deleteFiles=true` ist verboten. Bei Sonarr löscht das die ganze Serie, auch wenn nur eine Staffel gemeint war.
3. **Danach unmonitoren, passend zum Scope:** Film: `monitored=false` per GET → ändern → `PUT /api/v3/movie/{id}`. Episode/Staffel: `PUT /api/v3/episode/monitor` (`episodeIds`, `monitored=false`). Bei Scope Staffel zusätzlich das Staffel-Flag per GET → ändern → `PUT /api/v3/series/{id}`, immer mit dem **vollständigen** `seasons`-Array (ein Teil-Array entfernt die übrigen Staffeln). Serie: Serie `monitored=false`. Scope `MediaVersion`: danach Film bzw. Episode unmonitoren, sonst lädt *arr die Version neu.
4. **Optional Eintrag entfernen** (`ArrInstance.RemoveEntryAfterDelete`, Standard aus, nur bei Scope Film/Serie): Erst wenn alle Dateien gelöscht sind, folgt `DELETE /movie/{id}?deleteFiles=false&addImportExclusion=true` (Radarr) bzw. `DELETE /series/{id}?deleteFiles=false&addImportListExclusion=true` (Sonarr). Bleibt der Eintrag stehen, legen Import-Listen ihn nicht neu an, weil er schon existiert, und er wird nicht geladen, weil er unmonitored ist. Belegt gegen den Quellcode (2026-11-25, `ImportListSyncService`, Radarr `develop` Commit `131bf15254`, Sonarr Branch `v5-develop`, am 2026-11-26 unverändert in `develop` Commit `03f822c782`): Radarr verwirft jeden Listeneintrag, dessen TMDB-ID schon in der DB steht („Rejected, Movie Exists in DB“), bevor er `Monitored` setzt. Sonarr verwirft ihn ebenso („Rejected, series exists in database“) und übernimmt nur die Tags der Liste an die Serie, `Monitored` bleibt unverändert. Wird der Eintrag dagegen entfernt, verhindert erst die Ausschlussliste das erneute Anlegen (beide prüfen `ImportListExclusion` vor dem Hinzufügen), deshalb immer mit `addImportExclusion`/`addImportListExclusion=true`. Unabhängig davon kann die *arr-Einstellung „Clean Library Level“ (`ListSyncLevel`) Einträge, die auf keiner Liste mehr stehen, unmonitoren oder entfernen (Radarr auch `removeAndDelete` mit Dateien). Das betrifft Snugshelf nicht, gehört aber in den Hinweis neben dem Schalter. Fragt ein User über Overseerr o. ä. neu an, wird er wieder monitored und geladen. Das ist gewollt.
5. `MaxItemsPerRun`/`MaxBytesPerRun` zählen die von *arr gemeldeten Bytes (`size`).

## UI

- **Admin › Lösch-Regeln:** Editor mit Bedingungsbaum, Live-Vorschau (Anzahl, GB, Liste), Verlauf der Läufe und Papierkorb. Vorschau gibt es nur für gespeicherte Regeln (`POST /cleanup/rules/{id}/preview`, ein ungespeicherter Entwurf geht als Body über die gespeicherte Regel): Eine neue Regel wird erst angelegt (immer im DryRun), dann in der Vorschau verfeinert.
- **Für alle User:** Hub „Bald gelöscht" auf Home, Badge „wird am 24.11. gelöscht" am Poster (die API liefert `deleteAt` als UTC, der Client formatiert lokal), Behalten-Knopf auf Detailseiten und eine eigene Liste „Meine Behalten-Markierungen".
- **Admin-Hinweise** ab M0 über `AdminNotice`. **Benachrichtigung** (später) über denselben Kanal: täglicher Digest per Mail, Discord-Webhook oder Push in den Apps.

## Tests (Pflicht, hohe Abdeckung)

Regelauswertung als reine Funktion `(Item-Snapshot, UserStates, KeepMarks, Now) → Match + Begründung`, tabellengetrieben getestet. Integrationstest mit echtem temporärem Dateisystem: Pending → Keep → kein Löschen, Pending → Delete, Mount fehlt → Abbruch, Pfad-Traversal → Abbruch. `DeleteViaArr` gegen aufgezeichnete Sonarr-/Radarr-Antworten: Scope Staffel löscht nur `episodefile`s und sendet das vollständige `seasons`-Array, Pfad- oder Größenabweichung → FAILED, nie ein `deleteFiles=true` auf `/movie` oder `/series`. Wiederherstellen eines Papierkorb-Eintrags während `trash-purge` → 409 `cleanup.trash_busy`, `DELETE /cleanup/trash/{id}` → Job (D54). Restore, danach Regellauf → kein `EXECUTING` ohne Freigabe, Archiv mit `Limits`-Lauf → genau ein angehaltener Lauf mit `Restore`, Kandidat mit `FilesDeleted` → Unmonitor vor der Freigabe, angehaltenen Lauf verwerfen → Kandidaten `PENDING`, nächster Lauf startet, `TrashEntry` ohne Datei → `PurgedAt`, Datei ohne `TrashEntry` → bleibt liegen, `AdminNotice` (D52). Parallelbetrieb: Quelle nicht erreichbar → PENDING, laufende Session in der Quelle → kein Löschen. Historien-Regel ohne `HistoryBaselineAt` → nicht scharf schaltbar. `watchedBy allUsers` mit leerer User-Menge → falsch. Plex-only-User (zugeordnet, nie in Snugshelf angemeldet, hat nicht gesehen) im `ParallelMode` → `watchedBy allUsers` falsch. User mit Dauer-Refresh ohne Login seit 120 Tagen → zählt als aktiv. Feste Auswahl mit gesperrtem User → Regel zurück in den DryRun. Gast bei `ExcludeGuests` → zählt nicht. Gesperrter User mit Zuordnung im `ParallelMode` → zählt nicht. Reaktiviertes Item mit `Watched=true` von vor `ReactivatedAt` → `watched` falsch. Zwei `ParallelMode`-Quellen, eine nicht erreichbar → PENDING. Zwei Regeln auf einem Item → ein Kandidat mit der längsten Schonfrist. `MoveToTrash` mit EXDEV → FAILED. Behalten-Markierung auf ein unsichtbares Item → 404. Kontingent erreicht → 409. Abbruch nach `DELETE episodefile` und vor dem Unmonitor → Neustart setzt beim Unmonitor fort. 404 von *arr auf eine geprüfte Datei-ID → neuer Abgleich. Reaktivierter Film (Löschung, *arr lädt neu) trifft „nie gesehen + 30 Tage“ erst 30 Tage nach `ReactivatedAt`. Restore auf belegten Pfad → 409. `watchedDaysAgo` bei `allUsers` zählt ab dem letzten User, der fertig wurde. Kinderkonto `MaxAge=12`, alle anderen haben den FSK-18-Film gesehen → `allUsers` wahr, die Vorschau nennt das Kinderkonto nicht. `Include`-User ohne Zugriff auf eine der Bibliotheken der Regel → zählt für deren Items nicht. Item für niemanden der Zählmenge sichtbar → `allUsers` falsch. `Include`-User, inaktiv seit 200 Tagen, hat nicht gesehen → `allUsers` falsch. Gesperrter `Include`-User → zählt nicht. `Include`-Gast bei `ExcludeGuests` → zählt. FSK-12-Serie mit einer FSK-16-Episode, Kinderkonto `MaxAge=12` hat alle anderen gesehen → zählt für Scope `Show` als gesehen, die Vorschau nennt es nicht. Admin-Schutz eines gesperrten Admins → Item bleibt ausgenommen. Admin-Schutz eines gelöschten Admins → bleibt an `deleted`, Item bleibt ausgenommen. Zweiter Admin setzt Schutz auf ein geschütztes Item → weiterhin genau ein `Locked`-Eintrag.
