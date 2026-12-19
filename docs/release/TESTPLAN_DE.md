> German version, snapshot of 2026-11-30. The English [TESTPLAN.md](TESTPLAN.md) is the source.

# Release-Testplan

Gilt für jedes Image, das an einen laufenden Betrieb geht. Grundlage: Ausstiegskriterien in [ROADMAP](../ROADMAP.md) (M0 bis M4, M3.5), [DEPLOYMENT](../DEPLOYMENT.md) „Parallelbetrieb“, [DELETION_RULES](../features/DELETION_RULES.md) §Tests, [IMPORT](../features/IMPORT.md), [PLAYBACK](../features/PLAYBACK.md).

**Regeln**
- `- [x]` nur, wenn der Fall **auf dem unten genannten Stand** durchlief: als Test im Testbericht der Pipeline dieses Commits (Status `success`, nicht `skipped`) oder von Hand am genannten Digest. Ein Lauf auf einem älteren Commit zählt nicht und steht als „älterer Stand“ dabei.
- `- [ ]` mit **„von Hand“**: kein automatisierter Test möglich, gehört vor bzw. direkt nach dem Rollout erledigt.
- `- [ ]` mit **„nicht prüfbar“**: lässt sich im Zielbetrieb nicht gefahrlos prüfen (z. B. echtes Löschen). Was ihn freischaltet, steht dabei.
- `- [ ]` mit **„Lücke“**: es fehlt ein Test, der Punkt bleibt offen, bis es ihn gibt.
- Benchmarks (`Category=Benchmark`) laufen nur mit `SNUGSHELF_BENCHMARK=1`. In der CI sind sie übersprungen, Werte nur aus Referenzläufen (DEPLOYMENT „Benchmarks“).
- Das Cluster folgt `:edge` automatisch. Jeder grüne Stand auf `main` geht damit live. Der Stand unten gilt nur für den genannten Digest. Bei jedem neuen Kandidaten wird er neu erhoben.

## Stand: `:edge` vom 2026-11-26

- Commit `59a090e`, Digest `sha256:ee330ac21b5a957e1dc2be19c4ca080b1411aee6e3dfda0923c3cb7063a80158` (aus dem Log von `publish:edge` gelesen).
- Pipeline auf `main` vom 2026-11-26: alle automatischen Jobs grün (`test:server:pg18`, `test:web`, `openapi:check`, `license:check`, `migrations:check`, `gitleaks`, `build:image`, `smoke:image` amd64 und arm64, `e2e`, `scan:trivy`, `privacy-gate`, `publish:edge`). Nur von Hand und nicht gelaufen: `test:server:pg19`, `probe:runner`, `mirror:github`, `ffmpeg:source`, `ffmpeg:source:github`.
- Testbericht: 2.078 Fälle, 2.046 grün, 0 rot, 32 übersprungen. Davon 30 Benchmarks und 2 Rechte-Tests, die unter root nicht greifen (`LibraryFileSystemTests.A_folder_without_write_permission_counts_as_read_only`, `StartupStepTests.Read_only_folder_is_rejected`). Diese zwei liefen am 2026-11-26 lokal auf `59a090e` grün (macOS, ohne root).
- Ziel des Rollouts: **Parallelbetrieb neben Plex**. Plex bleibt führend, Sonarr/Radarr laufen live, Medien sind für Snugshelf read-only eingehängt, Lösch-Regeln **nur im DryRun**.

## 1. Start und Migration (leere DB)

- [x] Neue DB wird migriert und eingetragen, beide Provider: `StartupTests.Fresh_database_is_migrated_and_recorded`
- [x] Zweite Instanz auf derselben DB startet nicht (D26): `StartupTests.Second_instance_on_the_same_database_does_not_start`, `InstanceLockTests.Lock_is_exclusive_per_database_and_freed_on_dispose`
- [x] Verlust des Start-Locks beendet den Server mit Exit-Code: `DatabaseHostTests.Monitor_shuts_down_with_exit_code_only_when_the_lock_is_lost`
- [x] Anderer Provider in `database.lock` bricht ab: `StartupTests.Other_provider_in_database_lock_aborts`
- [x] Postgres nicht erreichbar → eigener Exit-Code, Passwort nicht im Log: `StartupTests.Unreachable_postgres_aborts_with_its_own_code_and_without_the_password`
- [x] `AutoMigrate=false` bricht ab bis `db upgrade`: `StartupTests.Without_auto_migrate_start_aborts_until_db_upgrade`
- [x] Beide Provider haben dieselben Migrationen, kein Modell ohne Migration: Job `migrations:check`
- [x] Image startet mit Postgres und mit SQLite, läuft als UID 1000, `/setup` ohne Token → 403, WebUI aus `/app/wwwroot`, ffmpeg-Encoder und NVDEC vorhanden: Job `smoke:image` (amd64 und arm64)
- [x] Nicht schreibbarer Pflichtordner bricht den Start ab: `StartupStepTests.Read_only_folder_is_rejected` (nur lokal, siehe Stand)
- [x] Schlüssel überstehen einen Neustart, unlesbare Schlüsseldatei bricht mit 74 ab: `KeyStartupTests.Restart_keeps_signing_and_pseudonym_keys`, `KeyStartupTests.Unreadable_key_file_aborts_the_start_with_exit_code_74`
- [ ] Von Hand: Erststart im Zielbetrieb gegen Postgres 18 (leere DB, Connection-String per `_FILE`), `/config` und `/transcode` auf schneller Platte, Pod wird `ready` (`StartupTests.Ready_reports_the_database` belegt nur den Endpunkt)
- [ ] Von Hand: hinter dem Reverse Proxy `Http:TrustedProxies` und `Http:BaseUrl` gesetzt, keine Startwarnung zu Proxies im Admin-Hinweis (Logik: `ForwardedHeaderTests`, `SecurityHeaderTests`)
- [ ] Ein älteres Image gegen ein neueres Schema bricht ab, Server und CLI, Schema unberührt (`IsNewerThanImage` → `SchemaMismatch`, D50): `StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it`. Noch nicht auf dem Stand gelaufen, nur lokal am 2026-11-27 (beide Provider grün, ohne die Prüfung rot mit Exit 0 statt 65). Wichtig für das Zurückrollen bei `:edge`-Folgebetrieb (Matrix unten).
- [ ] Lücke für Folge-Releases: Upgrade einer **befüllten** DB vom vorigen Release auf den neuen Stand. Vorhanden ist nur das Backup vor jeder Migration (`BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema`). Für den ersten Rollout ohne Belang, weil die DB leer ist.

## 2. Auth und öffentlicher Betrieb

- [x] Setup nur mit Token, danach für immer zu: `SetupTests.Setup_needs_the_token_and_closes_for_good_after_the_first_admin`
- [x] Admin aus der Umgebung einmal angelegt, nie überschrieben: `SetupTests.Admin_from_the_settings_is_created_once_and_never_overwritten`
- [x] Access-Token, Refresh, Reuse-Erkennung, Rate-Limits, Security-Header: Klassen `AccessTokenTests`, `RefreshTests`, `RateLimitTests`, `SecurityHeaderTests`, `MediaUrlSignerTests` (alle grün im Bericht)
- [x] Notzugang `admin reset-password` bei laufendem Server, ohne Migration, Code nicht im Log: Job `smoke:image`
- [x] WebUI: Ersteinrichtung, Anmelden, Einladung samt Link kopieren ohne Secure Context: `onboarding.spec.ts` (3 Fälle), `a11y.spec.ts`
- [ ] Von Hand: Anmelden von außen über den Proxy und im LAN über `http://<LAN-IP>` (D36), Einladung eines zweiten Users

## 3. Scan und Metadaten

- [x] Vollscan Filme mit Versionen, Spuren, Untertiteln: `ScanTests.Full_scan_adds_movies_with_versions_streams_and_subtitles`
- [x] 2.000 Dateien < 5 min (Fake-ffprobe): `ScanTests.Two_thousand_files_are_scanned_in_under_five_minutes`
- [x] Parser-Tabelle ≥ 300 Namen: `ParserTableTests.Table_has_at_least_300_names`, `ParserTableTests.Every_row_of_the_table_parses_as_expected`
- [x] Ausgehängter Ordner markiert nichts als fehlend, Massenverlust bricht ab: `ScanTests.Unmounted_folder_marks_nothing_missing_and_notifies_the_admin`, `ScanTests.Mass_loss_aborts_the_scan_without_any_change`
- [x] *arr-`dateAdded` mit einem Massenabruf je Scan: `ScanTests.Arr_date_added_beats_the_mtime_with_one_bulk_call_per_scan`
- [x] Webhook: falsches Secret abgewiesen, 20 Aufrufe → ein Teil-Scan: `ArrTests.Webhook_rejects_missing_and_wrong_secrets_and_throttles`, `ArrTests.Twenty_webhooks_become_one_partial_scan_and_paths_outside_are_ignored`
- [x] Altersfreigabe in Hub, Raster, Suche und Bild: `age.spec.ts` (2 Fälle)
- [x] Großer Scan verliert keinen Refresh (Job.Parameters ≤ 100.000 Zeichen, nur oberste Ebene, darüber ganze Bibliothek): `RefreshEnqueueTests.A_scan_with_more_episodes_than_the_id_limit_refreshes_just_its_shows`, `JobSchedulerTests.Refresh_requests_beyond_the_id_limit_merge_into_a_library_refresh` (beide Provider, 2026-11-27)
- [x] Automatisches Match nimmt den wahrscheinlichsten Titel (D117): `TmdbClientTests.Search_*` (4 Tests, 2026-11-27)
- [x] Von Hand nach dem Ausrollen: „Metadaten aktualisieren“ für Serien und Anime, danach Zahl der Ungematchten (vorher Serien 392 von 413, Anime 317 von 382). Lauf 2026-11-27 auf `c29bd11` (Refresh Serien, Anime und Filme `Succeeded`): ungematcht oberste Ebene Serien 16 von 413, Anime 6 von 382, Filme 15 von 1216 (unmittelbar vorher, nach Refreshs mit altem Stand: 104, 66, 18). bei Serien knapp die Hälfte des Rests Ordner mit Länderzusatz `(US)`/`(DE)`
- [x] Fehltreffer beim Automatch von Serienordnern ohne Jahr mit „ - “ (Lauf 2026-11-27, etwa 40 von 671 Treffern): `VideoNames.ParseName` schneidet ohne Jahr am ersten „ - “ ab („Titel - Version“), dadurch z. B. alle 8 `Star Trek - …` → Star Trek (1966), `NCIS - …` → NCIS, `Re - ZERO, …` → „RE: European Stories“. Nach dem Parser-Fix betroffene Items neu matchen und erneut zählen. Lauf 2026-11-28 auf `c8c4429` (Digest `sha256:9534c706…`, Pipeline grün): „Metadaten aktualisieren“ Anime 4:14 min, Serien 8:42 min, beide `Succeeded`, `versions-ambiguous` Serien 2, Anime 0 (vorher 20), `versions-merged` 0. Oberste Ebene Serien und Anime: gematcht 790 von 795 (vorher 777), tmdb-ID mehrfach in einer Bibliothek 4 IDs mit 8 Items (vorher 16 mit 46), Ordner passt nicht zum Titel 13 (vorher 49, Rest Übersetzungen und Schreibweisen). 55 Items neu gematcht, alle `Star Trek - …`, `The Walking Dead - …`, `Law & Order - …`, `Re - ZERO` richtig. Übrig: `NCIS - Hawai'i` → NCIS trotz neuem Suchbegriff (TMDB schreibt „Hawaiʻi“ mit ʻOkina, Suchregel D117, nicht der Parser). Die übrigen 3 Mehrfach-IDs sind doppelte Ordner mit und ohne Jahr (`Black Knight`, `BattleBots`) bzw. derselbe Ordner auf zwei Platten (`Arcane`)
- [x] Parser behält „ - “ in Serienordnern ohne Jahr, Neu-Match bei geändertem Suchbegriff (D119): `ParserTableTests` (8 neue Zeilen), `RematchTests` (6 Tests, beide Provider, 2026-11-28). Zählung nach dem Ausrollen im Punkt darüber
- [x] Sprache der Metadaten als Server-Einstellung, Englisch als Ersatz, Poster der Kandidaten über Snugshelf (D120): `TmdbLanguageTests` (13), `MetadataLanguagesTests`, `MediaUrlSignerTests.Provider_*` und `Image_token_signs_the_same_data_as_before_provider_images` (alte Bild-URLs bleiben gültig), `MetadataLanguageTests` (Integration, Admin/User/ohne Anmeldung, Poster mit falschem Token, falschem Pfad, TMDB-Fehler), `settings.test.tsx`, E2E `admin.spec.ts` (2026-11-28)
- [x] Von Hand nach dem Ausrollen: Server-Sprache auf Deutsch, „Metadaten aktualisieren“ für eine Bibliothek, Titel und Beschreibungen deutsch, Anime ohne deutsche Übersetzung englisch statt japanisch, Fix-Match-Dialog zeigt Poster (mit echtem TMDB-Key, im Test nur per Fake). Sprache erledigt 2026-11-28 auf `c8c4429` (Server-Sprache `de-DE` bleibt, Refresh Anime 4:26 min, Serien 7:23, Filme 10:01, alle `Succeeded`): Beschreibungen deutsch (Filme 1.202 von 1.216, Serien 387 von 413, Anime 378 von 382), Anime-Titel ohne deutsche Übersetzung englisch, kein japanischer Titel und keine japanische Beschreibung mehr (nur 4 One-Piece-Staffeln mit „～“ im Text), kein leerer Folgentitel. Übrige „Folge N“ (Serien 819, Anime 102) nur bei Serien, die auch auf Englisch nur „Episode N“ haben (Stichprobe The Last Kingdom, After Life, Alice in Borderland, `Big Mouth (2022)`). Fix-Match-Dialog zeigt Poster (von Hand bestätigt, im Log `GET /images/tmdb/…` und `…/match/candidates` mit 200, 5 Fix-Matches mit 202)
- [x] Merkliste/Favoriten als Seiten, Personen-Bios, Discover mit Merkliste ohne Item, Aufgaben von Hand (D127): `DiscoverTests` (3, beide Provider), `WatchlistTests.Items_filter_by_own_watchlist_and_favorites_across_libraries`, `JobSchedulerTests.Library_jobs_start_by_hand_for_one_or_every_library`, `DiscoverPathTests`, WebUI `discover.test.tsx`, `stateList.test.tsx`, `people.test.tsx`, `jobs.test.tsx`, E2E `browse.spec.ts` (Staffel-Auswahl), `a11y.spec.ts` (neue Seiten)
- [ ] Von Hand nach dem Ausrollen (mit echtem TMDB-Key): Discover zeigt Filme, Serien und Anime je Liste mit Postern, ein Titel im Regal trägt „Im Regal“; Merken eines fehlenden Titels erscheint unter „Noch nicht im Regal“; eine Personenseite zeigt Biografie und Lebensdaten auf Deutsch (sonst Englisch); Aufgaben-Seite startet „Vorschaubilder erzeugen“ für alle Bibliotheken
- [ ] Benchmarks B1 bis B7 (50.000 Dateien, Ströme, Cache, Poster, Refresh-Pfad, *arr-Massenabruf): älterer Stand (`f7ab27d`, 2026-11-21), auf `59a090e` nicht gelaufen
- [ ] Von Hand: Erst-Scan der echten Bibliotheken (mehrere Ordner auf mehreren Platten, read-only), Dauer und Quote ungematchter Items notieren, Pfad-Mapping und Verbindungstest der *arr-Instanzen grün
- [ ] Von Hand: Webhook in Sonarr und Radarr **zusätzlich** zum Plex-Connector anlegen, ein Download löst einen Teil-Scan aus

## 4. Wiedergabe und Transcode

- [x] Direct Play, Remux, Transcode mit echten Medien im Browser: `playback-media.spec.ts` (Direct Play, Remux, Transcode, Aktivität)
- [x] Session-Limits, eine Session je Device, Widerruf: Klassen `SessionLimitTests`, `SessionLifecycleTests`, `SessionRevocationTests`, `PlaybackFlowTests`, `TranscodeTests`
- [x] Player nach 429 und Admin-Stopp: `player.spec.ts` (4 Fälle)
- [x] Wiedergabe nach Abmelden und Neuanmelden auf demselben Device (Befund 2026-11-29: `decide` sperrte jedes einmal abgemeldete Device dauerhaft mit 401 `auth.token_revoked`): `PlaybackFlowTests.After_logout_a_new_login_of_the_same_device_can_play_again`
- [ ] Von Hand nach dem Rollout: im Safari mit dem zuvor gesperrten Device (Websitedaten nicht gelöscht) neu anmelden und abspielen
- [ ] Transcode-Start < 3 s mit NVENC: älterer Stand (PLAYBACK „Transcode-Start mit NVENC“), auf `59a090e` nicht gelaufen
- [ ] Von Hand: GPU im Pod sichtbar, ein Transcode läuft mit NVENC (Admin „Aktivität“ nennt den Encoder)
- [ ] Von Hand: NVENC-Sitzungslimit mit Plex geteilt. Bei vollem Limit fällt Snugshelf je Session auf Software zurück, Plex-Transcodes laufen weiter
- [ ] Von Hand: Direct Play einer großen 4K-Datei über den Proxy von außen

## 5. Import aus Plex (nur lesend)

- [x] Zweimal importieren = einmal: `ImportRunTests.Importing_twice_is_importing_once_and_offsets_follow_D31`
- [x] < 2 % Ungematchte gegen aufgezeichnete Plex-Antworten: `PlexExitCriterionTests.Recorded_plex_answers_match_more_than_98_percent_by_path_and_a_second_run_changes_nothing`
- [x] Doppelfolge zählt einmal: `PlexExitCriterionTests.Recorded_double_episode_plays_count_once_and_park_the_entry_of_the_second_episode`
- [x] Quelle anlegen prüft die Verbindung, gibt das Token nie zurück: `ImportSourceLifecycleTests.Create_tests_the_source_and_never_returns_the_token`
- [x] Inkrementeller Sync, nicht erreichbare Accounts gemeldet: `ImportMatchingAndSyncTests.History_sync_reads_new_plays_and_reports_unreachable_accounts`
- [x] plex.tv nicht erreichbar → nur der Owner lesbar: `PlexStatesTests.Plex_tv_down_makes_everyone_but_the_owner_unavailable_and_reads_them_from_the_history`
- [x] Laufende Sessions der Quelle werden gelesen: `PlexStatesTests.Active_sessions_map_user_and_item`
- [x] Admin-Seite Import, DryRun mit Bericht und manuelle Zuordnung: `import.spec.ts` (2 Fälle)
- [ ] Neuabgleich-Benchmark B8 < 60 s: älterer Stand (`efa38f4`, 2026-11-26)
- [ ] Snugshelf schreibt nie in Plex: `PlexReadOnlyTests.Source_setup_import_run_history_sync_and_sessions_send_only_get_requests` (Wächter vor dem Fake-Plex beantwortet jede andere Methode als `GET` mit 405, über Anlegen, vollen Lauf, `IHistorySync` samt `/status/sessions` und plex.tv). Noch nicht auf dem Stand gelaufen, nur lokal am 2026-11-27 (beide Provider grün, mit `POST` auf `status/sessions` rot)
- [ ] Von Hand: Quelle gegen den echten Plex mit `ParallelMode` anlegen, erst DryRun, Quote und Account-Zuordnung prüfen, dann Lauf. `HistoryBaselineAt` ist danach gesetzt
- [ ] Von Hand: Zeitplan nachts, ein Lauf läuft durch, Plex bleibt dabei bedienbar

## 6. Lösch-Regeln (im Parallelbetrieb nur DryRun)

Ausstiegskriterium M4: jeder Fall aus DELETION_RULES §Tests hat einen grünen Test. Zuordnung auf `59a090e` (alle grün im Bericht):

- [x] Regelauswertung tabellengetrieben: Klasse `CleanupEvaluatorTests`
- [x] Pending → Keep → kein Löschen, Pending → Delete, echtes Dateisystem: `CleanupEndToEndTests.Pending_then_keep_never_deletes_and_pending_without_keep_is_deleted_from_disk_and_library`
- [x] Mount fehlt → Abbruch: `CleanupEndToEndTests.A_missing_mount_stops_the_run_before_anything_is_moved_and_the_next_run_after_remount_moves_to_the_trash`
- [x] Pfad-Traversal → Abbruch: `FileActionTests.Path_traversal_fails_and_deletes_nothing`
- [x] `DeleteViaArr` Scope Staffel nur `episodefile`s mit vollem `seasons`-Array: `DeleteViaArrTests.Season_scope_deletes_only_the_season_files_and_sends_the_full_seasons_array`
- [x] Pfad- oder Größenabweichung → FAILED: `DeleteViaArrTests.A_size_or_path_mismatch_fails_without_any_delete`
- [x] Nie `deleteFiles=true` auf `/movie` oder `/series`: `DeleteViaArrTests.Exit_criterion_no_scenario_ever_deletes_an_entry_with_its_files`, `DeleteViaArrTests.The_D20_check_catches_a_delete_with_files`, `CleanupEndToEndTests.A_real_run_against_recorded_arr_answers_deletes_only_files_and_never_sends_delete_files_true`
- [x] Papierkorb-Restore während `trash-purge` → 409: `TrashTests.Restore_while_the_trash_is_purged_answers_409_trash_busy`
- [x] `DELETE /cleanup/trash/{id}` → Job: `TrashTests.Delete_of_an_entry_answers_202_and_the_job_purges_it`
- [x] Restore, danach kein `EXECUTING` ohne Freigabe: `CleanupEndToEndTests.After_db_restore_no_candidate_executes_until_the_paused_run_is_discarded`
- [x] Archiv mit `Limits`-Lauf → genau ein angehaltener Lauf: `CleanupLifecycleTests.Restore_pauses_exactly_one_run_per_armed_rule`, `CleanupLifecycleTests.Restore_without_paused_run_creates_one_waiting_for_approval`
- [x] `FilesDeleted` → Unmonitor vor der Freigabe: `CleanupPausedRunTests.A_restore_paused_rule_runs_only_unmonitors_until_approve_which_evaluates_anew`
- [x] Angehaltenen Lauf verwerfen → `PENDING`, nächster Lauf startet: `CleanupPausedRunTests.Discarding_a_paused_run_keeps_candidates_pending_and_the_next_run_starts`
- [x] `TrashEntry` ohne Datei → `PurgedAt`, Datei ohne Eintrag bleibt liegen: `TrashTests.Nightly_purge_marks_entries_without_file_and_reports_files_without_entry`
- [x] Quelle nicht erreichbar → PENDING: `CleanupParallelModeTests.An_unreachable_source_keeps_its_candidates_pending_with_a_notice`
- [x] Laufende Session in der Quelle → kein Löschen: `CleanupParallelModeTests.A_running_playback_in_the_source_holds_back_only_that_item`
- [x] Zwei Quellen, eine nicht erreichbar → PENDING: `CleanupParallelModeTests.Of_two_sources_one_busy_keeps_the_candidates_pending`
- [x] Historien-Regel ohne `HistoryBaselineAt` nicht scharf: `CleanupRuleApiTests.Arm_needs_history_baseline_and_passes_the_action_code`
- [x] Leere Zählmenge → `allUsers` falsch: `CleanupEvaluatorTests.Empty_count_set_makes_all_users_false_not_trivially_true`
- [x] Plex-only-User im `ParallelMode` blockiert `allUsers`: `CleanupEvaluatorTests.Plex_only_user_in_parallel_mode_counts_and_blocks_all_users`
- [x] Dauer-Refresh ohne Login seit 120 Tagen zählt: `CleanupEvaluatorTests.Token_refresh_without_login_for_120_days_counts_as_active`
- [x] Feste Auswahl mit gesperrtem User → DryRun: `CleanupContractTests.A_disabled_user_in_a_fixed_set_puts_the_rule_into_dry_run`, `CleanupRunnerTests.An_explicit_rule_with_a_disabled_user_goes_back_to_dry_run_and_creates_no_candidate`
- [x] Gast bei `ExcludeGuests` zählt nicht: `CleanupEvaluatorTests.Guests_do_not_count_with_exclude_guests_and_count_without`
- [x] Gesperrter User mit Zuordnung zählt nicht: `CleanupEvaluatorTests.Disabled_user_with_parallel_mapping_never_counts`
- [x] Gesehen vor `ReactivatedAt` zählt nicht: `CleanupEvaluatorTests.Watched_before_reactivation_does_not_count`
- [x] Zwei Regeln → ein Kandidat, längste Schonfrist: `CleanupContractTests.Two_rules_make_one_candidate_with_the_longest_grace_and_the_gentlest_action`
- [x] `MoveToTrash` mit EXDEV → FAILED: `FileActionTests.Exdev_fails_the_candidate_and_leaves_the_source_untouched`
- [x] Behalten auf unsichtbares Item → 404: `KeepAndHubTests.Keeping_an_invisible_item_answers_404_and_locked_by_a_user_403`
- [x] Kontingent erreicht → 409: `KeepAndHubTests.A_guest_keeps_twenty_items_the_21st_is_refused_and_expired_marks_and_updates_do_not_count`
- [x] Abbruch nach `DELETE episodefile` → Neustart setzt beim Unmonitor fort: `DeleteViaArrTests.An_abort_after_the_deletes_resumes_at_the_unmonitor_and_the_open_duty_is_processed`, `CleanupEndToEndTests.A_restart_after_delete_episodefile_resumes_at_the_unmonitor_without_a_second_delete`
- [x] 404 von *arr auf geprüfte Datei-ID → neuer Abgleich: `DeleteViaArrTests.A_404_on_a_verified_file_compares_again_and_stops_on_an_upgrade`
- [x] Reaktivierter Film trifft „nie gesehen + 30 Tage“ erst nach 30 Tagen: `CleanupEvaluatorTests.Reactivated_film_matches_never_watched_plus_30_days_only_30_days_after_reactivation`
- [x] Restore auf belegten Pfad → 409: `TrashTests.Restore_onto_an_occupied_path_answers_409_and_leaves_the_file_in_the_trash`
- [x] `watchedDaysAgo` ab dem letzten User: `CleanupEvaluatorTests.Watched_days_ago_counts_from_the_last_user_who_finished`
- [x] Kinderkonto blockiert FSK-18-Film nicht: `CleanupEvaluatorTests.Child_account_does_not_block_an_adult_film_and_is_not_waited_for`
- [x] `Include`-User ohne Zugriff zählt nicht: `CleanupEvaluatorTests.Include_user_without_access_to_the_item_library_does_not_count`
- [x] Item für niemanden sichtbar → `allUsers` falsch: `CleanupEvaluatorTests.Item_visible_to_nobody_in_the_count_set_does_not_match_all_users`
- [x] Inaktiver `Include`-User blockiert: `CleanupEvaluatorTests.Include_user_inactive_for_200_days_who_has_not_watched_blocks_all_users`
- [x] Gesperrter `Include`-User zählt nicht: `CleanupEvaluatorTests.Disabled_include_user_does_not_count`
- [x] `Include`-Gast zählt trotz `ExcludeGuests`: `CleanupEvaluatorTests.Include_guest_counts_despite_exclude_guests`
- [x] FSK-16-Episode in FSK-12-Serie, Scope `Show`: `CleanupEvaluatorTests.Show_with_an_episode_above_the_child_age_counts_as_watched_by_the_child`
- [x] Admin-Schutz eines gesperrten oder gelöschten Admins bleibt: `CleanupMatcherTests.Item_ids_limit_the_check_and_locked_keeps_of_disabled_or_deleted_admins_still_hold`, `CleanupDataTests.Deleting_a_user_removes_marks_with_audit_and_keeps_admin_protection`
- [x] Zweiter Admin-Schutz → genau ein `Locked`: `KeepAndHubTests.A_second_admin_lock_keeps_exactly_one_locked_mark_which_only_admins_remove`

Für den Parallelbetrieb:
- [x] DryRun legt keinen Kandidaten an: `CleanupRunnerTests.A_dry_run_records_run_items_and_creates_no_candidate`
- [x] `DeleteFiles`/`MoveToTrash` lassen sich auf read-only-Mounts nicht scharf schalten: `LibraryFileSystemTests.Arming_checks_every_folder_for_both_file_actions`, dazu `LibraryFileSystemTests.A_folder_without_write_permission_counts_as_read_only` (nur lokal, siehe Stand)
- [x] WebUI Regel aus Vorlage, Vorschau, Kandidaten, Papierkorb: `cleanup.spec.ts` (6 Fälle)
- [ ] Von Hand: nach dem Rollout und nach jedem `:edge`-Wechsel steht jede Regel unter `GET /api/v1/cleanup/rules` im DryRun, keine ist scharf
- [ ] Von Hand: Vorschau einer Vorlage gegen die echten Bibliotheken mit der Plex-Historie, „wartet auf“ nennt die erwarteten User
- [ ] Nicht prüfbar im Parallelbetrieb: `DeleteViaArr` gegen die echten Sonarr/Radarr. Freigeschaltet erst, wenn das andere Lösch-Werkzeug abgeschaltet ist und eine einzelne Regel mit Limit 1 scharf geht (DEPLOYMENT „Parallelbetrieb“)

## 7. Backup und Restore

- [x] Backup in leere DB zurückgespielt, mit Zeilen und entschlüsselbarem Secret: `BackupRestoreTests.Backup_restores_into_an_empty_database_with_rows_and_a_decryptable_secret`
- [x] Restore über eine benutzte DB sichert sie vorher, Nachlauf beim nächsten Start: `BackupRestoreTests.Restore_over_a_used_database_saves_it_first_and_the_next_start_runs_the_follow_up`
- [x] Abgebrochener Restore blockiert den Start: `BackupRestoreTests.Unfinished_restore_blocks_start_and_commands_until_restore_runs_again`
- [x] Backup-Job schreibt Archive und hält `KeepCount`: `BackupRestoreTests.Backup_job_writes_archives_and_keeps_backup_keep_count`
- [x] Backup vor jeder Migration: `BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema`
- [x] Restore mit einer Rolle, der nur ihre Tabellen gehören (Postgres): `PostgresRestoreRoleTests.Restore_works_for_a_role_that_owns_only_its_tables`
- [ ] Von Hand: das erste nächtliche Backup liegt in `/config/backups` und wird vom Backup des Betriebs mitgenommen
- [ ] Von Hand: Probe-Restore eines echten Archivs in eine Wegwerf-Instanz (eigene DB, nie gegen die laufende), Start mit widerrufenen Anmeldungen

## Mischstände im Parallelbetrieb

Wer liest und schreibt was ab dem Rollout. Snugshelf „alt“ gibt es nicht (leere DB). „Neu“ = der Stand oben, danach jeder grüne `:edge`.

| Komponente | liest | schreibt | Beleg | Risiko und Vorschlag |
|---|---|---|---|---|
| Snugshelf → Medien | alle Bibliotheksordner (Scan, ffprobe, Wiedergabe) | nichts: Mounts read-only, Datei-Aktionen lassen sich dort nicht scharf schalten | `LibraryFileSystemTests.Arming_checks_every_folder_for_both_file_actions` | Erst-Scan und ffprobe lesen auf denselben Platten wie Plex: Erst-Scan außerhalb der Hauptzeit starten |
| Snugshelf → Plex | Bibliotheken, Historie, `/status/sessions`, Accounts über plex.tv, nur `GET` | nichts | `PlexReadOnlyTests` (§5, noch nicht auf dem Stand gelaufen) | Das Plex-Token hat volle Rechte, Snugshelf speichert es. Vor dem Anlegen der Quelle muss der Test in der Pipeline des Kandidaten grün sein |
| Plex → Medien | wie bisher | wie bisher | – | `.snugshelf-trash` entsteht erst mit `MoveToTrash`, im DryRun nie |
| Snugshelf → Sonarr/Radarr | `dateAdded`, Dateien, `monitored` | nur `DeleteViaArr` und Unmonitor (`Cleanup/Actions/DeleteViaArr`), im DryRun nie | `ArrTests.Client_reads_files_monitored_state_and_finds_entries_without_writing`, `CleanupRunnerTests.A_dry_run_records_run_items_and_creates_no_candidate` | Scharfschalten ist ein Klick. Nach jedem Rollout prüfen, dass alle Regeln im DryRun stehen (§6) |
| Sonarr/Radarr → Snugshelf | – | Webhook (zusätzlich zum Plex-Connector) | `ArrTests.Twenty_webhooks_become_one_partial_scan_and_paths_outside_are_ignored` | Ist Snugshelf nicht erreichbar, meldet *arr den Connector als fehlerhaft. Den Plex-Connector berührt das nicht (von Hand beim Anlegen prüfen) |
| bestehendes Lösch-Werkzeug → Medien | – | löscht weiter | Scan: `CleanupScanTests.Self_deleted_files_are_removed_at_once_without_mass_loss`, `ScanTests.Mass_loss_aborts_the_scan_without_any_change` | Snugshelf sieht Löschungen als `MissingSince`. Eine große Löschwelle kann den Massenverlust-Schutz auslösen (Scan bricht ohne Änderung ab, Admin-Hinweis) |
| GPU | – | NVENC-Sessions | nur von Hand (§4) | Geteiltes Sitzungslimit: Snugshelf fällt auf Software zurück und belegt dann CPU, die Plex fehlt. `MaxTranscodes` niedrig ansetzen |
| Snugshelf neu → neuer (`:edge`) | DB-Schema | Migration beim Start, vorher Backup | `BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema` | Jeder grüne `main`-Stand geht ungeprüft live, eine Migration ist danach nur per Restore umkehrbar. Ein älteres Image gegen ein neueres Schema bricht ab (`StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it`, §1, noch nicht auf dem Stand gelaufen). Zurückrollen = alten Digest pinnen + `db restore` des Backups von vor der Migration |
| Snugshelf ↔ eigene Clients | – | – | – | Nur WebUI aus demselben Image, kein Mischstand zwischen Client- und Server-Version |
