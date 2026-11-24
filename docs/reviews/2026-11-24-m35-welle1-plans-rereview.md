# Re-Review M3.5 Welle 1 nach Welle 0b: `m35-plex`, `m35-merge`, `m35-sources`, `m35-web` (2026-11-24)

**Geprüft:** `.claude/plans/m35-plex.md`, `m35-merge.md`, `m35-sources.md`, `m35-web.md` (Frontmatter und Text) gegen
das erste Review `docs/reviews/2026-11-24-m35-welle1-plans.md` (H-1 bis H-9, M-1 bis M-8, N-1 bis N-9), `docs/OPEN_QUESTIONS.md`
D90 bis D96, `docs/ROADMAP.md` („Paralleles Arbeiten (Wellen)“ samt Engpass-Tabelle, „M3.5“ Z. 242 bis 259),
`docs/features/IMPORT.md` (komplett), `docs/features/DATA_MODEL.md` („Import und Integrationen“, `Job`, `housekeeping`, Kette,
„Altersfreigabe“), `docs/ARCHITECTURE.md` Z. 176, `src/Snugshelf.Import/CLAUDE.md`, `src/Snugshelf.Data/CLAUDE.md` › „Import“,
`web/CLAUDE.md` und den ungecommitteten Code der Welle 0b: `Core/Import/ImportContracts.cs`, `Core/Libraries/EpisodeOrderingRules.cs`,
`Core/Scheduling/CronPlan.cs`, `Core/Entities/Import.cs`, `Core/Snugshelf.Core.csproj`, `Snugshelf.Import/{ImportErrors,ImportViews,ImportModule}.cs`,
`Sources/WatchHistorySources.cs`, `Matching/{IImportMatcher,SourceSnapshot}.cs`, `Server/Api/{ImportRunEndpoints,ImportSourceEndpoints,
ImportMatchEndpoints,UserExportEndpoints,LibraryHistoryEndpoints}.cs`, `Scanning/Triggers/ScanTriggerService.cs` (Zeitzone),
`tests/Snugshelf.IntegrationTests/Import/ImportHarness.cs`, `Jobs/{JobSchedulerTests,NightlyChainTests}.cs`,
`Backup/BackupRestoreTests.cs` (Z. 104 bis 169), `tests/Snugshelf.ArchitectureTests/{ItemVisibilityTests,ItemQueryScanner}.cs`,
`tests/Snugshelf.Core.Tests/ImportContractsTests.cs`, `web/src/i18n/locales/{de,en}/import.json`, `web/src/i18n/locales/en/jobs.json`,
`web/src/events/eventHub.ts`, `web/src/api/schema.gen.ts` (`SourceAccountAccess`).

**Schweregrade wie im ersten Review:** **Hoch** = Blocker vor dem `claim` (kurze Welle 0c auf `main`), **Mittel** = vor dem `claim`
im Plantext klären, **Niedrig** = Nachtrag/Klarstellung.

## Kurzfassung

- **Urteil: not-ready, aber knapp.** Alle neun Hoch-Befunde des ersten Reviews sind im Code, in der Doku und im Plantext
  behoben, H-6 nur mit veralteter Doku an zwei Stellen. Die `touches` der vier Pläne sind weiterhin disjunkt, `shared` ist nach dem
  Entfernen von `ImportErrors.cs`, `ItemVisibilityTests.cs` und den Job-Tests stimmig (keiner der Pläne muss sie noch ändern).
  Es bleibt **ein neuer Hoch-Befund** (R-H1, Vertragslücke zwischen `m35-plex` und `m35-merge` für `IHistorySync`), der in einem
  Satz im Vertrag und je einer Zeile in zwei Plänen zu beheben ist. Danach: **ready-with-reservations** (Mittel-Befunde im
  Plantext nachziehen, Welle 0b committen).
- **Zählung (neu):** 1 Hoch, 8 Mittel, 12 Niedrig.
- **Erstes Review:** H-1 bis H-9: 8 behoben, 1 teilweise (H-6). M-1 bis M-8: 8 aufgenommen. N-1 bis N-9: 8 aufgenommen,
  N-2 nur als Fertig-Kriterium ohne Regel (wird zu R-M1), N-7 offen (Welle 0b ungecommittet).
- **Die drei wichtigsten Befunde:**
  - **R-H1:** Der Plex-Handler übersetzt `ratingKey` → `SourceItemKey` nur über „die Bibliotheksabfrage im Speicher des Handlers“
    (`m35-plex` Z. 25), `IHistorySync` (`m35-merge` Z. 32) ruft aber keine Bibliotheksabfrage. Nach einem Neustart findet ein
    inkrementeller Abgleich keine Abbildung, zählt alle Plays als „ohne Quell-Item“ und meldet `Current`: M4 löscht auf dünner
    Datenlage (D21).
  - **R-M1:** Doppelfolgen (`S01E23-E24`, 140 Fälle am echten Server) verdoppeln `PlayCount` (zwei Quell-Items, zwei
    History-Einträge, ein Snugshelf-Item). `m35-merge` verlangt „nicht doppelt“, nennt aber keine Regel, und die naheliegende
    Lösung ändert `IPlayCountRebuilder` (Welle-0-Code) oder die Event-Erzeugung.
  - **R-M2:** D93 ist in DATA_MODEL Z. 136 (Format des Serien-Schlüssels mit „Episodenordnung“) und IMPORT Z. 53
    („nicht Abbildbares → `Conflict`“) nicht nachgezogen, `SourceSnapshot.SearchKeys` schreibt dagegen die *Nummerierung*
    (`…:file`). `m35-merge` schreibt die Schlüssel, `m35-rematch` (Welle 2) sucht danach.

## 1. Hoch-Befunde des ersten Reviews

| Befund | Status | Fundstelle (Code / Doku / Plan) | Bemerkung |
|---|---|---|---|
| H-1 `ImportProgressEvent.Data` zyklisch | **behoben** | `ImportContracts.cs` Z. 319 (anonymes Objekt mit camelCase-Feldern); Test `tests/Snugshelf.Core.Tests/ImportContractsTests.cs` Z. 41; `m35-web` Z. 23 (Payload-Typ in `web/src/import/`) | Der vorgeschlagene allgemeine Format-Test je `ClientEventTypes`-Konstante fehlt (R-N10) |
| H-2 Abbruch ohne Job-Abbruch | **behoben** | `ImportRunEndpoints.cs` Z. 8 bis 12 (keine Route, Kommentar D94); `ImportRunStatus` ohne `Cancelled` (`Import.cs` Z. 200 ff.); ARCHITECTURE Z. 176; D94; `m35-merge` Z. 29, 34; `m35-web` Z. 23 | – |
| H-3 Zähler über Plex-Typprüfung | **behoben** | `SourceReadCounters` + `StateQuery.Counters` (`ImportContracts.cs` Z. 116 bis 144); `m35-plex` Z. 25, 32, 36; `m35-merge` Z. 25; Harness Z. 173/219 | `SkippedEntries` landet in keinem Bericht (R-N3) |
| H-4 Account-Zugang | **behoben** | `SourceAccountAccess.Unavailable` (Z. 50 bis 56), Vertragssatz an `GetStatesAsync` (Z. 164 bis 170); `ImportRunReport.AccountsUnavailable`; IMPORT Z. 43, 85; `m35-plex` Z. 23, 37; `m35-merge` Z. 25, 29, 30, 32; `m35-web` Z. 22 | Lebensdauer der Tokens im Vertrag und im Plan verschieden formuliert (R-N4); Account-Weitergabe gilt für `IHistorySync` nicht ausdrücklich (R-H1) |
| H-5 Cron-Auswertung | **behoben** | `Core/Scheduling/CronPlan.cs`; `ScanTriggerService.cs` Z. 53/107, `LibraryService.cs` Z. 318, `SettingsValidator.cs` Z. 113, `CronSchedule.cs` Z. 28 umgestellt, `ScanSchedule.cs`/`ServerTimeZone.cs` gelöscht; `tests/Snugshelf.Core.Tests/CronPlanTests.cs`; `ImportErrors.ScheduleInvalid` + Texte in beiden `import.json`; `m35-sources` Z. 21, `m35-merge` Z. 33, `m35-web` Z. 21; Cronos in `Directory.Packages.props` und `THIRD-PARTY-NOTICES.md` | – |
| H-6 Episodenordnung | **teilweise** | `Core/Libraries/EpisodeOrderingRules.cs` (`Effective`, `FileNumberingOf`, `IdsFollow`, `NumbersComparable`), `MetadataSettings.cs` Z. 18/26 darauf; `SourceEpisode.Numbering`/`Ordering`; D93; IMPORT Z. 49, 129, 189; `IImportMatcher.cs` Z. 29 bis 48 (Reihenfolge eindeutig: „übersprungene Stufe führt zur nächsten“); `m35-plex` Z. 24, `m35-merge` Z. 21 | Doku veraltet in DATA_MODEL Z. 136 und IMPORT Z. 53 (R-M2); keine Tests für die neuen Regeln (R-N2); offene Frage „IDs welches Anbieters“ (R-M3) |
| H-7 Ungematchte im DryRun-Bericht | **behoben** | `ImportRunUnmatchedItem`, `ImportRunReport.UnmatchedItems`/`UnmatchedItemsTruncated`/`MaxUnmatchedInResponse` (`ImportViews.cs` Z. 101 bis 139), im Schema (`schema.gen.ts`); IMPORT Z. 42; `m35-merge` Z. 29; `m35-web` Z. 23 | Größe des gespeicherten Berichts in der Liste der Läufe (R-M7) |
| H-8 `touches`/`shared` | **behoben** | `JobSchedulerTests.cs` Z. 102/266 bis 296 (`trash-purge` bzw. Host ohne Modul-Handler), `NightlyChainTests.cs` Z. 24 bis 29/91 (Test-Handler ersetzen den echten); `ItemVisibilityTests.cs` Z. 19 bis 23 (vier Klassen vorab, `ItemQueryScanner` rechnet Lambdas/Zustandsautomaten der äußeren Klasse zu); DATA_MODEL Z. 212; Codes + Texte; Regel „Fehlercodes nur aus `ImportErrors`“ in allen vier Plänen | `BackupRestoreTests` Z. 113 (Queued `rebuild-playcounts`) bleibt grün: der Nachlauf unterbricht unabhängig vom Handler |
| H-9 Test-Quelle | **behoben** | `ImportHarness.cs` Z. 48 bis 99 (`SourceId` Typ `fake` mit `ConfigEncrypted`, `AddFakeSourceAsync`, `MapAccountAsync`), `FakeWatchHistorySource` mit `Access`, `Connections`, `PlaysWithoutSourceItem`; `WatchHistorySources.cs` + `WatchHistorySourcesTests.cs`; Regel „Lauf-Tests nie gegen `plex`“ in allen Plänen | Ein `InstanceKey` für alle Fake-Quellen (R-M6) |

## 2. Mittel- und Niedrig-Befunde des ersten Reviews im Plantext

| Befund | Status | Fundstelle im Plan |
|---|---|---|
| M-1 Pfad rückwärts | aufgenommen | `m35-merge` Z. 21; Kommentar `Import.cs` Z. 101 korrigiert; IMPORT Z. 140 |
| M-2 Quell-Items, Quote, `AddedAt` | aufgenommen | `m35-merge` Z. 25 bis 27; `ImportRunLibraryReport`-Kommentar; IMPORT Z. 42, Z. 79 (`AddedAt` nur gegen die erreichbare Quelle) |
| M-3 Aufbewahrung `ImportRun` | aufgenommen | D95; `m35-merge` Z. 31 (`Runs/ImportRunRetentionStep`); DATA_MODEL Z. 170 |
| M-4 Locks, Schreibweg | aufgenommen | `m35-merge` Z. 23, 27; `m35-sources` Z. 23 | (Folgefragen R-M4, R-M5) |
| M-5 E2E von `m35-web` | aufgenommen | `m35-web` Z. 31/32; ROADMAP Z. 251 | Reste in `touches`/`shared` (R-N6) |
| M-6 Export vs. Sichtbarkeit | aufgenommen | D96; `m35-sources` Z. 24; IMPORT Z. 144; `ItemVisibilityTests` Z. 23 |
| M-7 Roadmap-Zeilen | aufgenommen | Gemeinsame Regeln „Merge-Reihenfolge“ in allen Plänen; `m35-merge` Z. 44; `m35-plex` `roadmap:` leer; ROADMAP Z. 251 |
| M-8 Token-Log-Test | aufgenommen | `m35-plex` Z. 10 (`tests/Snugshelf.IntegrationTests/Import/Plex/`), Z. 21 („nie in einer URL“), Z. 28 |
| N-1 Doku-Stand Schnittstelle | aufgenommen | IMPORT Z. 21 bis 35; D92 auf `SourceItem.AddedAt` |
| N-2 Doppelfolgen | **nur als Fertig-Kriterium** | `m35-merge` Z. 42 („nicht doppelt; Regel im eigenen Abschnitt festhalten“), keine Regel → R-M1 |
| N-3 Fehlercodes | aufgenommen | `source_unauthorized`, `token_required` in `ImportErrors` und Texten; `m35-sources` Z. 21 (`request.bad_request` für `MaxImportAgeHours`) |
| N-4 Client-Events | aufgenommen | `m35-merge` Z. 28; `m35-web` Z. 23 |
| N-5 `IUserExportPart` | aufgenommen | `m35-sources` Z. 29, 41 (Offen) |
| N-6 `shared` von `m35-plex` | aufgenommen | `m35-plex` Z. 11 ohne OpenAPI/`schema.gen.ts`/`ImportViews.cs` |
| N-7 Basis ungecommittet | **offen** | Welle 0 ist committet (`67868e8`), Welle 0b liegt ungecommittet im Arbeitsbaum. Die Regel „`git status --porcelain` leer“ steht in allen Plänen und hält den `claim` auf (R-N12) |
| N-8 `rebuild-playcounts` in Blöcken | aufgenommen | `m35-sources` Z. 23 |
| N-9 Ausstiegskriterium < 2 % | aufgenommen | `m35-plex` Z. 29; ROADMAP Z. 251 |

## Hoch

### R-H1: `IHistorySync` hat keinen Weg zur Abbildung `ratingKey` → `SourceItemKey`, Ergebnis wäre still `Current`
- **Fundstelle:** `m35-plex` Z. 25 („`SourceItemKey` über `ratingKey` → Item-Schlüssel des Laufs (D91, Abbildung aus der
  Bibliotheksabfrage im Speicher des Handlers für diese Verbindung)“, „`metadataItemID` bei `SourceItemKeys`“);
  `src/Snugshelf.Import/CLAUDE.md` › „Verträge“ („Der Plex-Handler übersetzt `ratingKey` der History über die Bibliotheksabfrage
  desselben Laufs“); `ImportContracts.cs` Z. 116 bis 124 (`StateQuery.SourceItemKeys` „Nur diese Quell-Items (`IHistorySync`)“) und
  Z. 164 bis 170 (Vertragssatz nur zum Account); `m35-merge` Z. 32 (`IHistorySync`: „inkrementell für die Quell-Items der Items“,
  keine Bibliotheksabfrage, kein `GetAccountsAsync` genannt); D91 („die History liefert nur `ratingKey` … der Handler übersetzt
  über die Bibliotheksabfrage desselben Laufs“); D21 (Löschlauf verlässt sich auf `Current`).
- **Befund:**
  1. `SourceItemKey` ist `<sectionId>:<guid>` und enthält keinen `ratingKey`. Für den Filter `metadataItemID` und für die
     Zuordnung der History-Einträge braucht der Handler die Abbildung aus `GetItemsAsync`. Ein `IHistorySync` direkt nach einem
     Neustart (Singleton leer) oder Stunden nach dem letzten Lauf (Plex-Fix-Match, neuer `ratingKey`) hat sie nicht oder veraltet.
  2. Folge im Handler nach `m35-plex` Z. 25: Einträge ohne Abbildung zählen als `PlaysWithoutSourceItem`, die States sind leer,
     `m35-merge` sieht nichts Neues und meldet `Current`. Der Löschlauf (M4) löscht dann ein Item, das gestern in Plex gesehen
     wurde, genau der Fall, den D21 verhindern soll.
  3. Ebenso offen: Ob `IHistorySync` vor `GetStatesAsync` `GetAccountsAsync` ruft (Vertrag verlangt es, `m35-merge` Z. 32 nennt
     es nicht) und wie es die Accounts ohne Lauf bekommt.
  Beide Pläne laufen parallel, jeder hält seine Lesart für richtig, der Fehler fällt erst in M4 auf.
- **Vorschlag (Welle 0c, ein Satz Vertrag, je eine Zeile Plan):**
  - `ImportContracts.cs` an `GetStatesAsync` ergänzen: „Der Handler verlässt sich nicht auf einen vorherigen `GetItemsAsync`.
    Fehlt ihm eine Abbildung für `query.LibraryKeys` oder `query.SourceItemKeys`, holt er sie selbst (Cache je Verbindung erlaubt,
    nie als Ersatz für eine fehlende Abfrage). Kann er sie nicht holen, wirft er `SourceUnavailableException`, er meldet nie still
    weniger Plays.“ Gleichlautend in `src/Snugshelf.Import/CLAUDE.md` › „Verträge“.
  - `m35-plex` Z. 25: „Abbildung `ratingKey` → `SourceItemKey`: aus der Bibliotheksabfrage desselben Aufrufs oder, falls nicht
    vorhanden, selbst geladen (je Bibliothek aus `query.LibraryKeys`, bei `SourceItemKeys` gezielt).“ Fertig-Kriterium: „States mit
    `SourceItemKeys` ohne vorherigen `GetItemsAsync` (frische Handler-Instanz) liefern dieselben Plays wie nach einem vollen Lauf.“
  - `m35-merge` Z. 32: „`IHistorySync` ruft je Quelle `GetAccountsAsync` und gibt die Accounts an `GetStatesAsync` weiter (wie der
    Lauf), zugeordnete Accounts mit `Unavailable` → `Unreachable`; Test: frische Fake-Quelle ohne vorherigen Lauf.“

## Mittel

### R-M1: Doppelfolgen: Fertig-Kriterium ohne Regel, Lösung berührt Welle-0-Code
- **Fundstelle:** `m35-merge` Z. 21 („die zweite Folge einer Doppelfolge `S01E23-E24` trifft über den Pfad“), Z. 42 („zwei
  Quell-Episoden auf eine Datei und ein Item → `PlayCount` wie bei einem Quell-Item, nicht doppelt; Regel im eigenen Abschnitt
  festhalten“); `m35-plex` Z. 24 („je Folge ein Item auf dieselbe Datei, so wie Plex sie liefert“); IMPORT Z. 129 (140 Fälle);
  ARCHITECTURE Z. 133 (Snugshelf: ein Item je Datei, `IndexNumberEnd` in `ExtraJson`); `Data/History/PlayCountRebuilder`
  (Events + Summe der Offsets aller wirksamen Records, `src/Snugshelf.Data/CLAUDE.md` Z. 12); Gemeinsame Regel „Welle-0-Code nur
  ergänzen: … `IPlayCountRebuilder`“.
- **Befund:** Eine Wiedergabe der Datei erzeugt in Plex zwei Episoden-Einträge (je eigene `viewCount` und vermutlich je einen
  History-Eintrag mit eigenem `historyKey`). Beide Quell-Items treffen dasselbe Snugshelf-Item (eins über Nummern, eins über den
  Pfad). Ergebnis: zwei Records mit je Offset und zwei Import-Events mit verschiedenem `SourceKey` am selben Item, `PlayCount` 2 je
  Wiedergabe. Der Unique-Index greift nicht (verschiedene `SourceKey`). Das Kriterium „nicht doppelt“ verlangt eine Regel für
  Offsets **und** Events. Eine Änderung im Rebuilder wäre Verhaltensänderung an Welle-0-Code, eine Regel im Lauf muss `m35-rematch`
  (Welle 2) identisch nachbauen.
- **Vorschlag (vor dem `claim` im Plantext, D-Nummer im Nachzug):** Regel im Lauf, als öffentlicher Baustein in `Runs/` (z. B.
  `PartEpisodeRule`), den `m35-rematch` mitnutzt: „Treffen mehrere Quell-Items derselben Quell-Bibliothek dasselbe Episoden-Item und
  liegt eins davon über die Nummern (Haupt-Quell-Item), so werden die übrigen `Matched` mit Offset 0; ihre Plays werden geparkt
  geschrieben (`ItemId = null`) und zählen nie, `UnmatchedItems` nennt sie nicht.“ Alternativ bewusst hinnehmen und in IMPORT
  „Zusammenführen“ als bekannte Grenze festhalten (wie „zwei Quellen melden dieselben Plays“, DATA_MODEL Z. 207), dann das
  Fertig-Kriterium Z. 42 streichen. Vorher am Fixture prüfen, ob Plex bei Doppelfolgen wirklich zwei History-Einträge schreibt.

### R-M2: D93 in DATA_MODEL und IMPORT Z. 53 nicht nachgezogen
- **Dokument A** (`docs/features/DATA_MODEL.md` Z. 136): „`Value = <Serien-ID>:<Staffel>:<Episode>:<Episodenordnung>`, die Ordnung als
  neutrales Paar `<Anbieter>.<Typ>` (D48, Abbildung durch den Quell-Handler)“; Z. 74/75 „… und die Episodenordnung der Quelle“.
- **Dokument B** (`SourceSnapshot.cs` Z. 31 bis 55, D93): Schlüssel mit `<Nummerierung>` (`SourceEpisode.Numbering`, bei Plex `file`).
- **Dokument C** (`IMPORT.md` Z. 53): „Der Quell-Handler bildet die Ordnungen seiner Quelle über eine Tabelle auf dieses Paar ab …,
  nicht Abbildbares → `Conflict`“ gegen IMPORT Z. 189 und `m35-plex` Z. 24 („unbekannt → `Ordering = null`“, „eigene IDs
  übersprungen, Nummern und Pfad zählen, kein Fehler“).
- **Folge:** `m35-merge` schreibt `ImportSourceItemKey` über `SearchKeys()` (also `…:file`). `m35-rematch` liest DATA_MODEL und sucht
  mit `…:tvdb.aired` (Ordnung bzw. `FileNumbering`) und findet nichts. Für die Suche gilt nach D93: Serien-Schlüssel mit `file` **oder**
  dem `FileNumbering`-Paar der Bibliothek (`NumbersComparable`).
- **Resolution needed (Welle 0c, nur Doku):** DATA_MODEL Z. 136: „`Value = <Serien-ID>:<Staffel>:<Episode>:<Nummerierung>`,
  `Nummerierung` = `SourceEpisode.Numbering` (`file` oder Paar, D93). Der Neuabgleich sucht mit `file` und mit `FileNumbering` der
  Bibliothek.“ Z. 74/75: „… Staffel- und Episodennummer samt Nummerierung und die Ordnung der eigenen IDs (D93)“. IMPORT Z. 53:
  „nicht Abbildbares → `Ordering = null` (eigene Episoden-IDs zählen nicht, Nummern und Pfad schon, D93)“.

### R-M3: Episoden-IDs: welcher Anbieter folgt `IdsFollow`, und an welcher Serie wird die Ordnung gelesen?
- **Fundstelle:** `IImportMatcher.cs` Z. 33 bis 35 („Bei Episoden nur, wenn `Ordering` gleich `IdsFollow(wirksame Ordnung der Serie,
  FileNumbering)`“); `EpisodeOrderingRules.IdsFollow` Z. 38 bis 47 („bei `file` die Nummerierung der Dateien (die IDs stammen dann aus
  NFOs …)“); IMPORT Z. 53 (Sonarr-NFOs tragen `uniqueid type="tvdb"` nach der Dateinummerierung); `MetadataSettings` (Ordnungen heute
  nur `tmdb.aired`/`file`); `m35-merge` Z. 21; `MatchScope` (nur `LibraryId`, `FileNumbering`).
- **Befund:**
  1. Ein Snugshelf-Episoden-Item unter `tmdb.aired` kann TMDB-IDs nach der TMDB-Ordnung und eine TVDB-ID aus der Sonarr-NFO nach der
     Dateinummerierung tragen, die IDs eines Items folgen also nicht unbedingt **einem** Paar. Plex unter `tmdbAiring` liefert für
     dieselbe Datei TMDB-, TVDB- und IMDb-GUIDs der TMDB-Folge. Weichen TMDB- und TVDB-Ordnung ab, trifft die Plex-TVDB-ID die NFO-TVDB-ID
     einer anderen Datei. Ohne TMDB-ID am Snugshelf-Item (z. B. ohne TMDB-Key) ginge das still auf die falsche Datei, genau der Fall,
     den D93 verhindern soll.
  2. „Wirksame Ordnung der Serie“: Der Matcher kennt aus dem Abbild nur die Serien-IDs der Quelle. Offen ist, ob er die Ordnung der Serie
     des **Kandidaten** (Episode → Staffel → Serie, `Item.ExtraJson`) liest oder die einer über `ShowExternalIds` gefundenen Serie.
- **Vorschlag (Plantext `m35-merge` Z. 21, Regel für den Nachzug als D-Nummer):** „Eigene Episoden-IDs zählen nur für den Anbieter des
  Paars aus `IdsFollow` (`tmdb` bei `tmdb.*`, `tvdb` bei `tvdb.*`), andere Anbieter (`imdb`, der jeweils andere) werden bei Episoden
  übersprungen. Die wirksame Ordnung liest der Matcher an der Serie des Kandidaten (Cache je Serie und Lauf). Treffen zwei Anbieter
  verschiedene Items → `Conflict` (`multiple`).“ Testfall: Snugshelf unter `tmdb.aired` ohne TMDB-ID, NFO-TVDB-ID einer anderen Datei,
  Plex unter `tmdbAiring` → kein Treffer über die ID, Treffer über die Nummern.

### R-M4: Lauf wartet bis zu 6 h auf Scans unter dem Quell-Lock und in einem der 4 Job-Plätze
- **Fundstelle:** `m35-merge` Z. 23 (zuerst `backup` abwarten, dann `IJobLock` `import-source:{id}`), Z. 24 („Vorab: … auf Scans warten
  (`Import:ScanWaitHours`, …)“); IMPORT Z. 41 (Standard 6 h); DATA_MODEL Z. 156 („Höchstens 4 Jobs zugleich, fest“), Z. 113 bis 115
  (`item-purge`/`library-delete` holen `scan:{lib}` und dann die Locks aller Quellen), Z. 175/178 (`cleanup-import-orphans` in der
  nächtlichen Kette unter allen Quell-Locks).
- **Befund:** In der Reihenfolge des Plans hält der Lauf `import-source:{id}` während des Wartens auf Scans. In dieser Zeit warten
  `cleanup-import-orphans` (die Kette steht dahinter, `db-maintenance` fällt aus), `import-purge`, `import-rematch`, `IHistorySync`
  (nur 30 min, dann `Busy`) und `library-delete`/`item-purge` (die dabei schon `scan:{lib}` halten). Dazu belegt der wartende Job einen
  der 4 festen Plätze, vier geplante Läufe blockierten den Scheduler.
- **Vorschlag (Plantext `m35-merge` Z. 23/24):** „Reihenfolge: auf `backup` warten, dann auf Scans warten (ohne Lock, Prüfung alle
  30 s über die Job-Tabelle), erst dann `import-source:{id}` holen und die Scan-Bedingung unter dem Lock einmal erneut prüfen.“ Den
  Platzverbrauch im Plan benennen und für den Nachzug festhalten (Vorschlag: Warten vor dem Einstellen im Zeitplan-Dienst statt im Job).

### R-M5: „Zweiter Lauf → 409 `import.run_active`“ ist über den geteilten Lock nicht entscheidbar
- **Fundstelle:** `m35-merge` Z. 23 („ein Lauf je Quelle, zweiter manueller → 409 `import.run_active`“), Z. 33 (Zeitplan stellt
  `import-run` ein); IMPORT Z. 75 („ein manueller Start während eines geplanten Laufs wird abgelehnt. Während eines Neuabgleichs wartet
  ein manueller Start dagegen“); `JobContracts.cs` (`import-run` weder in `OnePerTarget` noch in `MergeWhileQueued`); ein Lock-Schlüssel
  `import-source:{id}` für Lauf, Neuabgleich, Purge, Aufräumen, `IHistorySync`.
- **Befund:** Am Lock sieht der Lauf nicht, **wer** ihn hält. Die 409 muss also synchron am Endpunkt aus der Job-Tabelle kommen
  (`import-run` mit `TargetId` = Quelle in `Queued`/`Running`), ohne Unique-Index ist das ein Wettlauf zweier `POST`s. Offen ist auch,
  was der Zeitplan tut, wenn schon ein Lauf wartet oder läuft, und was der Job tut, wenn der Lock belegt ist (warten oder scheitern).
  `JobKinds` ist Engpass-Datei („nur Welle 0“), ein Plan darf `import-run` nicht in `OnePerTarget` aufnehmen.
- **Vorschlag (Plantext `m35-merge`):** „`POST /import/runs`: 409 `import.run_active`, wenn ein `import-run` derselben Quelle `Queued`
  oder `Running` ist (Prüfung im Endpunkt, Restfenster akzeptiert, der Lock serialisiert). Im Job auf den Lock **warten**, nie ablehnen.
  Der Zeitplan stellt nichts ein, solange ein `import-run` der Quelle aktiv ist. Test: zwei gleichzeitige `POST` → höchstens ein Lauf
  schreibt zur Zeit, beide Berichte konsistent.“ Falls ein harter Ausschluss gewollt ist: `import-run` in `OnePerTarget` per Welle 0c.

### R-M6: Fake-Quelle hat einen `InstanceKey` für alle Fake-Quellen
- **Fundstelle:** `ImportHarness.cs` Z. 71 bis 91 (`AddFakeSourceAsync(instanceKey)` speichert den übergebenen Schlüssel), Z. 160 und 189 bis
  193 (`TestAsync` liefert immer `InstanceKey` der einen Instanz), Z. 64 (eine `FakeConnection` für alle); `m35-merge` Z. 24 (Lauf prüft die
  Instanz über `CheckExistingAsync`); `m35-sources` Z. 23 (Jobs über alle Quellen); beide Pläne: `ImportHarness.cs` „nur ergänzen“.
- **Befund:** Ein Lauf auf einer zweiten Fake-Quelle endet mit `Failed` (Instanz weicht ab), solange der Test nicht `Fake.InstanceKey`
  umsetzt, und dann scheitert ein Lauf auf `SourceId`. Zwei Quellen gleichzeitig (Locks aufsteigend, „mehrere Quellen für dieselbe
  Bibliothek genügt ein Lauf einer Quelle“, IMPORT Z. 43) sind so nicht testbar. Inhalte (`Items`, `States`) gelten ebenfalls für alle
  Quellen. Reparieren beide Server-Pläne das am selben Typ, kollidieren sie.
- **Vorschlag (Welle 0c, Harness):** Je Fake-Quelle eine eigene URL (`http://fake-<instanceKey>.invalid/`) und in
  `FakeWatchHistorySource` ein `InstanceKeys`-Wörterbuch je URL (Standard `InstanceKey`), dazu optional Inhalte je URL. Kleine Änderung,
  vor dem `claim`.

### R-M7: Gespeicherter Bericht mit allen Ungematchten in der Liste der Läufe
- **Fundstelle:** `ImportViews.cs` Z. 121 bis 150 (`UnmatchedItems` „gespeichert vollständig“, `ImportRunView.Report`);
  `ImportRunEndpoints.cs` Z. 29 bis 32 (`GET /import/runs` → `IReadOnlyList<ImportRunView>`); `m35-merge` Z. 29 (Kürzung nur für
  `GET /import/runs/{id}`); D95 (jüngster Lauf je Quelle bleibt unbegrenzt).
- **Befund:** Ein erster DryRun gegen eine fremde Bibliothek kann zehntausende Ungematchte haben (43.500 Items am echten Server), der
  Bericht wird mehrere MB JSON in `ImportRun.Report`. Liefert die Liste der Läufe je Lauf den Bericht mit, lädt die Admin-Seite (`m35-web`)
  alle Berichte. Welche Form die Liste hat, legt keiner der parallelen Pläne fest.
- **Vorschlag (Plantext `m35-merge` Z. 29 und `m35-web` Z. 23):** „`GET /import/runs` liefert `Report = null` (oder ohne `UnmatchedItems`,
  `UnmatchedItemsTruncated = true`), den Bericht nur `GET /import/runs/{id}`.“ In `m35-web`: „Bericht erst beim Öffnen eines Laufs laden.“
  Messwert im Nachzug: Bericht mit 40.000 Ungematchten (Größe, Schreibzeit, beide Provider).

### R-M8: Anlegen einer Quelle: die Bibliotheks-Zuordnung gibt es erst nach dem Anlegen
- **Fundstelle:** `m35-web` Z. 21 („anlegen (Typ, URL, Token, Bibliotheks-Zuordnung aus `POST …/test`, …)“); `ImportSourceEndpoints.cs`
  Z. 30 bis 57 (`POST /import/sources` testet selbst, `POST /import/sources/{id}/test` nur mit vorhandener Id, keine Test-Route ohne Id);
  `ImportSourceCreate.Libraries` optional.
- **Befund:** Vor dem Anlegen kennt die UI die Quell-Bibliotheken nicht. Der Ablauf geht nur in drei Schritten (anlegen ohne Zuordnung →
  `…/test` → `PUT` mit `Libraries`). Liest `m35-web` den Plan als „erst testen, dann anlegen“, fehlt eine Server-Route, und die darf
  `m35-web` nicht bauen.
- **Vorschlag (Plantext `m35-web` Z. 21):** „Anlegen in zwei Schritten: `POST /import/sources` (Typ, Name, URL, Token), danach
  `POST …/{id}/test` für die Bibliotheken und `PUT …/{id}` mit Zuordnung, Pfad-Mapping und Zeitplan.“ In `m35-sources` Z. 21 ergänzen:
  „`POST /import/sources` ohne `Libraries` ist gültig, Antwort `201` mit `ImportSourceView`.“ Eine Test-Route ohne Id nur per Nachzug.

## Niedrig

- **R-N1 D93 bis D96 ohne Datum:** `docs/OPEN_QUESTIONS.md` Z. 107 bis 110 enden ohne die Spalte `| 2026-11-24 |`, die D90 bis D92 tragen.
- **R-N2 Neue Regeln ohne Tests:** Für `EpisodeOrderingRules` (`IdsFollow`, `NumbersComparable`, `Effective`, `FileNumberingOf`) gibt es keinen
  Test (grep `IdsFollow` in `tests/`: kein Treffer), entgegen der globalen Test-Regel. `NumbersComparable`/`IdsFollow` werfen bei `null`/leer:
  Im Plantext `m35-merge` Z. 21 „`Numbering = null` → Stufe 2 übersprungen, vor dem Aufruf prüfen“. Tests gehören in die Welle 0c
  (`tests/Snugshelf.Core.Tests/EpisodeOrderingRulesTests.cs`).
- **R-N3 `SkippedEntries` ohne Ziel:** `m35-plex` Z. 25 zählt `AddSkippedEntries()`, `ImportRunReport` hat kein Feld. In `m35-merge` Z. 29
  „`SkippedEntries` → `Job.Result` (`import.skipped-entries`)“ festhalten oder Feld im Nachzug.
- **R-N4 Lebensdauer der Account-Tokens:** Vertrag „bis zum Ende des Laufs“ (`ImportContracts.cs` Z. 167), Plan „bis zum nächsten
  `GetAccountsAsync` derselben Verbindung“ (`m35-plex` Z. 23). Tokens archivierter Quellen blieben im Singleton. Vorschlag: Cache mit Ablauf
  (z. B. 1 h) und Verwerfen beim Archivieren nicht nötig, wenn der Ablauf kurz ist; Vertragstext angleichen.
- **R-N5 `ImportHarness.cs` am selben Ende:** In `shared` von `m35-merge` und `m35-sources`, beide „anhängen“ (`m35-merge` Z. 48). Regel
  „Einsortieren statt anhängen“ (ROADMAP Z. 26). Vorschlag: Hilfen als Erweiterungsmethoden in eigenen Dateien der eigenen Ordner
  (`IntegrationTests/Import/Runs/RunHarness.cs`, `…/Sources/SourcesHarness.cs`), `ImportHarness.cs` dann aus beiden `shared` nehmen.
- **R-N6 Reste des E2E in `m35-web`:** `touches` enthält `web/e2e/import.spec.ts`, `shared` `web/playwright.config.ts`, obwohl das E2E im
  Nachzug liegt (Z. 32). Streichen, damit `merge-check` echte Fremdänderungen zeigt.
- **R-N7 Fixtures von `m35-merge`:** `touches` `tests/fixtures/import/`, aber `tests/Snugshelf.IntegrationTests/Snugshelf.IntegrationTests.csproj`
  fehlt in `shared` (heute kopiert kein Test-Projekt `fixtures/import`). Entweder csproj in `shared` oder Fixtures nur aus
  `Snugshelf.Import.Tests` (dessen csproj steht in `shared`; `m35-plex` ändert dieselbe Datei, beide Seiten übernehmen).
- **R-N8 `AddedAt` per `ExecuteUpdate`:** `m35-merge` Z. 23 erhöht `Item.Version` nicht (das tut nur `SaveChanges`). Im Plan: „`Version = Version + 1`
  mitsetzen“. Außerdem Z. 26 („Match: … `AddedAt` über `ApplyImport`“) gegen Z. 27 („Schreiben (nicht beim DryRun)“) klarstellen: DryRun schreibt
  kein `AddedAt`, zählt es nur.
- **R-N9 Texte für `Job.Result`-Schlüssel:** neue Zähler (`import-runs` des Aufbewahrungsschritts, Zähler von `rebuild-playcounts`,
  `cleanup-import-orphans`) erscheinen auf der Aufgaben-Seite roh (`web/CLAUDE.md` „ohne Text roh“), `jobs.json` gehört keinem Plan. Für den Nachzug
  vormerken (unter „Offen“ von `m35-merge`/`m35-sources`).
- **R-N10 Format-Test je Event-Typ:** Der allgemeine Test aus H-1 (jedes `ClientEventTypes`-Event durch `EventStreamEndpoints.Format`) fehlt,
  nur `ImportProgressEvent` ist abgedeckt. Für den Nachzug.
- **R-N11 OpenAPI-Zusammenfassungen und offene Werte:** `createImportSource`/`testImportSource` nennen `import.source_unauthorized` nicht,
  `confirmImportBaseline` nicht `import.run_not_found`. `ImportRunUnmatchedItem.Reason` ist ein freier String (`noMatch`/`multiple`/
  `orderingMismatch`), `m35-web` muss die Werte fest kodieren (in `web/CLAUDE.md` „Listen ohne API-Quelle“ nachtragen). `confirm-baseline`
  auf einen Lauf ohne offene Bestätigung (Baseline schon gesetzt): 409 oder idempotent, im Plan `m35-merge` Z. 30 festlegen.
  `IHistorySync` → `Unreachable` nur für zugeordnete Accounts (`UserId != null`), übersprungene zählen nicht (Z. 32 präzisieren).
- **R-N12 Welle 0b ungecommittet (N-7):** Vor dem ersten `claim` Welle 0b (und 0c) committen; die Regel in den Plänen hält es sonst auf.

## Neue Lücken oder Widersprüche durch Welle 0b (Frage 3, Zusammenfassung)

- **D93 (Numbering/Ordering, `IdsFollow`, `NumbersComparable`):** Code und IMPORT Z. 49/129/189 stimmen, DATA_MODEL Z. 136 und IMPORT Z. 53
  nicht (R-M2). Fachlich offen: IDs je Anbieter und Serie des Kandidaten (R-M3), Doppelfolgen (R-M1), fehlende Tests und `null`-Fall (R-N2).
- **D95 `confirm-baseline`:** stimmig in D95, IMPORT Z. 43, ARCHITECTURE Z. 176, DATA_MODEL Z. 170 (Aufbewahrung), `m35-merge` Z. 30/31,
  `m35-web` Z. 23. Offen nur das Verhalten ohne offene Bestätigung (R-N11).
- **`SourceAccountAccess.Unavailable`:** stimmig in Vertrag, Bericht, Schema (`"unavailable"`), Plänen. Lücke: `IHistorySync` holt
  die Accounts nicht ausdrücklich (R-H1 Punkt 3).
- **Fehlercode-Regel „Server-Pläne schreiben keine Texte“:** in allen vier Plänen und in `ImportErrors.cs` Z. 3 bis 9. Alle Codes, die die Pläne
  nennen, existieren mit Texten in beiden Sprachen (`run_active`, `scan_wait_expired`, `baseline_not_eligible`, `schedule_invalid`,
  `source_unauthorized`, `token_required`, `source_type_unknown` …). Nicht abgedeckt sind nur die `Job.Result`-Zähler (R-N9), die keine
  Fehlercodes sind. `m35-sources` schreibt eigene UI-Texte nur in `account.json` (in seinen `touches`), das ist mit der Regel vereinbar.
- **`touches`/`shared` nach dem Entfernen aus `shared`:** `ImportErrors.cs`, `ItemVisibilityTests.cs`, `JobSchedulerTests.cs`,
  `NightlyChainTests.cs` muss kein Plan mehr ändern (Codes vollständig, Direktleser vorab, Tests vom Handler entkoppelt).
  `WatchHistorySources.cs`, `EpisodeOrderingRules.cs`, `CronPlan.cs` stehen in keinem `shared`, die Pläne nutzen sie nur. Reste: R-N5,
  R-N6, R-N7. Keine Überschneidung der `touches`.

## Urteil (Frage 4)

**not-ready**, wegen R-H1. Nach einer kurzen Welle 0c (Vertragssatz R-H1, Doku R-M2, Harness R-M6, Tests R-N2, Commit R-N12) und den
Plantext-Zeilen zu R-H1 und R-M1 bis R-M8 sind die vier Pläne **parallel ohne Fremdänderung umsetzbar** (ready-with-reservations).
Die Merge-Reihenfolge `m35-plex` → `m35-sources` → `m35-merge` → `m35-web` bleibt sinnvoll; nach H-9 läuft kein Test von `m35-merge`
mehr gegen den echten Plex-Handler.

## Umfang dieses Reviews

- Gelesen: die vier Pläne, das erste Review, die oben genannten Doku-Abschnitte und Code-Dateien vollständig bzw. an den genannten Zeilen.
  Nicht gelesen: `PlayCountRebuilder.cs` im Code (nur über `src/Snugshelf.Data/CLAUDE.md`), `ImportSourceConnections.cs`,
  `SourcePaths.cs`, `ScanTriggerService.cs` außer der Zeitzone, `CronPlanTests.cs` im Detail, ARCHITECTURE außer Z. 176, DELETION_RULES.
- Kein `git diff` ausgeführt, Welle 0b an den Dateien selbst geprüft. Die Pläne unter `.claude/plans/` sind lokal, ihr Stand vor Welle 0b
  war nur über das erste Review zugänglich.
- Keine Websuche (keine neue Fremd-API-Behauptung; R-M1 empfiehlt eine Prüfung am Fixture statt einer Behauptung).
- Vertrauen: hoch für den Status H-1 bis H-9, R-H1 (Plantext und Vertrag direkt verglichen), R-M2, R-M5, R-M6, R-M8; mittel für R-M1
  (Plex-History bei Doppelfolgen nicht gemessen) und R-M3 (Mischung der ID-Herkunft hängt vom Metadaten-Refresh ab, nicht im Code geprüft);
  mittel für R-M4/R-M7 (Betriebsfolgen abgeleitet, nicht gemessen).
