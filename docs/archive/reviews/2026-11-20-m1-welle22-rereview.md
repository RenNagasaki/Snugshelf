# Plan Re-Review — 2026-11-20 (M1 Welle 2.2 nach Welle 0c: `m1-reactivate`, `m1-bench`)

**Reviewed documents:**
- `.claude/plans/m1-reactivate.md` (70 Zeilen), `.claude/plans/m1-bench.md` (68 Zeilen)
- `docs/OPEN_QUESTIONS.md` D67 (Z. 81), D62/D65/D66 zum Abgleich
- `docs/features/DATA_MODEL.md` Z. 14 (Item-Felder), Z. 80 (Harte Löschung), Z. 203, Z. 205 („Entfernte Items“)
- `docs/ARCHITECTURE.md` Glossar Z. 54
- `docs/ROADMAP.md` Z. 9–49 (Regeln, Engpass-Dateien), Z. 74–117 (M1), Z. 121–140 (M2/M3 Welle 0 und Nachzug), Z. 161, Z. 176
- Vorreview `docs/reviews/2026-11-20-m1-welle22-plans.md`
- Code (Arbeitsbaum, uncommittet): `src/Snugshelf.Data/Items/IItemMergeParticipant.cs`, `src/Snugshelf.Core/Entities/Item.cs`, Migrationen `*_AddItemCreatedAt.cs` beider Provider, Sqlite-Snapshot. Code auf `main`: `Scanning/LibraryScanner.cs`, `Scanning/Triggers/{ScanTriggerService,FolderDebouncer}.cs`, `Metadata/Refresh/{MetadataRefresher,MetadataRefreshJob}.cs`, `Metadata/Items/ItemService.cs`, `Core/Data/JobLockKeys.cs`, `Data.Sqlite/SqliteProvider.cs`, `Server/Http/RateLimiting.cs`, `tests/Snugshelf.IntegrationTests/Metadata/ItemHost.cs`, `tools/check-migrations.sh`

**Reviewer:** plan-reviewer agent (opus)
**Scope note:** Re-Review: Abarbeitung des Vorreviews, D67 gegen den Code, `touches`/`shared`, neue Lücken. Ausführlich nur Blocker und Hoch.

## Summary

- **Verdict:** not-ready für `m1-reactivate` (eine Entscheidung zu D67 Punkt 3 fehlt, B-1). `m1-bench` ist startbereit, sobald Welle 0c committet ist. H-1 sollte vorher noch in Benchmark 1 einfließen.
- **Blocker:** 1 · **Hoch:** 1 · **Mittel:** 5 · **Niedrig:** 6
- **Vorreview:** Alle 23 Befunde sind erledigt. B-2 bleibt in neuer Form offen: Die Nachzüge vom 2026-11-20 sind in `73459f2` committet, Welle 0c liegt aber selbst noch uncommittet im Arbeitsbaum (M-5).
- **`touches`:** keine Überschneidung, keine fehlende Datei, die den Merge-Check sprengen würde. Wählt der User bei B-1 Option B, kommt `src/Snugshelf.Scanning/LibraryScanner.cs` dazu.
- **Top 3:**
  - B-1: Die Bedingung an die Quelle (`CreatedAt` nicht vor dem *ältesten* `MissingSince`) trägt den Umzug im selben Scan nur bei Vergleich mit `>=`. Sie widerspricht ihrer eigenen Begründung, sobald das Ziel eine tote Version hat. Bei einem Umzug auf eine andere Platte mit eingeschaltetem Watcher hängt sie vom Takt ab. Den versprochenen „Hinweis, bis der Admin eingreift“ löst nichts aus, und es gibt keinen Eingriff, der hilft.
  - H-1: Unter SQLite hält jeder `metadata-refresh` die Schreibsperre der DB über TMDB-Aufrufe und Bild-Downloads hinweg. `RefreshOneAsync` öffnet die Transaktion vor `RemoteAsync`, und ohne `deferred` beginnt Microsoft.Data.Sqlite sofort schreibend. D67 verlängert das (zweites `RefreshAsync`, ab M3.5 Warten auf Locks in der Transaktion). Benchmark 1 misst diese Kette nicht.
  - M-1: D67 Punkt 4 holt Locks und `CheckAsync` *vor* dem Bilden der Paare. Der Vertrag übergibt den Teilnehmern aber schon `ItemMerge` mit `Pairs` und `Reparented`.

## Prüffrage 1: Befunde des Vorreviews

| Befund | Stand | Fundstelle |
|---|---|---|
| B-1 sichere IDs | erledigt | D67 (2), Plan › Umsetzung (sichere Menge neben `wanted`), Fertig („zweiter Refresh eines per Suche gematchten Items“), `LocalFiles.cs` in `touches` |
| B-2 Basis | **teilweise** | Die alten 7 Dateien sind committet (nicht mehr in `git status`). Welle 0c ist uncommittet → M-5 |
| H-1 nur fehlendes Ziel | erledigt, Folgeproblem | D67 (3)/(4), DATA_MODEL Z. 205, Glossar Z. 54. Der Zeitvergleich aus H-3 erzeugt neu B-1 |
| H-2 Vertrag | erledigt | `IItemMergeParticipant.cs` (mit `LockKeysAsync`), ROADMAP Z. 11, M2/M3/M3.5/M4 Welle 0. Reihenfolge M-1 |
| H-3 Richtung/Quelle | erledigt | D67 (3) Rückweg + `CreatedAt`, (8) Event vor dem Zusammenführen |
| H-4 Ablauf | erledigt | D67 (4), Plan › Umsetzung Punkt 3 |
| H-5 Benchmark 1 | erledigt | `m1-bench` › 1 (Tasks statt Scheduler/`ActivityBuffer`), ROADMAP M3 Nachzug Z. 140 |
| M-1 kein `ItemsRemoved` | erledigt | D67 (7), `DomainEvents.cs` nicht mehr in `shared` |
| M-2 `ReactivatedAt` | erledigt | D67 (4) = `CreatedAt` der Quelle (neues Feld statt GUIDv7, begründet) |
| M-3 Sperre | erledigt | D67 (5), Fertig „Fix-Match … `externalIds` gesperrt“ |
| M-4 Hinweise/Zähler | erledigt | D67 (7), Plan › Engpass „Locales“ |
| M-5 Testumgebung | erledigt | Plan › Umsetzung letzter Punkt, `ItemService.cs` in `touches`. Rest unter M-3/N-6 |
| M-6 Referenz | erledigt | `m1-bench` › Ziel, Anleitung |
| M-7 Abdeckung | erledigt | Benchmark 7, Tabelle „Kriterium → Test/Beleg“, ROADMAP M2 Nachzug Z. 123 |
| M-8 Benchmark 5 | erledigt | zwei Verteilungen, `PermitLimit` (existiert: `Server/Http/RateLimiting.cs` Z. 45), Assert ohne 429 |
| M-9 Fertig bei Rot | erledigt | `m1-bench` › Fertig, ROADMAP Z. 93/94 |
| N-1 bis N-7 | erledigt | `bench.sh`-Probe, `SNUGSHELF_BENCHMARK_OUT`, tote Versionen → ROADMAP M2 Z. 129, Doppelfolge/zwei Ordner in Fertig, drei Reihen in Benchmark 4, `metadata.reactivated`, Glossar/DATA_MODEL Z. 203 |
| Vorschlag: Root-`CLAUDE.md` aus `shared` | erledigt | in beiden Plänen gestrichen |

## Blocker

### B-1: Zeitbedingung an die Quelle: Umzug im selben Scan nur mit `>=`, „ältestes“ falsch herum, Copy-then-Delete ohne Auflösung
- **Fundstelle:**
  - D67 (3): „ihr `Item.CreatedAt` … liegt nicht vor dem Fehlen des Ziels (ältestes `MissingSince` seiner Dateien, ohne Dateien `RemovedAt`). Sonst existierten beide zugleich …“
  - D67 (3) Rückweg: „Es gibt keinen automatischen zweiten Auslöser … Wer erst kopiert und dann löscht, behält ein doppeltes Item mit Hinweis, bis der Admin eingreift.“
  - Code: `LibraryScanner.cs` Z. 89 (ein `now` je Lauf), Z. 402 (`CreatedAt = now`), Z. 307–308 (`MissingSince = now`, erst nach allen Paketen), Z. 76 (Scan hält `scan:{lib}` über den ganzen Lauf), Z. 621–623 (`ItemsScanned` nur für berührte Items, fehlende Dateien berühren nichts). `ScanTriggerService.cs` Z. 134–139 (Watcher auf Created/Changed/Deleted/Size/LastWrite), `FolderDebouncer.DefaultQuiet` 30 s, Tick 5 s.
- **Befund:**
  1. **Umzug im selben Scan:** Das trägt, aber nur knapp. Quelle und Ziel bekommen im selben Lauf **denselben** Zeitstempel (`CreatedAt == MissingSince == now`, beide gleich auf µs gekürzt). Der Refresh wartet auf `scan:{lib}` und sieht deshalb den Endstand. „Nicht vor“ muss also als `source.CreatedAt >= missing` umgesetzt werden. Ein `>` lässt den Hauptfall still scheitern. Weder D67 noch das Fertig-Kriterium nennen die Gleichheit.
  2. **„Ältestes“ widerspricht der Begründung:** Die Regel soll ausschließen, dass beide zugleich existierten. Das leistet nur das **jüngste** `MissingSince`, also der Zeitpunkt, ab dem das Ziel ganz fehlte. Das älteste stammt bei jedem Ziel mit toter Version von früher. Tote Versionen sind häufig: Ein *arr-Upgrade mit neuem Dateinamen lässt den alten Pfad als fehlende Version am selben Item zurück (D67 (4): „Tote Versionen des Ziels bleiben bis M2“). Bei Serien gilt das für jede früher verschwundene Episode. Ein Copy-then-Delete wird damit bei solchen Zielen zusammengeführt, bei anderen nicht, also praktisch zufällig. Offen ist auch, ob „seine Dateien“ bei einer Serie die Dateien der Nachkommen meint und ob Versionen mit `RemovedAt` (Grabsteine) mitzählen.
  3. **Umzug auf eine andere Platte ist auf Dateiebene Copy-then-Delete:** `mv` über Dateisystemgrenzen kopiert erst und löscht dann, ebenso *arr beim Wechsel des Root-Folders. Der Fall, mit dem D67 die Ziel-Erweiterung begründet („ein Umzug auf eine andere Platte bliebe doppelt“), hängt mit eingeschaltetem Watcher am Takt. Der neue Ordner wird 30 s nach dem letzten Schreiben fällig, der alte 30 s nach dem Löschen. Fallen beide in verschiedene 5-s-Ticks oder läuft schon ein Scan, entstehen zwei Läufe:
     - Gewinnt der Refresh des ersten Laufs den Lock vor dem zweiten Scan, ist das Ziel noch aktiv. Dann gibt es keinen Kandidaten und keinen Hinweis.
     - Gewinnt der zweite Scan, gilt `MissingSince(t2) > CreatedAt(t1)` als „Quelle älter“. Ohne tote Version wird abgelehnt, mit toter Version (Punkt 2) zusammengeführt.
  4. **„Mit Hinweis, bis der Admin eingreift“ ist nicht umsetzbar:** Den Hinweis gibt es erst beim nächsten Refresh der Quelle, und ohne zweiten Auslöser kommt der nach einem Copy-then-Delete im Normalfall nie. Einen Eingriff, der hilft, gibt es nicht. Der Rückweg prüft „gleiche Bedingungen“ und lehnt ab. „Versionen zusammenführen“ (ROADMAP M2 Z. 129) gilt nur für zwei **aktive** Items. Nach 7 Tagen bleibt nur, das alte Item hart zu löschen (`item-purge`). Ab M2 geht dabei Historie verloren.
- **Impact:** Der Plan-Agent setzt die Bedingung nach Wortlaut um (ältestes, ggf. `>`). Das Fertig-Kriterium „Umzug … ein Scan → ein Item“ bleibt grün, weil der Test genau einen Scan fährt. Im Betrieb bleiben Umzüge mit Watcher teils doppelt, und das ohne Hinweis und ohne Abhilfe. Die Historie hängt ab M2 am alten Item.
- **Suggested fix (Entscheidung des Users vor dem `claim`, dann D67 (3) und Plan anpassen):**
  - In jedem Fall:
    > „Fehlen des Ziels = **jüngstes** `MissingSince` der Dateien des Ziels samt Nachkommen, nur Versionen ohne `RemovedAt`. Hat das Ziel keine solche Datei, gilt `RemovedAt`, und ein Ziel ohne Dateien und ohne `RemovedAt` ist kein Ziel. Die Quelle passt bei `CreatedAt >= Fehlen` (gleich = Umzug im selben Scan).“
    
    Fertig-Kriterium ergänzen: „Umzug im selben Scan mit gleichem Zeitstempel → zusammengeführt“ und „Ziel mit toter Version aus einem früheren Upgrade, Quelle vor dem Fehlen angelegt → nicht zusammengeführt“.
  - **Option A (ohne Codeänderung am Scanner):** Den Satz zu Copy-then-Delete ehrlich fassen:
    > „… behält ein doppeltes Item. Einen Hinweis gibt es erst bei einem Refresh der Quelle. Die Auflösung kommt mit ‚Versionen zusammenführen‘ (M2), das auch ein aktives Item mit einem fehlenden oder entfernten Item gleicher sicherer ID abdeckt.“
    
    ROADMAP M2 Z. 129 entsprechend erweitern.
  - **Option B (empfohlen, klein):** Umzugsfenster plus Auslöser im Scan:
    > „Die Quelle passt auch, wenn ihr `CreatedAt` höchstens `Library:MoveWindowHours` (Standard 24) vor dem Fehlen liegt. Der Scan berührt ein Item, dessen letzte Datei in diesem Lauf fehlt (`_touched`), damit dessen Refresh den Rückweg sucht.“
    
    Das ist kein `ItemsRemoved`-Abonnent (der wurde verworfen), sondern das vorhandene `ItemsScanned`. Dafür kommt `src/Snugshelf.Scanning/LibraryScanner.cs` in `touches` von `m1-reactivate` (kein anderer Plan der Welle hat ihn). Die Einstellung ist neu, sie gehört deshalb in eine Welle 0c-Ergänzung (ROADMAP Z. 43), oder man nimmt eine Konstante ohne Einstellung. Test: „Watcher-Fall in zwei Scans (neuer Ordner t1, alter fehlt t2 = t1 + 1 min) → zusammengeführt, `ReactivatedAt` unverändert“.

## Hoch

### H-1: SQLite-Schreibsperre über Netzaufrufe im Refresh, D67 verlängert sie, Benchmark 1 misst sie nicht
- **Fundstelle:**
  - `MetadataRefreshJob.cs` Z. 139–146: `BeginTransactionAsync` → `refresher.RefreshAsync` → `SaveChanges` → `Commit`.
  - `MetadataRefresher.cs` Z. 96/120 (`RemoteAsync` mit `FindAsync`/`SearchAsync`/`GetAsync`, Z. 211–219), Z. 286/362 (`ApplyImagesAsync` → `downloader.DownloadAsync`), alles innerhalb dieser Transaktion. `TmdbClientProvider` Timeout 15 s (`MetadataRefreshJob.cs` Z. 252).
  - `SqliteProvider.cs` Z. 107: `busy_timeout=5000`.
  - Microsoft.Data.Sqlite: Ohne `deferred: true` beginnt die Transaktion sofort als Schreibtransaktion. Laut Doku erlaubt erst `deferred` „before the first statement … both concurrent reads and writes“.
  - D67 (4): zweites `RefreshAsync` mit dem Ziel in derselben Transaktion. D67 (6) und Vertrag: Locks der Teilnehmer „vor dem ersten Schreiben der Transaktion“ holen.
  - `m1-bench` › 1: Gemessen wird „solange der Scan läuft“.
- **Befund:**
  1. Unter SQLite blockiert jeder Refresh eines Items alle anderen Schreiber, solange TMDB und Bild-Downloads laufen. Fortschritt (`JobScheduler` alle 5 s), `ActivityBuffer`, Refresh-Token und Login sind betroffen. Ab 5 s Wartezeit bekommen sie `SQLITE_BUSY`. Das berührt das Ausstiegskriterium „ohne `SQLITE_BUSY`“ unmittelbar. Nach einem Vollscan mit 50.000 Dateien folgt genau diese Kette über Tausende Items.
  2. D67 verlängert das:
     - Das Zusammenführen ruft `RefreshAsync` ein zweites Mal auf, also noch einmal `RemoteAsync` und Bilder.
     - Ab M3.5 wartet der Aufrufer **in** dieser Transaktion auf `import-source:{id}`. Ein `import-run` hält diesen Lock lange und schreibt. Er bekommt dann `SQLITE_BUSY`, während der Refresh auf ihn wartet. Das ist kein Deadlock, aber ein sicher scheiternder Import.
     - „Vor dem ersten Schreiben der Transaktion“ greift unter SQLite nicht, weil die Transaktion schon ab `BEGIN` schreibt.
  3. Benchmark 1 misst nur die Zeit des Scans. Die Refresh-Kette danach läuft im Benchmark ohne TMDB-Key, also ohne Netzlatenz, und fällt aus der Messung.
- **Impact:** Die Abnahme M1 kann „ohne BUSY“ bestätigen, obwohl der reale Ablauf (Scan → Refresh mit TMDB) BUSY erzeugt. Ab M3.5 scheitern Importe neben einem Zusammenführen.
- **Suggested fix:**
  - `m1-bench` › 1 ergänzen:
    > „Messung bis zum Ende des letzten `metadata-refresh` nach dem Scan. Fake-TMDB (über `ITmdbClientProvider`, Muster `FakeProviders.cs`) mit 300 ms je Aufruf und ein Fake-Downloader mit 200 ms. Zähler `SQLITE_BUSY` getrennt für die Scan- und die Refresh-Phase.“
    
    Ein rotes Ergebnis ist nach M-9 ein Befund, keine Reparatur im Plan.
  - D67 (6) präzisieren:
    > „Die Locks der Teilnehmer holt der Aufrufer **vor** `BeginTransaction`. Ergibt der Lauf erst in der Transaktion einen Kandidaten mit Lock-Schlüsseln, rollt er zurück, holt die Locks und wiederholt das Item (Schleife in `MetadataRefreshJobHandler`).“
    
    In M1 ist die Menge leer. Der Test-Teilnehmer aus dem Fertig-Kriterium prüft das.
  - Als Befund für den Nachzug M1 (nicht in Welle 2.2, `MetadataRefresher` ändert sonst noch ein zweiter Plan): „`RemoteAsync` und Downloads vor der Transaktion ausführen, die Transaktion nur um Abgleich und `SaveChanges`.“ Alternativ unter SQLite `BeginTransaction(deferred: true)` über `IDatabaseProvider`. Das braucht `UpgradeRetry` und ist deshalb zweite Wahl.
  - **Confidence:** hoch für den Ablauf im Code, mittel bis hoch für das IMMEDIATE-Verhalten. Vor dem Festschreiben mit einem Logger auf `Microsoft.EntityFrameworkCore.Database.Transaction` bzw. einem Test „zweiter Schreiber während Refresh mit 6 s TMDB-Latenz → `SQLITE_BUSY`“ belegen.

## Mittel (knapp)

- **M-1: Reihenfolge in D67 (4) vs. Vertrag.** D67 (4) setzt „Ziel → Lock-Schlüssel und `CheckAsync` → Paare je Ebene“. `LockKeysAsync`/`CheckAsync` bekommen aber `ItemMerge` mit `Pairs` und `Reparented` (`IItemMergeParticipant.cs` Z. 21–24, 48, 54). Fix in D67 (4): „sichere IDs → Ziel → Paare und `Reparented` bestimmen (nur lesen) → Lock-Schlüssel → `CheckAsync` → Versionen/Kinder umhängen …“.
- **M-2: IDs des Ziels sind nicht „sicher“.** Gesucht wird über die gespeicherten `ExternalId` des Ziels (bzw. beim Rückweg der Quelle), egal woher sie kommen. War das alte Item per Titelsuche falsch gematcht, hängt die Historie trotz sicherer ID der Quelle falsch an. Das ist genau der Fehler, den D67 (2) ausschließen will. Eine Herkunft gibt es nicht (verworfen). Fix: in D67 (2) ausdrücklich festhalten: „Sicher muss nur die ID der Seite sein, die gerade refresht wird. Die Gegenseite zählt mit ihren gespeicherten IDs (bewusst hingenommen, ein Fehlmatch des alten Items fällt dem Admin über Poster/Titel auf)“. Sonst diskutiert der Plan-Agent das neu.
- **M-3: Fix-Match neben dem Zusammenführen.** `ItemService.MatchAsync` (Z. 325–339) schreibt ohne `scan:{lib}`. Ein Merge zwischen `WritableAsync` und `SaveChanges` lässt neben `SingleAsync` auch `SetExternalIdsAsync` (Insert auf gelöschtes Item → FK-Fehler) und das Update von `LockedFields` (`IVersioned` → `DbUpdateConcurrencyException`) scheitern. Das gibt heute eine 500. Fix im Plan › Umsetzung: „`DbUpdateException` nach erneutem Existenz-Check → 404 `item.not_found`, sonst 409 `item.conflict`“, mit Test.
- **M-4: Hinweis „Quelle älter“ wird zum Dauerrauschen.** Zwei Ordner (1080p/4K) existieren nebeneinander, einer wird gelöscht. Danach meldet jeder Refresh des verbliebenen (Untertitel, `RatingCountry`) `metadata.reactivate_ambiguous`, obwohl nichts zu tun ist. Fix in D67 (3): „‚Quelle älter‘ meldet nur ein ausdrücklicher Refresh/Fix-Match (`TargetType=Item`), der Refresh nach einem Scan zählt es nur im Ergebnis“. Bei Option B aus B-1 entschärft sich das ohnehin teilweise.
- **M-5: Welle 0c ist nicht committet.** Uncommittet sind `git status`: `Item.cs`, beide Snapshots, beide Migrationen, `IItemMergeParticipant.cs`, `LibraryScanner.cs`, `ScanTests.cs`, Doku, `.gitignore` (`bench-results/`). Beide Pläne verlangen `git status --porcelain` leer. Vor den `claim`s: `node .claude/verify.js` grün (inkl. `tools/check-migrations.sh`), dann committen. Erst danach `plan-cli.js claim`.

## Niedrig (knapp)

- **N-1:** D67 (2): „gespeicherte IDs nur bei gesperrtem `LockedFields.ExternalIds`“ schließt die IDs ein, die der Refresh nach dem Fix-Match per `GetAsync` ergänzt hat. Das widerspricht „nie … IDs aus `GetAsync`“. Fix: „bei Sperre zählen alle gespeicherten IDs, auch die vom Refresh ergänzten (TMDB-Querverweis zur gesperrten ID)“.
- **N-2:** „Quelle ist aktiv und nicht fehlend“ für Serien definieren: mindestens eine Datei der Nachkommen ohne `MissingSince`.
- **N-3:** Bei `MissingGraceDays = 0` (falls erlaubt) bekommt das Ziel im selben Scan `RemovedAt`. Ein Umzug wird dann als Reaktivierung gewertet (`ReactivatedAt` gesetzt, Historie zählt für Lösch-Regeln nicht). Entweder Mindestwert ≥ 1 festhalten oder „Umzug“ über den Zeitabstand statt über `RemovedAt` bestimmen.
- **N-4:** Bestand `CreatedAt = AddedAt` (Migration Z. 21/20) liegt oft weit vor der echten Anlage (*arr-`dateAdded`, MTime). Items vor der Migration taugen deshalb nie als Quelle. Das ist vor dem ersten Release hinnehmbar, ein Halbsatz in DATA_MODEL Z. 14 genügt („Bestand: `AddedAt`, wirkt konservativ“).
- **N-5:** Rückweg per einfachem Refresh eines entfernten Items: Die NFO liegt neben verschwundenen Dateien und ist meist weg. Es bleiben Pfad-Tags aus den gespeicherten Pfaden oder die Sperre. Praktisch führt nur der Fix-Match zurück. Einen Satz in D67 (3) oder in `Metadata/CLAUDE.md` ergänzen, damit niemand einen Test mit NFO am entfernten Item baut.
- **N-6:** Test-Hilfen setzen `CreatedAt` nicht: `ItemHost.AddItemAsync` (Z. 102–106), `HousekeepingTests`, `PurgeTests`, `LibraryDeleteBenchmark` legen Items mit `CreatedAt = 0001-01-01` an. Solche Items sind als Quelle immer „älter“. `ReactivationHarness` muss `CreatedAt` setzen (in Plan › Umsetzung nennen). `ItemHost` darf laut Plan nicht geändert werden, deshalb `CreatedAt = now` in `ItemHost` am besten noch mit dem Commit von Welle 0c ergänzen.

## Prüffrage 2: D67 gegen den Code (Kurzliste)

| Prüfpunkt | Ergebnis |
|---|---|
| Ort: Refresh unter `scan:{lib}`, kein neuer Lock | trägt (`MetadataRefreshJob.cs` Z. 67, `LibraryScanner.cs` Z. 76) |
| Umzug im selben Scan | trägt nur mit `>=`, siehe B-1 Punkt 1 |
| Refresh sieht den Endstand des Scans | ja: Scan hält den Lock über alle Pakete, `MissingSince` erst im letzten Commit (Z. 307–318) |
| Rückweg über Item-Refresh eines entfernten Items | ja (`TopLevelAsync(includeRemoved: true)`, Z. 79). Ein Bibliotheks-Refresh nimmt nur nicht entfernte, fehlende Items mit (Z. 77), passt zu D67 |
| Item nach dem Zusammenführen weg, späterer Eintrag im selben Job | `RefreshOneAsync` → `RefreshOutcome.Empty` (Z. 141–143), ok |
| Retry nach `DbUpdateException` | ganze Item-Transaktion neu, ok. Bei H-1-Fix die Lock-Schleife dort einbauen |
| `JobLockKeys`-Ränge | `scan` 20 < `cleanup-run` 30 < `import-source` 50, „nur Ränge über `scan:{lib}`“ stimmt, `AcquireAllAsync` sortiert. Ein `backup` (10) darf kein Teilnehmer verlangen (steht im Vertrag) |
| `ItemIdentityChanged` bei unveränderten IDs | im Plan, `SetExternalIdsAsync` meldet sonst nur Änderungen |
| Migration `AddItemCreatedAt` | beide Provider, Bestand per `UPDATE` (Raw SQL nur im Provider-Projekt, erlaubt), SQLite `INTEGER` wie die übrigen `DateTimeOffset` (Snapshot). Nur die Namen unterscheiden sich im Zeitstempel (225802/225804), `check-migrations.sh` vergleicht Namen. Laut Root-`CLAUDE.md` erzeugt `add-migration.sh` beide, ok, wenn verify grün |
| Einziger Item-Erzeuger setzt `CreatedAt` | ja, nur `LibraryScanner.Create` (Z. 402). Tests: N-6 |

## Prüffrage 3: `touches`/`shared`

| Prüfung | Ergebnis |
|---|---|
| Überschneidung `touches` | keine. `m1-reactivate`: `Metadata/Refresh/*` (3 Dateien), `Metadata/Items/ItemService.cs`, `Metadata/Providers/LocalFiles.cs`, `IntegrationTests/Metadata/`, `Metadata.Tests/`, Locales `metadata`/`jobs`. `m1-bench`: `IntegrationTests/Benchmarks/`, `Purge/LibraryDeleteBenchmark.cs`, `tools/bench.sh`, `docs/DEPLOYMENT.md` |
| `shared` | gemeinsam `docs/ROADMAP.md`, `src/Snugshelf.Metadata/CLAUDE.md`. Häkchen Z. 93 und Z. 95 liegen eine Zeile auseinander, beim Merge gibt es also einen Konflikt („beide Seiten übernehmen“) |
| fehlt bei `m1-reactivate` | nichts für den heutigen D67-Text. `Refresh/MetadataLinks.cs` nur, falls die Übernahme der Sperre oder das Ergänzen der IDs dort landet (heute `SetExternalIdsAsync`), dann in `touches` nachtragen. Bei B-1 Option B `Scanning/LibraryScanner.cs` |
| fehlt bei `m1-bench` | nichts. Für H-1 genügt `FakeProviders.cs` lesend (eigene Fakes in `Benchmarks/`) |
| Engpass-Regeln | `JobKinds`/`JobLockKeys`/`DomainEvents` unberührt. `IItemMergeParticipant.cs` korrekt in `shared` mit „nur Doku-Fehler“ |

## Suggestions (non-blocking)

- Merge-Reihenfolge: `m1-bench` zuerst, danach Benchmark 1 nach dem Merge von `m1-reactivate` neu laufen lassen (steht in `m1-bench` › Schnittstellen).
- In `m1-reactivate` › Fertig den Satz „Lock-Schlüssel des Test-Teilnehmers werden vor `BeginTransaction` geholt“ ergänzen, sobald H-1 entschieden ist.

## Scope of this review

- Documents read: 2 Pläne, Vorreview, D67 und D62 bis D66 (OPEN_QUESTIONS), DATA_MODEL Z. 14/80/203/205, ARCHITECTURE Glossar, ROADMAP Z. 9–178, rund 15 Code- und Testdateien (oben).
- Documents explicitly skipped: PLAYBACK, IMPORT, DELETION_RULES, DEPLOYMENT. Sie sind von Welle 0c nicht geändert und für die Prüffragen nicht nötig. `git diff` konnte ich nicht ausführen (kein Shell-Zugriff). Die geänderten Dateien wurden stattdessen direkt gelesen bzw. per Grep auf „D67“ gefunden.
- Web searches: „Microsoft.Data.Sqlite BeginTransaction deferred default BEGIN IMMEDIATE“, dazu learn.microsoft.com „Transactions – Microsoft.Data.Sqlite“ (H-1).
- Confidence: B-1 hoch (Zeitstempel und Ablauf am Code belegt, Watcher-Takt aus `FolderDebouncer`/`ScanTriggerService`; wie oft die Läufe sich aufteilen, ist mittel). H-1 hoch für den Ablauf, mittel bis hoch für IMMEDIATE (Probe empfohlen). M-1 bis M-5 hoch. N-3 mittel (Mindestwert von `MissingGraceDays` nicht geprüft).
