# Release test plan

Applies to every image that goes to a running operation. Basis: exit criteria in [ROADMAP](../ROADMAP.md) (M0 to M4, M3.5), [DEPLOYMENT](../DEPLOYMENT.md) "Parallel operation", [DELETION_RULES](../features/DELETION_RULES.md) section Tests, [IMPORT](../features/IMPORT.md), [PLAYBACK](../features/PLAYBACK.md).

**Rules**
- `- [x]` only if the case ran **on the state named below**: as a test in the test report of the pipeline of this commit (status `success`, not `skipped`) or by hand on the named digest. A run on an older commit does not count and is marked "older state".
- `- [ ]` with **"by hand"**: no automated test possible, belongs to be done before or right after the rollout.
- `- [ ]` with **"not checkable"**: cannot be checked safely in the target operation (e.g. real deletion). What unlocks it is stated alongside.
- `- [ ]` with **"gap"**: a test is missing, the item stays open until there is one.
- Benchmarks (`Category=Benchmark`) run only with `SNUGSHELF_BENCHMARK=1`. In CI they are skipped, values only from reference runs (DEPLOYMENT "Benchmarks").
- The cluster follows `:edge` automatically. Every green state on `main` thus goes live. The state below applies only to the named digest. It is collected anew for every new candidate.

## Status: `:edge` of 2026-11-26

- Commit `59a090e`, digest `sha256:ee330ac21b5a957e1dc2be19c4ca080b1411aee6e3dfda0923c3cb7063a80158` (read from the log of `publish:edge`).
- Pipeline on `main` of 2026-11-26: all automatic jobs green (`test:server:pg18`, `test:web`, `openapi:check`, `license:check`, `migrations:check`, `gitleaks`, `build:image`, `smoke:image` amd64 and arm64, `e2e`, `scan:trivy`, `privacy-gate`, `publish:edge`). Only by hand and not run: `test:server:pg19`, `probe:runner`, `mirror:github`, `ffmpeg:source`, `ffmpeg:source:github`.
- Test report: 2,078 cases, 2,046 green, 0 red, 32 skipped. Of these 30 benchmarks and 2 permission tests that do not apply under root (`LibraryFileSystemTests.A_folder_without_write_permission_counts_as_read_only`, `StartupStepTests.Read_only_folder_is_rejected`). These two ran green locally on 2026-11-26 on `59a090e` (macOS, without root).
- Goal of the rollout: **parallel operation next to Plex**. Plex stays leading, Sonarr/Radarr run live, media are mounted read-only for Snugshelf, deletion rules **only in DryRun**.

## 1. Start and migration (empty DB)

- [x] New DB is migrated and recorded, both providers: `StartupTests.Fresh_database_is_migrated_and_recorded`
- [x] Second instance on the same DB does not start (D26): `StartupTests.Second_instance_on_the_same_database_does_not_start`, `InstanceLockTests.Lock_is_exclusive_per_database_and_freed_on_dispose`
- [x] Loss of the start lock ends the server with an exit code: `DatabaseHostTests.Monitor_shuts_down_with_exit_code_only_when_the_lock_is_lost`
- [x] Other provider in `database.lock` aborts: `StartupTests.Other_provider_in_database_lock_aborts`
- [x] Postgres not reachable -> own exit code, password not in the log: `StartupTests.Unreachable_postgres_aborts_with_its_own_code_and_without_the_password`
- [x] `AutoMigrate=false` aborts until `db upgrade`: `StartupTests.Without_auto_migrate_start_aborts_until_db_upgrade`
- [x] Both providers have the same migrations, no model without migration: job `migrations:check`
- [x] Image starts with Postgres and with SQLite, runs as UID 1000, `/setup` without token -> 403, WebUI from `/app/wwwroot`, ffmpeg encoders and NVDEC present: job `smoke:image` (amd64 and arm64)
- [x] A required folder that is not writable aborts the start: `StartupStepTests.Read_only_folder_is_rejected` (local only, see status)
- [x] Keys survive a restart, an unreadable key file aborts with 74: `KeyStartupTests.Restart_keeps_signing_and_pseudonym_keys`, `KeyStartupTests.Unreadable_key_file_aborts_the_start_with_exit_code_74`
- [ ] By hand: first start in the target operation against Postgres 18 (empty DB, connection string via `_FILE`), `/config` and `/transcode` on a fast disk, pod becomes `ready` (`StartupTests.Ready_reports_the_database` evidences only the endpoint)
- [ ] By hand: behind the reverse proxy `Http:TrustedProxies` and `Http:BaseUrl` set, no start warning about proxies in the admin notice (logic: `ForwardedHeaderTests`, `SecurityHeaderTests`)
- [ ] An older image against a newer schema aborts, server and CLI, schema untouched (`IsNewerThanImage` -> `SchemaMismatch`, D50): `StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it`. Not yet run on the state, only locally on 2026-11-27 (both providers green, without the check red with exit 0 instead of 65). Important for rolling back in follow-up `:edge` operation (matrix below).
- [ ] Gap for follow-up releases: upgrade of a **populated** DB from the previous release to the new state. Only the backup before every migration exists (`BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema`). Irrelevant for the first rollout because the DB is empty. Evidence per migration so far: `AddLiveTv` (M6 wave 0, changes the per-device unique index and adds the required column `Role` on `PlaybackSession`): `LiveTvSchemaTests` migrates a database with a session row from the previous migration to `AddLiveTv` on both providers and reads `Role = Normal`; `BackupRestoreTests` rolls `AddLiveTv` back on both providers. `AddSourcePositionRoundStart` (M6 wave 0b, adds the required column `SourcePosition.RoundStartedAt`): `LiveTvSchemaTests` migrates a position row from the previous migration on both providers and reads `RoundStartedAt = UpdatedAt`; `BackupRestoreTests` rolled it back while it was the latest migration. `AddApiKeysAndDeviceCodes` (M5 `m5-devices`, adds `ApiKey` and `DeviceCode` and sets `Platform = 'unknown'` on devices with platform `api-key`): `DeviceSchemaTests` migrates a device row with platform `api-key` from the previous migration on both providers and reads `unknown`, and runs `Down` back to the previous migration and up again; `BackupRestoreTests` rolls back the latest migration, since then this one.

## 2. Auth and public operation

- [x] Setup only with token, then closed for good: `SetupTests.Setup_needs_the_token_and_closes_for_good_after_the_first_admin`
- [x] Admin from the environment created once, never overwritten: `SetupTests.Admin_from_the_settings_is_created_once_and_never_overwritten`
- [x] Access token, refresh, reuse detection, rate limits, security headers: classes `AccessTokenTests`, `RefreshTests`, `RateLimitTests`, `SecurityHeaderTests`, `MediaUrlSignerTests` (all green in the report)
- [x] Emergency access `admin reset-password` with the server running, without migration, code not in the log: job `smoke:image`
- [x] WebUI: first setup, sign in, invitation including copying the link without secure context: `onboarding.spec.ts` (3 cases), `a11y.spec.ts`
- [ ] By hand: sign in from outside via the proxy and in the LAN via `http://<LAN-IP>` (D36), invitation of a second user
- [x] API keys and devices (D138): key check and invalidation (warm cache, restart, race with `decide`), throttling of unknown keys per partition without audit while throttled, `interactive` routes 403 for keys, an admin's key as a non-admin viewer, logins never adopt an API key device, own and admin device lists and revoke with audits: classes `ApiKeyTests`, `ApiKeySecurityTests`, `ApiKeyAdminViewTests`, `DeviceManagementTests`, `InteractivePolicyTests`, `LoginDeviceTests`, `NonAdminViewerTests` (both providers, 2026-12-03)
- [x] Device code login (D138): start, poll, slow_down, lookup, approve, deny, redeem once, races (parallel redeem, parallel approve, parallel login of the approver), expiry, revocation between approval and redemption, throttling of wrong user codes and the open-code caps: classes `DeviceCodeFlowTests`, `DeviceCodeRaceTests`, `DeviceCodeRevocationTests`, `DeviceCodeThrottleTests` (both providers, 2026-12-03)
- [x] WebUI: device code login end to end (approved under `/link`, also through the `verificationUriComplete` link and after a sign-in detour), API key created and deleted in the UI, revoking a signed-in device signs that context out: `devices.spec.ts` (projects `prefix-devices`, `lan-devices`, 2026-12-03)
- [ ] By hand: link a TV app through `/link` behind the reverse proxy

## 3. Scan and metadata

- [x] Full scan of movies with versions, tracks, subtitles: `ScanTests.Full_scan_adds_movies_with_versions_streams_and_subtitles`
- [x] 2,000 files < 5 min (fake ffprobe): `ScanTests.Two_thousand_files_are_scanned_in_under_five_minutes`
- [x] Parser table >= 300 names: `ParserTableTests.Table_has_at_least_300_names`, `ParserTableTests.Every_row_of_the_table_parses_as_expected`
- [x] An unmounted folder marks nothing as missing, mass loss aborts: `ScanTests.Unmounted_folder_marks_nothing_missing_and_notifies_the_admin`, `ScanTests.Mass_loss_aborts_the_scan_without_any_change`
- [x] *arr `dateAdded` with one bulk retrieval per scan: `ScanTests.Arr_date_added_beats_the_mtime_with_one_bulk_call_per_scan`
- [x] Webhook: wrong secret rejected, 20 calls -> one partial scan: `ArrTests.Webhook_rejects_missing_and_wrong_secrets_and_throttles`, `ArrTests.Twenty_webhooks_become_one_partial_scan_and_paths_outside_are_ignored`
- [x] Age rating in hub, grid, search and image: `age.spec.ts` (2 cases)
- [x] A large scan loses no refresh (Job.Parameters <= 100,000 characters, top level only, above that the whole library): `RefreshEnqueueTests.A_scan_with_more_episodes_than_the_id_limit_refreshes_just_its_shows`, `JobSchedulerTests.Refresh_requests_beyond_the_id_limit_merge_into_a_library_refresh` (both providers, 2026-11-27)
- [x] Automatic match takes the most probable title (D117): `TmdbClientTests.Search_*` (4 tests, 2026-11-27)
- [x] By hand after the rollout: `Metadaten aktualisieren` for series and anime, then count of the unmatched (before: series 392 of 413, anime 317 of 382). Run 2026-11-27 on `c29bd11` (refresh of series, anime and movies `Succeeded`): unmatched top level series 16 of 413, anime 6 of 382, movies 15 of 1216 (immediately before, after refreshes with the old state: 104, 66, 18). For series almost half of the rest are folders with a country suffix `(US)`/`(DE)`
- [x] Wrong hits in the automatic match of series folders without a year with " - " (run 2026-11-27, about 40 of 671 hits): `VideoNames.ParseName` cuts at the first " - " without a year ("Title - Version"), so e.g. all 8 `Star Trek - …` -> Star Trek (1966), `NCIS - …` -> NCIS, `Re - ZERO, …` -> "RE: European Stories". After the parser fix, rematch the affected items and count again. Run 2026-11-28 on `c8c4429` (digest `sha256:9534c706…`, pipeline green): `Metadaten aktualisieren` anime 4:14 min, series 8:42 min, both `Succeeded`, `versions-ambiguous` series 2, anime 0 (before 20), `versions-merged` 0. Top level series and anime: matched 790 of 795 (before 777), tmdb ID multiple times in one library 4 IDs with 8 items (before 16 with 46), folder does not match the title 13 (before 49, rest translations and spellings). 55 items rematched, all `Star Trek - …`, `The Walking Dead - …`, `Law & Order - …`, `Re - ZERO` correct. Remaining: `NCIS - Hawai'i` -> NCIS despite the new search term (TMDB writes "Hawai'i" with an 'Okina, search rule D117, not the parser). The other 3 multiple IDs are duplicate folders with and without a year (`Black Knight`, `BattleBots`) or the same folder on two disks (`Arcane`)
- [x] Parser keeps " - " in series folders without a year, rematch on a changed search term (D119): `ParserTableTests` (8 new rows), `RematchTests` (6 tests, both providers, 2026-11-28). Count after the rollout in the item above
- [x] Language of the metadata as a server setting, English as a fallback, posters of the candidates via Snugshelf (D120): `TmdbLanguageTests` (13), `MetadataLanguagesTests`, `MediaUrlSignerTests.Provider_*` and `Image_token_signs_the_same_data_as_before_provider_images` (old image URLs stay valid), `MetadataLanguageTests` (integration, admin/user/without sign-in, poster with wrong token, wrong path, TMDB error), `settings.test.tsx`, E2E `admin.spec.ts` (2026-11-28)
- [x] By hand after the rollout: server language to German, `Metadaten aktualisieren` for one library, titles and descriptions German, anime without a German translation English instead of Japanese, fix-match dialog shows posters (with a real TMDB key, in the test only via fake). Language done 2026-11-28 on `c8c4429` (server language `de-DE` stays, refresh anime 4:26 min, series 7:23, movies 10:01, all `Succeeded`): descriptions German (movies 1,202 of 1,216, series 387 of 413, anime 378 of 382), anime titles without a German translation English, no Japanese title and no Japanese description any more (only 4 One Piece seasons with `～` in the text), no empty episode title. Remaining `Folge N` (series 819, anime 102) only for series that also have only "Episode N" in English (sample The Last Kingdom, After Life, Alice in Borderland, `Big Mouth (2022)`). Fix-match dialog shows posters (confirmed by hand, in the log `GET /images/tmdb/…` and `…/match/candidates` with 200, 5 fix matches with 202)
- [x] Watchlist/favorites as pages, person bios, discover with watchlist without item, jobs by hand (D127): `DiscoverTests` (3, both providers), `WatchlistTests.Items_filter_by_own_watchlist_and_favorites_across_libraries`, `JobSchedulerTests.Library_jobs_start_by_hand_for_one_or_every_library`, `DiscoverPathTests`, WebUI `discover.test.tsx`, `stateList.test.tsx`, `people.test.tsx`, `jobs.test.tsx`, E2E `browse.spec.ts` (season selection), `a11y.spec.ts` (new pages)
- [ ] By hand after the rollout (with a real TMDB key): discover shows movies, series and anime per list with posters, a title on the shelf carries `Im Regal` (On your shelf); watchlisting a missing title appears under `Noch nicht im Regal`; a person page shows biography and life dates in German (otherwise English); the jobs page starts `Vorschaubilder erzeugen` for all libraries
- [ ] Benchmarks B1 to B7 (50,000 files, streams, cache, posters, refresh path, *arr bulk retrieval): older state (`f7ab27d`, 2026-11-21), not run on `59a090e`
- [ ] By hand: first scan of the real libraries (several folders on several disks, read-only), note duration and rate of unmatched items, path mapping and connection test of the *arr instances green
- [ ] By hand: create the webhook in Sonarr and Radarr **in addition** to the Plex connector, a download triggers a partial scan
- [ ] By hand after the rollout of `m6-chapters`: the first start enqueues one `stream-details` job that probes every present file once (chapter candidates at start = sum of the `chapter-*` counters when no scan ran meanwhile, `chapter-probe-unavailable` 0, note the duration); a second start enqueues none when `chapter-probe-timeout` and `chapter-write-failed` were 0, otherwise note the timeout count: hanging files are the documented exception that re-enqueue the job at every start
- [ ] Chapters at scan and backfill (`m6-chapters`): `ChapterScanTests`, `ChapterBackfillTests` (both providers); tick once a pipeline of the merged commit ran them
- [ ] Clips libraries (M6 `m6-clips`): scan of a clips library creates one `Clip` per video file with folder tags and the library default rating, rescans keep manual tags and report `ClipTagsChanged` only on a change, 1,200 reactivated clips in one commit on SQLite: `ClipScanTests` (6, both providers), `ClipsTypeTests`, `ClipRulesTests`, `ParserTableTests` (clip rows)
- [ ] Clip tags and clip API: `PUT /clips/{id}/tags`, `GET /clips`, `GET /clips/tags` with the order 401 -> 403 -> 400 -> 404, paging and filters: `ClipTagApiTests` (5, both providers), `ClipTagSyncTests`, `ClipCursorTests`, `LiveTvApiTests` (clip rows `Implemented`)
- [ ] Clip age rating: library default, override through `contentRating`, default change refreshes without TMDB, fix match refused: `ClipRatingTests` (4, both providers), `ClipSettingsValidatorTests`
- [ ] Clips stay out of browse, facets, unmatched, search, hubs, history, user state, playlists, deletion rules and import, and play like a movie: `ClipBrowseTests` (2), `ClipExclusionTests` (4, both providers); WebUI pickers: `libraries.test.ts`, `pages/libraries.test.tsx`, `pages/browse.test.tsx`, `pages/metadata.test.tsx`
- [ ] Known limit: a moved clip is a new item, its manual tags are lost (decided 2026-12-02, no move detection)

## 4. Playback and transcode

- [x] Direct play, remux, transcode with real media in the browser: `playback-media.spec.ts` (direct play, remux, transcode, activity)
- [x] Session limits, one session per device, revocation: classes `SessionLimitTests`, `SessionLifecycleTests`, `SessionRevocationTests`, `PlaybackFlowTests`, `TranscodeTests`
- [x] Player after 429 and admin stop: `player.spec.ts` (4 cases)
- [x] Playback after signing out and signing in again on the same device (finding 2026-11-29: `decide` permanently blocked every device that had once signed out with 401 `auth.token_revoked`): `PlaybackFlowTests.After_logout_a_new_login_of_the_same_device_can_play_again`
- [ ] By hand after the rollout: in Safari with the previously blocked device (site data not deleted) sign in again and play
- [ ] Transcode start < 3 s with NVENC: older state (PLAYBACK "Transcode start with NVENC"), not run on `59a090e`
- [ ] By hand: GPU visible in the pod, a transcode runs with NVENC (admin `Aktivität` names the encoder)
- [ ] By hand: NVENC session limit shared with Plex. At a full limit Snugshelf falls back to software per session, Plex transcodes keep running
- [ ] By hand: direct play of a large 4K file via the proxy from outside

## 5. Import from Plex (read-only)

- [x] Importing twice = once: `ImportRunTests.Importing_twice_is_importing_once_and_offsets_follow_D31`
- [x] < 2 % unmatched against recorded Plex responses: `PlexExitCriterionTests.Recorded_plex_answers_match_more_than_98_percent_by_path_and_a_second_run_changes_nothing`
- [x] Double episode counts once: `PlexExitCriterionTests.Recorded_double_episode_plays_count_once_and_park_the_entry_of_the_second_episode`
- [x] Creating a source tests the connection, never returns the token: `ImportSourceLifecycleTests.Create_tests_the_source_and_never_returns_the_token`
- [x] Incremental sync, unreachable accounts reported: `ImportMatchingAndSyncTests.History_sync_reads_new_plays_and_reports_unreachable_accounts`
- [x] plex.tv not reachable -> only the owner readable: `PlexStatesTests.Plex_tv_down_makes_everyone_but_the_owner_unavailable_and_reads_them_from_the_history`
- [x] Running sessions of the source are read: `PlexStatesTests.Active_sessions_map_user_and_item`
- [x] Admin page Import, DryRun with report and manual assignment: `import.spec.ts` (2 cases)
- [ ] Rematch benchmark B8 < 60 s: older state (`efa38f4`, 2026-11-26)
- [ ] Snugshelf never writes to Plex: `PlexReadOnlyTests.Source_setup_import_run_history_sync_and_sessions_send_only_get_requests` (guard in front of the fake Plex answers every method other than `GET` with 405, over creation, full run, `IHistorySync` including `/status/sessions` and plex.tv). Not yet run on the state, only locally on 2026-11-27 (both providers green, red with `POST` on `status/sessions`)
- [ ] By hand: create a source against the real Plex with `ParallelMode`, first DryRun, check rate and account assignment, then run. `HistoryBaselineAt` is set afterwards
- [ ] By hand: schedule at night, a run goes through, Plex stays usable meanwhile

## 6. Deletion rules (only DryRun in parallel operation)

Exit criterion M4: every case from DELETION_RULES section Tests has a green test. Assignment on `59a090e` (all green in the report):

- [x] Rule evaluation table-driven: class `CleanupEvaluatorTests`
- [x] Pending -> keep -> no deletion, pending -> delete, real file system: `CleanupEndToEndTests.Pending_then_keep_never_deletes_and_pending_without_keep_is_deleted_from_disk_and_library`
- [x] Mount missing -> abort: `CleanupEndToEndTests.A_missing_mount_stops_the_run_before_anything_is_moved_and_the_next_run_after_remount_moves_to_the_trash`
- [x] Path traversal -> abort: `FileActionTests.Path_traversal_fails_and_deletes_nothing`
- [x] `DeleteViaArr` scope season only `episodefile`s with the full `seasons` array: `DeleteViaArrTests.Season_scope_deletes_only_the_season_files_and_sends_the_full_seasons_array`
- [x] Path or size mismatch -> FAILED: `DeleteViaArrTests.A_size_or_path_mismatch_fails_without_any_delete`
- [x] Never `deleteFiles=true` on `/movie` or `/series`: `DeleteViaArrTests.Exit_criterion_no_scenario_ever_deletes_an_entry_with_its_files`, `DeleteViaArrTests.The_D20_check_catches_a_delete_with_files`, `CleanupEndToEndTests.A_real_run_against_recorded_arr_answers_deletes_only_files_and_never_sends_delete_files_true`
- [x] Trash restore during `trash-purge` -> 409: `TrashTests.Restore_while_the_trash_is_purged_answers_409_trash_busy`
- [x] `DELETE /cleanup/trash/{id}` -> job: `TrashTests.Delete_of_an_entry_answers_202_and_the_job_purges_it`
- [x] Restore, afterwards no `EXECUTING` without approval: `CleanupEndToEndTests.After_db_restore_no_candidate_executes_until_the_paused_run_is_discarded`
- [x] Archive with a `Limits` run -> exactly one paused run: `CleanupLifecycleTests.Restore_pauses_exactly_one_run_per_armed_rule`, `CleanupLifecycleTests.Restore_without_paused_run_creates_one_waiting_for_approval`
- [x] `FilesDeleted` -> unmonitor before approval: `CleanupPausedRunTests.A_restore_paused_rule_runs_only_unmonitors_until_approve_which_evaluates_anew`
- [x] Discard a paused run -> `PENDING`, next run starts: `CleanupPausedRunTests.Discarding_a_paused_run_keeps_candidates_pending_and_the_next_run_starts`
- [x] `TrashEntry` without file -> `PurgedAt`, file without entry stays: `TrashTests.Nightly_purge_marks_entries_without_file_and_reports_files_without_entry`
- [x] Source not reachable -> PENDING: `CleanupParallelModeTests.An_unreachable_source_keeps_its_candidates_pending_with_a_notice`
- [x] Running session in the source -> no deletion: `CleanupParallelModeTests.A_running_playback_in_the_source_holds_back_only_that_item`
- [x] Two sources, one not reachable -> PENDING: `CleanupParallelModeTests.Of_two_sources_one_busy_keeps_the_candidates_pending`
- [x] History rule without `HistoryBaselineAt` not armed: `CleanupRuleApiTests.Arm_needs_history_baseline_and_passes_the_action_code`
- [x] Empty counting set -> `allUsers` false: `CleanupEvaluatorTests.Empty_count_set_makes_all_users_false_not_trivially_true`
- [x] Plex-only user in `ParallelMode` blocks `allUsers`: `CleanupEvaluatorTests.Plex_only_user_in_parallel_mode_counts_and_blocks_all_users`
- [x] Permanent refresh without login for 120 days counts: `CleanupEvaluatorTests.Token_refresh_without_login_for_120_days_counts_as_active`
- [x] Fixed selection with a disabled user -> DryRun: `CleanupContractTests.A_disabled_user_in_a_fixed_set_puts_the_rule_into_dry_run`, `CleanupRunnerTests.An_explicit_rule_with_a_disabled_user_goes_back_to_dry_run_and_creates_no_candidate`
- [x] Guest with `ExcludeGuests` does not count: `CleanupEvaluatorTests.Guests_do_not_count_with_exclude_guests_and_count_without`
- [x] Disabled user with assignment does not count: `CleanupEvaluatorTests.Disabled_user_with_parallel_mapping_never_counts`
- [x] Watched before `ReactivatedAt` does not count: `CleanupEvaluatorTests.Watched_before_reactivation_does_not_count`
- [x] Two rules -> one candidate, longest grace period: `CleanupContractTests.Two_rules_make_one_candidate_with_the_longest_grace_and_the_gentlest_action`
- [x] `MoveToTrash` with EXDEV -> FAILED: `FileActionTests.Exdev_fails_the_candidate_and_leaves_the_source_untouched`
- [x] Keep on an invisible item -> 404: `KeepAndHubTests.Keeping_an_invisible_item_answers_404_and_locked_by_a_user_403`
- [x] Quota reached -> 409: `KeepAndHubTests.A_guest_keeps_twenty_items_the_21st_is_refused_and_expired_marks_and_updates_do_not_count`
- [x] Abort after `DELETE episodefile` -> restart resumes at the unmonitor: `DeleteViaArrTests.An_abort_after_the_deletes_resumes_at_the_unmonitor_and_the_open_duty_is_processed`, `CleanupEndToEndTests.A_restart_after_delete_episodefile_resumes_at_the_unmonitor_without_a_second_delete`
- [x] 404 from *arr on a checked file ID -> new comparison: `DeleteViaArrTests.A_404_on_a_verified_file_compares_again_and_stops_on_an_upgrade`
- [x] Reactivated movie matches "never watched + 30 days" only after 30 days: `CleanupEvaluatorTests.Reactivated_film_matches_never_watched_plus_30_days_only_30_days_after_reactivation`
- [x] Restore onto an occupied path -> 409: `TrashTests.Restore_onto_an_occupied_path_answers_409_and_leaves_the_file_in_the_trash`
- [x] `watchedDaysAgo` from the last user: `CleanupEvaluatorTests.Watched_days_ago_counts_from_the_last_user_who_finished`
- [x] Child account does not block an FSK-18 movie: `CleanupEvaluatorTests.Child_account_does_not_block_an_adult_film_and_is_not_waited_for`
- [x] `Include` user without access does not count: `CleanupEvaluatorTests.Include_user_without_access_to_the_item_library_does_not_count`
- [x] Item visible to nobody -> `allUsers` false: `CleanupEvaluatorTests.Item_visible_to_nobody_in_the_count_set_does_not_match_all_users`
- [x] Inactive `Include` user blocks: `CleanupEvaluatorTests.Include_user_inactive_for_200_days_who_has_not_watched_blocks_all_users`
- [x] Disabled `Include` user does not count: `CleanupEvaluatorTests.Disabled_include_user_does_not_count`
- [x] `Include` guest counts despite `ExcludeGuests`: `CleanupEvaluatorTests.Include_guest_counts_despite_exclude_guests`
- [x] FSK-16 episode in an FSK-12 series, scope `Show`: `CleanupEvaluatorTests.Show_with_an_episode_above_the_child_age_counts_as_watched_by_the_child`
- [x] Admin protection of a disabled or deleted admin stays: `CleanupMatcherTests.Item_ids_limit_the_check_and_locked_keeps_of_disabled_or_deleted_admins_still_hold`, `CleanupDataTests.Deleting_a_user_removes_marks_with_audit_and_keeps_admin_protection`
- [x] Second admin protection -> exactly one `Locked`: `KeepAndHubTests.A_second_admin_lock_keeps_exactly_one_locked_mark_which_only_admins_remove`

For parallel operation:
- [x] DryRun creates no candidate: `CleanupRunnerTests.A_dry_run_records_run_items_and_creates_no_candidate`
- [x] `DeleteFiles`/`MoveToTrash` cannot be armed on read-only mounts: `LibraryFileSystemTests.Arming_checks_every_folder_for_both_file_actions`, plus `LibraryFileSystemTests.A_folder_without_write_permission_counts_as_read_only` (local only, see status)
- [x] WebUI rule from template, preview, candidates, trash: `cleanup.spec.ts` (6 cases)
- [ ] By hand: after the rollout and after every `:edge` change every rule under `GET /api/v1/cleanup/rules` is in DryRun, none is armed
- [ ] By hand: preview of a template against the real libraries with the Plex history, `wartet auf` names the expected users
- [ ] Not checkable in parallel operation: `DeleteViaArr` against the real Sonarr/Radarr. Unlocked only when the other deletion tool is switched off and a single rule with limit 1 is armed (DEPLOYMENT "Parallel operation")

## 7. Backup and restore

- [x] Backup restored into an empty DB, with rows and a decryptable secret: `BackupRestoreTests.Backup_restores_into_an_empty_database_with_rows_and_a_decryptable_secret`
- [x] Restore over a used DB saves it first, follow-up at the next start: `BackupRestoreTests.Restore_over_a_used_database_saves_it_first_and_the_next_start_runs_the_follow_up`
- [x] An aborted restore blocks the start: `BackupRestoreTests.Unfinished_restore_blocks_start_and_commands_until_restore_runs_again`
- [x] Backup job writes archives and keeps `KeepCount`: `BackupRestoreTests.Backup_job_writes_archives_and_keeps_backup_keep_count`
- [x] Backup before every migration: `BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema`
- [x] Restore with a role that owns only its tables (Postgres): `PostgresRestoreRoleTests.Restore_works_for_a_role_that_owns_only_its_tables`
- [ ] By hand: the first nightly backup is in `/config/backups` and is taken along by the operation's backup
- [ ] By hand: trial restore of a real archive into a throwaway instance (own DB, never against the running one), start with revoked sign-ins

## 8. Live TV channels (M6 `m6-schedule`, API only)

What goes live on `:edge` with `m6-schedule`: the channel, schedule, filler preset, guide and `now` API, the
`channel-schedule` job with its minute ticker and the rating triggers, housekeeping `channel-programs` and
`channel-logos`, export keys `channels`, `channelMemberships`, `fillerPresets`. No WebUI entry and no playback yet
(`m6-web`, `m6-stitch`, `m6-livehls`); no migration. Without a channel the ticker requests nothing.

- [ ] Engine determinism (one-shot = incremental = rebuilt, seed 42 vs 43, DST in Berlin, New York, Kolkata): `DeterminismTests` (both providers), `Streaming.Tests/LiveTv` (`Engine/`, `Sequencer/`, `Fillers/`); tick once a pipeline of the merged commit ran them
- [ ] Job, ticker and edits (cuts, `RebuildFrom`, `Reset`, purge, vanished channel, owner missing, cap, owner's view, run events): `ScheduleJobTests`, `TickerTests` (both providers)
- [ ] Channel API, access and filler presets (404 with identical body, 403/409 codes, logo 413/415, delete revokes sessions): `ChannelApiTests`, `ChannelAccessApiTests`, `ScheduleApiTests`, `FillerPresetApiTests`, `GuideApiTests`, `LogoApiTests`, `AudienceTests`, `LiveTvApiTests` (this plan's rows `Implemented`)
- [ ] Rating, triggers, housekeeping and export: `RatingTests`, `TriggerTests`, `MaintenanceTests`, `ExportTests`, `VersionChaptersDbTests` (both providers), `Data.Tests/VersionChaptersTests`
- [ ] By hand after the rollout: create a channel through the API (`POST /channels`, `PUT /channels/{id}/schedule` with one movie or show entry), `GET /channels/{id}/now` answers within one job run (503 `channel.schedule_pending` before), `GET /guide` for the next hours shows content programs; then delete the channel
- [ ] Benchmarks B9 (`LiveTvNowBenchmark`, `now` p95 < 50 ms) and B10 (`LiveTvBuildBenchmark`, one `Extend` < 2 s): gap, only indicative values from a developer machine (DEPLOYMENT "Benchmarks"); open: reference run on 4 cores
- [ ] Known limits (documented, LIVE_TV "Engine rules"): a lowered owner `MaxAge` applies from the next run, materialized programs keep airing up to `HorizonHours`; a playlist edit raises no rating event (decision Q4); item changes that arrive just before a crash stay unflagged until the ticker's first round

## 9. Live TV live HLS (M6 `m6-livehls`)

What goes live on `:edge` with `m6-livehls`: shared live HLS channel runs (`/live/{channelId}/{lt}/...`), the `l1`
viewer token, live sessions with boundary advance and per-item progress, timeshift streams, the viewer routes and the
WebUI engine `liveHls.ts`; no migration. Nothing runs until a viewer plays a channel in live HLS mode.

- [ ] Plan, viewer and engine tests: `Streaming.Tests/LiveTv/Runs` (`Plan/`, `Viewers/`), `LiveTv/Runs/Viewers/*Tests` and `LiveTv/Runs/Engine/*Tests` (both providers, real FFmpeg), `LiveTvApiTests`, `MediaUrlViewerTokenTests`, `LogMaskingTests`; tick once a pipeline of the merged commit ran them
- [ ] E2E `livetv-livehls.spec.ts` in `prefix-livetv`/`prefix-livetv-webkit` and `lan-livetv`/`lan-livetv-webkit` green in the `e2e` job; that job below 80 % of its 40 min timeout
- [ ] By hand in Safari (native HLS, not Playwright WebKit): play a channel across a mixed cell (a program boundary inside a segment) and a discontinuity cell (an init change), no stall and no jump of the shown time
- [ ] By hand per hardware encoder (NVENC, VAAPI, QSV): two consecutive programs of the same source and profile give the same init hash (no `EXT-X-DISCONTINUITY` between them); log line "new init" once per run
- [ ] By hand: a 2 h run with one viewer; the run folder stays at window size (`WindowSegments + KeepSegments` segments plus the inits in use), no process folders of finished programs left
- [ ] By hand: restart the server with open live viewers; their sessions end `Timeout`, the page re-plays once and plays again, `{Paths:Transcode}/live/` holds nothing from before
- [ ] By hand: a channel with an epoch more than a year old plays in Safari and WebKit (large media sequence numbers and program date-times)
- [ ] Cold start (play to first frame) on the reference hardware (4 cores) with the default profiles; only indicative local values so far (Chromium 2016 ms, WebKit 1804 ms with the small E2E profiles, LIVE_TV "Live HLS (`m6-livehls`)")
- [ ] Known limits (documented, LIVE_TV "Live HLS (`m6-livehls`)"): a run slower than real time only logs a warning (no admin notice, no automatic profile drop; ROADMAP Backlog); run processes are not on the admin dashboard yet; with `Loudnorm` the live edge sits at about now + 13 to 24 s

## 10. Live TV IPTV (M6 `m6-iptv`)

What goes live on `:edge` with `m6-iptv`: the `/iptv` routes (M3U, XMLTV, stream tune-in with 302, logo) with an API
key in `api_key` or the `Bearer` header, IPTV viewers on live HLS (also for client stitching channels) with
server-derived progress, the IPTV URLs on the devices page; no migration. Nothing changes until a user creates a key
and loads the M3U in an IPTV app.

- [ ] Tests: `Server.Tests/Iptv/*`, `LogMaskingTests`, `IntegrationTests/Iptv/*` (both providers, incl. `IptvFfmpegClientTests` with jellyfin-ffmpeg 8.1.3), `LiveTv/Runs/Viewers/LiveIptv*Tests`; tick once a pipeline of the merged commit ran them
- [ ] E2E `livetv-iptv.spec.ts` in `prefix-livetv` and `lan-livetv` green in the `e2e` job
- [ ] By hand per client (TiviMate, Kodi IPTV Simple with inputstream.adaptive, VLC): load the M3U and the XMLTV from the devices page, the guide shows series titles with episode titles, tune in, switch channels five times in a row (no 429 with the default `MaxActiveChannels`), watch past a program boundary
- [ ] By hand per client: pause longer than the window (`(WindowSegments + 1) x SegmentSeconds`) and resume; note whether the client reloads the stream URL on its own (D139 decision 6 expects it)
- [ ] By hand: behind a reverse proxy with https and `Http:BaseUrl`, once passing the prefix on and once cutting it off; every M3U, XMLTV and redirect URL is `https://<public host><prefix>/...` and plays
- [ ] By hand: two IPTV apps with one key: on the same channel both play (one shared session); on different channels they replace each other (expected, D139 (8)); with a second key both play side by side
- [ ] By hand: watch a movie past the watched threshold in an IPTV client; it shows as watched in the WebUI and in the history
- [ ] Known limits (D139): clients sharing one key share one session (two apps at once need two keys); activity is refreshed by M3U, XMLTV and tune-in requests, not per segment; no timeshift and no leave over IPTV (a stopped client idles out after `LiveTv:IdleSeconds`); fMP4 HLS only (MPEG-TS in the ROADMAP Backlog)

## 11. Unified player (WebUI, plan `unified-player`, D141)

What goes live on `:edge` with `unified-player`: the shared controls on both player pages (`/play/$id`, `/livetv/$id`),
the queue button and list (playlist, season, live TV programs), the view kept across titles and channels, live HLS
seeking through the server's timeshift rule and the volume slider in live TV; no migration, no server or API change.
Every viewer of a title or a channel sees it at once.

- [x] Unit tests: `web/src/player/{transport,stageControls,queue,player}` tests, `web/src/livetv-player/{liveHls,stitch,liveTransport,programsQueue,LiveChrome,page}` tests green in `test:web`; tick once a pipeline of the merged commit ran them
- [x] E2E `player-queue.spec.ts` in `prefix-playback` and `lan-playback` green in the `e2e` job (season queue: card focus in page view, overlay in window view, pick keeps window view, two-step Esc; playlist queue keeps `?playlist=`; movie without playlist has no button; axe with the overlay open and closed)
- [x] E2E `livetv-livehls.spec.ts` in every livetv project green (programs card and overlay, axe, in-place seek through "Back 10 seconds" into `timeshift`, "Back to live" within 1 s); the shift-stream seek (Home on the seek bar, `POST .../timeshift` at the program start) in `prefix-livetv` only
- [x] E2E `livetv-stitch.spec.ts` in every livetv project green (live badge in the top bar, no seek bar, one progress, no skip buttons, programs list without "From the start", channel up from the bar, axe)
- [x] By hand in Safari (native HLS, not Playwright WebKit): seek back on a live HLS channel inside the window and to the program start (timeshift), then "Back to live"; the shown time follows and no jump back
- [x] By hand on an iPhone: fullscreen of a live HLS channel (video fullscreen fallback) and back; client stitching hides the fullscreen button where only video fullscreen exists
- [x] By hand: picture in picture on a live HLS channel across a timeshift reload (seek to the program start, then "Back to live"); the picture-in-picture window keeps playing or closes cleanly, the page stays usable
- [x] By hand: channel up/down in real browser fullscreen (both modes); fullscreen stays, the new channel plays
- [x] By hand: keyboard seeks on the seek bar (Home, End, arrows) in both players land on the target without jumping back
- [x] By hand: in page view the queue button focuses the card in both players (`/play/<episode>` season, `/livetv/<channel>` programs)
- [x] By hand: queue overlay in window and in fullscreen view, pick an entry (normal player); the next title plays in the same view
- [ ] By hand (D142): neither live mode shows a now/next overlay or an info button, `i` does nothing; the programs list ("Programs") shows the schedule with the running program marked
- [ ] Known limits (D141): no seek in client stitching (progress only), no quality and no audio/subtitle choice in live TV, no queue actions (shuffle, repeat, automatic next), no collection source until collections exist

## 12. Live TV audio pins (plan `live-audio-pins`, D143)

What goes live on `:edge` with `live-audio-pins`: the migration `AddChannelAudioPins` (both providers; after going
live only reversible by a restore), four routes `/channels/{id}/audio-pins...`, the audio rule with pins in live HLS and
client stitching, the "Audio tracks" section of the schedule editor and the editor-only "Audio track" button in the
live player's programs list. Viewers see a changed track from one of the next programs of a pinned item on.

- [x] Unit and integration tests: `ChannelAudioRuleTests`, `AudioPinApiTests`, `LiveTvParticipantTests`, `AudioPinSourceTests`, `AudioPinEngineTests`, `AudioPinDecideTests` green on both providers in a pipeline of the merged commit (origin/main pipeline of 2026-12-06 on `624d5ce`, `test:server:pg18` runs both providers)
- [x] E2E `livetv-web.spec.ts` in every livetv project green (pin round trip in the schedule editor, no "Audio track" button for a non-editor) (same pipeline: both pin tests ran in `prefix-livetv`, `lan-livetv`, `prefix-livetv-webkit`, `lan-livetv-webkit`, none skipped)
- [x] By hand on `:edge`: a movie with two German tracks on a live HLS channel, pin the second track in the schedule editor; from the next program of the movie on, the second track plays (developer, 2026-12-07)
- [x] By hand on `:edge`: the same on a client stitching channel through the programs list button; a re-tune plays the pinned track (developer, 2026-12-07)
- [x] By hand: remove the pin ("Channel rule"); the channel rule's track plays again from one of the next programs (developer, 2026-12-07)
- [ ] Known limits (D143): no viewer choice, no subtitle pins, no pin per show or season, the running program keeps its track

## 13. Integrations page (WebUI, plan `arr-web`)

What goes live on `:edge` with `arr-web`: the admin page `/admin/integrations` for Sonarr/Radarr instances (create,
edit, connection test, path mappings, webhook secret and URL, delete). WebUI only, the API exists since M1; no
migration. The success display of the connection test is covered only by unit tests (the E2E app container cannot
reach a fake *arr), so the manual item below is the end-to-end proof.

- [x] Unit tests `web/src/pages/integrations.test.tsx`, `src/integrations/arrInstances.test.ts`, `webhookUrl.test.ts` green in a pipeline of the merged commit (origin/main pipeline of 2026-12-07 after the live HLS boundary merge: 19 + 13 + 2 tests green in `test:web`)
- [x] E2E `integrations.spec.ts` in `prefix-integrations` and `lan-integrations` green and `a11y.spec.ts` with `admin/integrations` green in a pipeline of the merged commit (same pipeline, 2026-12-07: all five integrations cases green in both projects, "Seiten des Admins" green in `prefix-items` and `lan-items`)
- [ ] By hand on `:edge` (mandatory before a tag): add the real Sonarr and Radarr in the WebUI, connection test green with every root folder mapped and present locally; create the webhook connection in *arr with the shown URL and secret, *arr's own `Test` button reaches Snugshelf

## 14. *arr request targets and ownership by path (plan `arr-request-targets`, D145)

What goes live on `:edge`: several instances per kind, request targets (quality profile, root folder, tags, standard
or 4K, one default per kind and quality) on the integrations page, the coverage route `GET /integrations/arr/libraries`
instead of the library's instance select, and ownership by path for `DeleteViaArr`, `inArrMonitored`, `dateAdded` and
the webhook. Migration `ArrRequestTargets` drops `Library.ArrInstanceId` (after going live only reversible by a
restore) and rewrites the `FilesDeleted` of unfinished `DeleteViaArr` candidates; the first start puts every armed
rule that depends on *arr into DryRun once.

- [ ] Automated tests green in a pipeline of the merged commit: `ArrOwnershipResolverTests`, `ArrOwnershipTests`, `ArrTargetTests`, `ArrInstanceChangeTests`, `DeleteViaArrOwnershipTests`, `CleanupArrOwnershipTests`, `CleanupArrUpgradeStepTests`, `ArrOwnershipUpgradeTests` (both providers, incl. `The_bundled_sqlite_orders_json_group_array`), web `targets.test.ts` and `integrations.test.tsx`
- [ ] By hand on `:edge`: two instances per kind (Sonarr + Sonarr 4K, Radarr + Radarr 4K); the connection test of each shows its root folders, profiles, tags and the ownership summary (entries, entries under a library folder, entries without a fitting mapping) with plausible counts; `GET /integrations/arr/libraries` lists both instances of the kind for the libraries they fill
- [ ] By hand on `:edge`: request targets per instance, one standard and one 4K default per kind; the page shows no default warning afterwards
- [ ] Not checkable in parallel operation, by hand before arming `DeleteViaArr` for real: a title folder both instances of a kind hold (1080p from Sonarr, 2160p from Sonarr 4K); a `MediaVersion` rule on the 2160p version deletes and unmonitors only through the 4K instance, the 1080p file and its entry in the standard instance stay untouched
- [ ] By hand on the first `:edge` with this migration: every armed rule with `DeleteViaArr` or `inArrMonitored` is in DryRun with reason `cleanup.rule.arr_changed` and one admin notice per rule; a restart does not reset rules armed again afterwards
- [ ] Rollback known, not exercised: `Down` cannot restore the library links; going back = pin the old digest + `db restore` of the backup the start wrote before the migration (a `pre-restore` archive of the current state is written by the restore)

## 15. Requests from Discover into Sonarr/Radarr (plan `m7-requests`, D146)

What goes live on `:edge`: requests from Discover cards and from the movie/series page (standard and 4K, seasons),
the approval queue `/admin/requests`, "Meine Anfragen" `/requests`, request rights and quotas on the users page, the
user tag switch per request target, the status per quality on Discover and the item page, and the timer
`request-sync`, which writes to Sonarr/Radarr only for approved requests. Migration `AddMediaRequests` adds the table
and the user columns and gives every non-guest `canRequest` (after going live only reversible by a restore).

- [x] Automated tests green in a pipeline of the merged commit: `RequestFlowTests`, `RequestRightsTests`, `RequestConcurrencyTests`, `RequestSyncTests`, `ArrRequestSenderTests`, `MediaRequestMigrationTests`, `RequestExportTests`, `UserRequestRightsTests`, `UserDeletionTableTests`, `DiscoverTests` (all both providers), Core `RequestRightsTests`, `RequestSeasonsTests`, `RequestAvailabilityTests`, `RequestTagLabelTests`, `RequestLockKeysTests`, `VideoQualityTests`, `RequestSyncRulesTests`, `DiscoverStatesTests`, `DiscoverTitleTmdbTests`, `EventHubTests`, `EventFormatTests`, `WebContractTests`, web `requests` (`model`, `dialog`, `pages`), `discover.test.tsx`, `users.test.tsx`, `integrations.test.tsx`, `targets.test.ts` (origin/main pipeline of 2026-12-09 for the follow-up commit "Requests: shared open-request filter WhereOpen in Data" on top of the merge: `test:server:pg18` 4180 tests, 0 failed, after two attempts that stopped before any test because `repo.jellyfin.org` was unreachable; `test:web`, `migrations:check`, `openapi:check`, `e2e` and `publish:edge` green)
- [x] By hand on the first `:edge` with this migration: existing users (not guests) have "Anfragen" on, guests off; no admin notice and no *arr call without a request (developer, 2026-12-09)
- [x] By hand on `:edge` against Radarr v5: a movie request with auto-approve lands in Radarr with the default request target's profile, root folder and tags; without auto-approve it waits in the queue and is sent on approval (developer, 2026-12-09)
- [x] By hand on `:edge`: a 4K request on a separate 4K instance goes only there (developer, 2026-12-09)
- [x] By hand on `:edge` against Sonarr v4: a series request for seasons 1 and 3; Sonarr shows exactly those seasons monitored and the episodes of season 2 unmonitored (developer, 2026-12-09)
- [x] By hand on `:edge`: a running download shows "downloading" with progress on Discover and in "Meine Anfragen", and the request turns available after the scan (developer, 2026-12-09)
- [x] By hand on `:edge`: with "tag requests with the user" the entry carries `snugshelf-<name>-<8 hex>` in *arr (developer, 2026-12-09)
- [ ] Rollback known, not exercised: going back = pin the old digest + `db restore` of the backup the start wrote before the migration; entries already sent stay in *arr

## 16. *arr library sync (plan `arr-library-sync`, D148)

What goes live on `:edge`: the timer `arr-library-sync`, which only reads Sonarr/Radarr (one bulk list per instance with
request targets every 15 minutes and after webhooks); titles held there show "requested" on Discover and cannot be
requested again; the webhook setup text names the needed triggers. Migration `AddArrLibraryEntries` adds the table
`ArrLibraryEntry` (after going live only reversible by a restore; the table holds nothing that is not rebuilt by the
next run).

- [ ] Automated tests green in a pipeline of the merged commit: `ArrLibraryRulesTests`, `HoldingQueriesTests` (`ArrLibraryQueriesTests` before D170), the library sync and webhook tests in `IntegrationTests/Arr`, `RequestSyncTests`, `HeldRequestTests`, `ArrHoldingsTests` (`ArrLibraryRowsTests` before D170), `DiscoverStatesTests`, `DiscoverTests` (both providers)
- [ ] By hand on the first `:edge` with this migration: the start applies `AddArrLibraryEntries`; within a minute the table holds the held entries of every instance with a request target, no *arr write call appears in the *arr logs
- [ ] By hand on `:edge`: the webhook of an instance set up with the listed triggers; a movie added in Radarr by another tool shows "requested" on Discover within about a minute, and requesting it answers "already requested"
- [ ] By hand on `:edge`: a series with season 1 on disk and season 2 monitored in Sonarr: the request dialog offers only the other seasons
- [ ] By hand on `:edge`: a movie of a library the user cannot see but present in Radarr shows "requested", never "available"
- [ ] Rollback known, not exercised: going back = pin the old digest + `db restore` of the backup the start wrote before the migration

## Mixed states in parallel operation

Who reads and writes what from the rollout on. There is no Snugshelf "old" (empty DB). "New" = the state above, afterwards every green `:edge`.

| Component | reads | writes | Evidence | Risk and proposal |
|---|---|---|---|---|
| Snugshelf -> media | all library folders (scan, ffprobe, playback) | nothing: mounts read-only, file actions cannot be armed there | `LibraryFileSystemTests.Arming_checks_every_folder_for_both_file_actions` | First scan and ffprobe read from the same disks as Plex: start the first scan outside peak hours |
| Snugshelf -> Plex | libraries, history, `/status/sessions`, accounts via plex.tv, only `GET` | nothing | `PlexReadOnlyTests` (section 5, not yet run on the state) | The Plex token has full rights, Snugshelf stores it. Before creating the source the test must be green in the pipeline of the candidate |
| Plex -> media | as before | as before | - | `.snugshelf-trash` appears only with `MoveToTrash`, never in DryRun |
| Snugshelf -> Sonarr/Radarr | `dateAdded`, files, `monitored`, one bulk list per instance for ownership (D145), profiles, root folders and tags for request targets, lookup and the download queue for requests (D146) | `DeleteViaArr` and unmonitor (`Cleanup/Actions/DeleteViaManager` through the media manager of the addon `snugshelf.arr`, D170, D180) through the owning instance, never in DryRun; for approved requests only: add, field-level monitor/profile edits (`movie/editor`, `series/editor`, `seasonpass`, `episode/monitor`), searches and tags (`ArrRequestSender`) | `ArrTests.Files_and_monitored_states_of_an_entry_are_read_without_writing`, `ArrRequestSenderTests` and `RequestConcurrencyTests` (exact request logs per send), `CleanupRunnerTests.A_dry_run_records_run_items_and_creates_no_candidate`, `DeleteViaArrOwnershipTests.A_version_in_a_shared_folder_is_deleted_and_unmonitored_only_through_its_owner` | Arming is one click. After every rollout check that all rules are in DryRun (section 6) |
| Sonarr/Radarr -> Snugshelf | - | webhook (in addition to the Plex connector) | `ArrTests.Twenty_webhooks_become_one_partial_scan_and_paths_outside_are_ignored` | If Snugshelf is not reachable, *arr reports the connector as faulty. This does not touch the Plex connector (check by hand when creating it) |
| existing deletion tool -> media | - | keeps deleting | Scan: `CleanupScanTests.Self_deleted_files_are_removed_at_once_without_mass_loss`, `ScanTests.Mass_loss_aborts_the_scan_without_any_change` | Snugshelf sees deletions as `MissingSince`. A large wave of deletions can trigger the mass-loss protection (scan aborts without change, admin notice) |
| GPU | - | NVENC sessions | by hand only (section 4) | Shared session limit: Snugshelf falls back to software and then occupies CPU that Plex lacks. Set `MaxTranscodes` low |
| Snugshelf new -> newer (`:edge`) | DB schema | migration at start, backup beforehand | `BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema` | Every green `main` state goes live unchecked, a migration can afterwards be reversed only by restore. An older image against a newer schema aborts (`StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it`, section 1, not yet run on the state). Rolling back = pin the old digest + `db restore` of the backup from before the migration |
| Snugshelf <-> own clients | - | - | - | Only the WebUI from the same image, no mixed state between client and server version |
| WebUI tab on the old bundle -> new server (D157) | `decide` without `fallback`, item lists without `updatedSince` | progress, `decide` as before | all API changes of plan `app-api-prerequisites` are additive (`openapi:breaking` against the previous state, section 25); `PlaybackFlowTests` (unchanged `decide` without `fallback`) | Until it reloads, a decode error after a seek runs the old D35 flow (error message, no forced transcode); reload the tab after the deploy |
| Sessions restored across the deploy (D32, D157 (10)) | stored decision JSON of the old image | - | `StreamRevisionKeyTests` (an old decision JSON round-trips to the same text and revision), `DecodeFallbackTests` (an unforced stored decision keeps its revision across a restart) | None expected: unforced decisions serialize byte for byte as before, so running streams keep their URLs |
| Native app with delta sync -> server after a rollback (D157 (4)) | `updatedSince`, `Snugshelf-Sync-Point` | - | `SyncResetTests` (410 after `db restore`), `StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it` | An older image refuses the schema of `AddAppSyncTimestamps`, so a rollback is pin + restore; the restore follow-up sets `AccessChangedAt` of every user, every client gets 410 once and walks fully |
| App without `updatedSince` support -> new server | `GET /items`, `/children`, image lists | - | `SyncResetTests` (200 without `updatedSince`), `ImageEtagCoverageTests` (200 without `If-None-Match`) | None: new header, 304 only on `If-None-Match`, `expiresAt` is an added field |

## 17. Quick request (plan `requests-quick-menu`)

What goes live on `:edge`: the request button on Discover cards and on the movie/series page opens a menu "Standard",
"4K", "Custom" ("Eigene"); Standard and 4K request at once with the default request target (shows: every open season
above 0), Custom opens the dialog, and the button shows sending, done ("Requested", "Waiting for approval", "Already
requested", "Already on your shelf") or an error line. WebUI only: the API and the server are unchanged, so there is
no mixed state between old and new clients (the WebUI is served by the same image as the API). Known limit: a show
whose only open season is 0 (specials) answers `season_invalid` on a quick request; Custom covers it.

- [ ] Automated tests green in a pipeline of the merged commit: web `requests` (`model.test.ts`, `dialog.test.tsx`, `button.test.tsx`), `i18n.test.ts`, `backend-contract.test.ts`
- [ ] By hand on `:edge`: "Standard" on a movie with auto-approve shows the spinner, then "Requested", and the movie lands at the default request target in Radarr
- [ ] By hand on `:edge`: "4K" on a series requests exactly the open seasons above 0 in the 4K request target
- [ ] By hand on `:edge`: without auto-approve the button shows "Waiting for approval" and the request appears in `/admin/requests`
- [ ] By hand on `:edge`: a title held in Sonarr/Radarr but not shown as requested yet (sync not run) answers "Already requested" with a check, not an error
- [ ] By hand on `:edge`: with the instance of the default request target stopped and auto-approve on, the button shows the red cross and "Sonarr or Radarr cannot be reached." below it
- [ ] By hand on `:edge`: "Custom" opens the dialog, its submit closes it and the button shows the outcome; the movie page of a title in 1080p offers only "4K" and "Custom"

## 18. Discover detail page, trailers and person titles (plan `discover-detail`, D149)

What goes live on `:edge`: the migration `AddDiscoverDetails` (columns `Person.DiscoverSeenAt` and
`ServerSettings.TrailerEmbedEnabled`; after going live reversible only through a restore of a backup taken before),
`GET /discover/{kind}/{tmdbId}/details`, `GET /people/{id}/titles`, image sizes in the pass-through, the CSP
`frame-src` for the YouTube player while the setting is on, and the WebUI detail page. Mixed states: the WebUI comes with
the same image as the API; an old Discover poster URL without `size` stays valid as `w185`; native apps that do not
know the new fields ignore them.

- [ ] `DiscoverDetailsTests`, `PersonTitlesTests`, `CastTests`, `HousekeepingTests`, `AppearanceTests` green on both providers (CI `test:server:pg18`)
- [ ] `e2e` green with the a11y paths `discover/movie/603` and `person/00000000-0000-7000-8000-0000000000ff`
- [ ] By hand on `:edge`: a Discover card without an item opens its detail page; facts, gallery, cast and the request button show; a card of a title on the shelf still opens the item
- [ ] By hand on `:edge`: a trailer plays embedded after the click in Chromium, Firefox and Safari; nothing loads from YouTube before the click (network tab)
- [ ] By hand on `:edge`: a trailer plays embedded under a plain-HTTP LAN address (Referer of a private address)
- [ ] By hand on `:edge`: with "Trailer einbetten" off and the tab reloaded, the trailers are links to YouTube and the CSP has no `frame-src`
- [ ] By hand on `:edge`: a cast photo opens the person page with "Noch nicht im Regal"; a director's shelf titles show in the shelf section
- [ ] By hand on `:edge`: after the migration the setting is on and every existing person page still opens

## 19. Sortable sidebar per user (plan `navigation-sidebar`, D150)

What goes live on `:edge`: the migration `AddUserSidebarOrder` (column `User.SidebarOrder`; after going live reversible
only through a restore of a backup taken before), `PUT /users/me/sidebar-order`, `sidebarOrder` in `GET /users/me`, the
client event `sidebar-order` and the WebUI: one flat sortable list, "For you", Devices and My requests in the settings
sidebar, Live TV opening the guide. Mixed states: the WebUI comes with the same image as the API; a tab still on the old
WebUI ignores the new field and the unknown event; native apps that do not know the field ignore it.

- [ ] `SidebarOrderTests` green on both providers (CI `test:server:pg18`), `EventHubTests`, `EventFormatTests` green
- [ ] `e2e` green with `sidebar.spec.ts`, the renamed "For you" in `age`/`browse` and the guide entry in `livetv-web`
- [ ] By hand on `:edge`: reorder with the mouse, with the keyboard (handle, arrows, Home/End) and with the move buttons; the order survives a reload
- [ ] By hand on `:edge`: a second device (or browser) follows the new order without a reload; reset brings back the default
- [ ] By hand on `:edge`: on a phone, dragging the handle with a finger moves the row and does not scroll the page
- [ ] By hand on `:edge`: on a narrow window the panel opens, the reorder mode works and Escape only leaves the reorder mode
- [ ] By hand on `:edge`: Devices and My requests open from Settings; Live TV opens the guide, "Channel list" and "Manage channels" work
- [ ] By hand on `:edge`: after the migration every existing user still signs in and sees the default order

## 20. App-wide backdrop following the home carousel (plan `look-backdrop`, D151)

What goes live on `:edge`: the migration `AddAmbientBackdrop` (columns `ServerSettings.AmbientBackdropEnabled` and
`User.AmbientBackdropOff`; after going live reversible only through a restore of a backup taken before),
`ambientBackdropEnabled` in `GET/PUT /server-settings` and `GET /playback/presentation`, `ambientBackdrop` in
`GET/PUT /users/me`, and the WebUI: the home backdrop behind every page, a translucent sidebar, blur 20 px, both
switches. Mixed states: the WebUI comes with the same image as the API; a tab still on the old WebUI ignores the new
fields; native apps that do not know the fields ignore them, an old client's `PUT` without them keeps the stored values.

- [ ] `AmbientBackdropTests`, `AppearanceTests`, `ThemeTests` green on both providers (CI `test:server:pg18`)
- [ ] `e2e` green with `backdrop.spec.ts`, `browse.spec.ts` and `a11y.spec.ts`
- [ ] By hand on `:edge`: after the migration both switches are on, the home backdrop follows the carousel and every existing user still signs in
- [ ] By hand on `:edge`: with a real library with bright artwork, in dark and in light mode: sidebar entries and the page title stay readable over the backdrop on home, a library page and a detail page; the player pages show no backdrop; switching "Hintergrundbild in der ganzen App" off for the own account and, separately, on the server leaves the backdrop only on home and detail pages

## 21. Random selection in the home carousel (plan `home-random-carousel`, D152)

What goes live on `:edge`: the migration `AddHomeCarouselChoice` (columns `User.HomeCarouselRandom` and
`User.HomeCarouselLibraryIds`, existing rows `newest` and `""`; after going live reversible only through a restore of a
backup taken before), `homeCarousel` in `GET /users/me` (and the answer of `PUT /users/me`), `PUT /users/me/home-carousel`,
`mode` on the `featured` hub and `?seed` on `GET /home`, the client event `home-carousel`, and the WebUI choice on
`/sections`. Mixed states: the WebUI comes with the same image as the API; a tab still on the old WebUI sends no seed, so
in random mode its carousel reshuffles on every refetch until it reloads (accepted); old clients never send
`homeCarousel`, so nothing is reset; a client that does not know `mode` keeps its newest label; native apps ignore the
unknown event.

- [x] `HomeCarouselChoiceTests`, `HomeTests` green on both providers (CI `test:server:pg18`), `RandomPickTests`, `EventHubTests`, `EventFormatTests` green (origin/main pipeline of b2fcebb, 2026-12-10)
- [x] `BrowseBenchmark` random carousel hub p95 < 70 ms on both providers in the reference environment (`tools/bench.sh`): with the candidate cache of D154 (plan `feedback-h`, 2026-12-11, container 4 CPU/8 GB) warm hub p95 SQLite 5 ms, Postgres 4 ms; before 106/32 ms at 64888f7
- [x] `e2e` green with `home-random.spec.ts`, `browse.spec.ts`, `backdrop.spec.ts` and `appearance.spec.ts` (origin/main pipelines of b2fcebb and 64888f7, 2026-12-10)
- [x] By hand on `:edge`: after the migration every existing user still signs in and the carousel still shows the newest titles (developer, 2026-12-11)
- [x] By hand on `:edge`: switch to random with one library ticked: the carousel shows only its titles, a reload draws a new selection, a scan that adds titles changes at most one slot without a reload (developer, 2026-12-11)
- [x] By hand on `:edge`: a second device follows the new choice without a reload; with no library ticked the carousel draws from the libraries the server shows in it (developer, 2026-12-11)

## 22. Icon buttons (plan `look-icon-buttons`, D153)

What goes live on `:edge`: WebUI only. Repeated row, toolbar and card actions show an icon; the former text is the
accessible name and the tooltip (hover after 0.25 s on devices with hover, at once on keyboard focus). Every icon button
is at least 44 px, the home carousel pause too. No API, schema or migration change. Mixed states: the WebUI comes with
the same image as the API; a tab still on the old WebUI keeps its text buttons until it reloads; native apps are not
affected.

- [x] `npm run test` green with `ui/IconButton.test.tsx`, `ui/iconButtonProblems.test.ts`, `ui/ConfirmButton.test.tsx` (CI `test:web`, origin/main pipeline of 64888f7, 2026-12-10)
- [x] `e2e` green on all projects (`prefix-*` and `lan-*`); `expectNoAxeViolations` checks every visible icon button (name equals tooltip, no visible text, one hidden svg, at least 44 px) (origin/main pipeline of 64888f7 after a retry of a host stall, 2026-12-11)
- [x] By hand on `:edge` at 390 and 1440 px: tooltips on hover and on Tab focus, not clipped, no horizontal scroll on home (rows, carousel), a detail page, the player (window and page view), the sidebar (desktop and the 390 px panel), the gallery, the metadata dialog, libraries, users, a playlist and the schedule editor (developer, 2026-12-11)
- [x] By hand on `:edge`: watched, favorites and to-watch shelf show their pressed look on the detail page and on cards; a grid card at 390 px holds its three 44 px card actions (developer, 2026-12-11)
- [x] By hand on `:edge` with a screen reader: icon buttons announce their old names; the live TV filler preset editor and the audio pin dialog open with focus on the close button at the top (developer, 2026-12-11)

## 23. Feedback H: findings on `:edge` and a fast random carousel (plan `feedback-h`, D154)

What goes live on `:edge`: `keptByMeUntil` on the cleanup badge of `GET /items/{id}` and the cards (additive, old clients
ignore it); the server-side candidate cache of the random home carousel with the domain event
`LibraryAvailabilityChanged` and the refresh job publishing its events also when cancelled or failed; the WebUI changes
(sections in Settings without the header link, carousel details/reshuffle controls, block name "Auf deinem Regal",
Discover trailer carousel, kept keep mark with its duration, `/admin/users` list plus `/admin/users/$id`). No migration.
Mixed states: the WebUI comes with the same image as the API; a tab still on the old WebUI keeps the old controls until
it reloads (the API answers stay compatible); a stored sidebar order with `sections` is ignored in the main list;
native apps ignore the new badge field.

- [x] `FeaturedCandidateCacheTests` (integration, both providers) and `Metadata.Tests` `FeaturedCandidateCacheTests` green, `RandomPickTests` unchanged and green (CI origin/main 2026-12-12, commit 4fcc35b)
- [x] `KeepAndHubTests` green on both providers (CI `test:server:pg18`); `npm run api:check` green (CI origin/main 2026-12-12, commit 4fcc35b)
- [x] `npm run test` green with `browse/nav.test.tsx`, `browse/carousel.test.tsx`, `discover/detail.test.tsx`, `cleanup/components.test.tsx`, `users/users.test.tsx`, `users/patches.test.ts` (CI origin/main 2026-12-12, commit 4fcc35b)
- [x] `e2e` green on prefix and lan with `home-random.spec.ts`, `sidebar.spec.ts`, `browse.spec.ts`, `discover-detail.spec.ts`, `admin.spec.ts`, `cleanup.spec.ts`, `a11y.spec.ts` (CI origin/main 2026-12-12, commit 4fcc35b)
- [x] `BrowseBenchmark` random carousel: warm hub p95 < 70 ms on both providers in the reference environment, cold value recorded (D154): 2026-12-11, plan branch a8f4e02, warm p95 SQLite 5 ms, Postgres 4 ms, cold p50/max 125/134 and 45/48 ms
- [ ] By hand on `:edge` at 390 and 1440 px: Settings lists "Fächer" between my account and devices, the main sidebar no longer has it, no "Regal umräumen" button; the block reads "Auf deinem Regal"
- [ ] By hand on `:edge`: the carousel shows "<title> ansehen" first (also with one title), in random mode "Neu mischen" draws a new selection and starts at slide 1, newest mode has no reshuffle
- [ ] By hand on `:edge`: a Discover title with several trailers shows one large trailer, previous/next and "n von m", swipe on a phone, nothing changes by itself; a playing trailer stops when you page on
- [ ] By hand on `:edge`: a kept title says "Behalten bis <Tag> – nicht mehr behalten" or "Ohne Ende behalten – …" on the detail page and on cards
- [ ] By hand on `:edge`: `/admin/users` and a user detail page at 390 px without horizontal scroll; every setting of a user saves as before; delete with "Wiedergabe-Historie löschen statt anonymisieren" works from the detail page
- [ ] By hand on `:edge`: after a scan adds a title the random carousel can draw it without a restart; after deleting and restoring a library (cancel-delete) its titles come back into the random carousel

## 24. Feedback I: edge findings of 2026-12-12 (plan `feedback-i`, D155, D156)

What goes live on `:edge`: migration `AddFeedbackI` on both providers (new tables `ItemReview`, `Recommendation`,
`UserNotification`, `YouTubeChannel`, `YouTubeFollow`, `YouTubeVideo`, `YouTubeVideoState`; new columns on `User`,
`Appearance`, `ServerSettings`, `Invitation`, `Playlist`, `Collection`, `ItemCollection`; after going live only
reversible by a restore); the folder `/config/avatars` in the nightly backup and in `db restore`; new endpoints
(notifications, reviews, recommendations, collections, avatars and logo, YouTube, admin content, surprise, self-import,
`GET /home?libraryId=`, `GET /items/{id}/extras`); new jobs `episode-air-check`, `youtube-feeds`, `anime-mapping`
and housekeeping steps `notifications`, `youtube`, `avatars`; new outbound calls (AniList, Fribb/anime-lists, YouTube
feeds and Data API, Google OAuth, plex.tv PIN and the unofficial Plex endpoints, DEPLOYMENT "External services"); the
CSP adds `frame-src https://www.youtube-nocookie.com` and `img-src https://i.ytimg.com` while a YouTube library exists;
Live TV progress never touches a watched item (LIVE_TV "Channel rule"); downmix follows the output device (PLAYBACK
"Output device and downmix to stereo"); the WebUI changes (notification bell, library tabs, one detail page, avatars,
server logo, "Ueberrasch mich", sidebar heading "Regale", About last, icon buttons per D156).
Mixed states: the WebUI comes with the same image as the API; a tab still on the old WebUI keeps the old pages until it
reloads (all API changes are additive); native apps ignore the new fields; an archive written before this image holds no
`avatars/` and its restore keeps the current avatar files; a rollback to an older image needs a restore of the backup
taken before the migration.

- [x] Migrations: `tools/check-migrations.sh` green, `AddFeedbackI` applied on both providers in `test:server:pg18` and the SQLite run; `UserDeletionTableTests` green (every new user table has a deletion rule) and `Purge/SocialRowsTests` green (user deletion, item purge, merge, library delete, export of the new rows) (CI origin/main 2026-12-13, commit eb0634f)
- [x] Notifications: `Data.Tests` `NotificationRulesTests`, `Metadata.Tests` `EpisodeAirRulesTests`, integration `Notifications/NotificationTests`, `EpisodeOnShelfTests`, `RequestAvailableTests`, `EpisodeAirCheckTests` (both providers); `Server.Tests` `EventFormatTests`, `EventHubTests` (`notification` and `notification-prefs` only to the own user); web `notifications/NotificationBell.test.tsx`, `notifications/model.test.ts`, `account/NotificationPrefsSection.test.tsx` (CI origin/main 2026-12-13, commit eb0634f)
- [x] Reviews and recommendations: integration `Social/ReviewTests`, `Social/RecommendationTests` (both providers, incl. `FromShelf` hiding and its return with the access); web `social/social.test.tsx`, `item/slotUsers.test.tsx` (CI origin/main 2026-12-13, commit eb0634f)
- [x] Collections and the person filter: integration `Collections/CollectionTests`, `Browse/PersonFilterTests`, `Cleanup/Rules/CollectionConditionTests` (personal collections never in rules or for other users), `Metadata.Tests` `Collections/SmartCollectionFilterTests`; web `collections/collections.test.tsx` (CI origin/main 2026-12-13, commit eb0634f)
- [x] Avatars and server logo: `Server.Tests` `Avatars/AvatarRulesTests`, `Avatars/AvatarFfmpegTests`, integration `Avatars/AvatarTests`, `Backup/AvatarBackupTests`, `Backup/BackupArchiveTests`; web `avatars/avatars.test.tsx`, `avatars/crop.test.ts`, `pages/appearance.test.tsx` (CI origin/main 2026-12-13, commit eb0634f)
- [x] YouTube library: `Integrations.Tests` `YouTube/YouTubeChannelInputTests`, `YouTubeFeedParserTests`, `YouTubeApiTests`, integration `YouTube/YouTubeFollowTests`, `YouTubeFeedTests`, `YouTubeSettingsAndOAuthTests`, `Import/Sources/YouTubeExclusionTests`; `Server.Tests` `SecurityHeaderTests` (CSP per flag), `LogMaskingTests` (OAuth values and Google key shapes masked); web `youtube/model.test.ts`, `youtube/pages.test.tsx`, `integrations/YouTubeSettings.test.tsx` (CI origin/main 2026-12-13, commit eb0634f)
- [x] Plex invitation, watchlists and self-import: `Import.Tests` `Plex/PlexWatchlistTests`, `Plex/PlexTvCallTests`, integration `Import/Plex/PlexAccountInvitationTests`, `PlexSelfImportTests`, `PlexSelfImportMappingTests`, `PlexWatchlistRunTests`, `PlexReadOnlyTests` (only GET plus the query-only GraphQL POST); web `import/selfImport.test.tsx`, `import/components.test.tsx`, `pages/auth.test.tsx` (CI origin/main 2026-12-13, commit eb0634f)
- [x] Library tabs, home filter, anime and surprise: integration `Home/LibraryHomeTests`, `Home/LibraryBrowseTests`, `Surprise/SurpriseTests`, `Playback/Progress/HubTests`, `Metadata.Tests` `Anime/AniListClientTests`, `Anime/AnimeMappingTests`, `DiscoverPathTests`, `Surprise/SurpriseRulesTests`, `LibraryTypes.Video.Tests` `AnimeSettingsValidatorTests`; web `library/library.test.tsx`, `surprise/surprise.test.ts`, `surprise/SurpriseBlock.test.tsx`, `browse/home.test.ts` (CI origin/main 2026-12-13, commit eb0634f)
- [x] Theme, trailers, detail page, fix match: `Scanning.Tests` `ThemeFileDetectionTests`, `Metadata.Tests` `ThemeFilesTests`, `TmdbTitleDetailsTests`, integration `Metadata/ThemeTests`, `Metadata/DiscoverDetailsTests`, `Items/ItemExtrasTests`, `Admin/AdminContentTests`; web `item/detail/detail.test.tsx`, `discover/detail.test.tsx`, `metadata/metadata.test.tsx`, `metadata/adminContentSearch.test.ts` (CI origin/main 2026-12-13, commit eb0634f)
- [x] Live TV and audio: `Streaming.Tests` `Progress/ProgressRulesTests`, `Transcoding/DownmixFilterTests`, `Transcoding/HlsCommandTests`, `LiveTv/Runs/Plan/ProgramCommandTests`, integration `LiveTv/Stitch/StitchProgressTests`, `LiveTv/Runs/Viewers/LiveProgressTests`; web `player/audioOutput.test.ts`, `player/AudioOutputMenu.test.tsx`, `player/deviceProfile.test.ts` (CI origin/main 2026-12-13, commit eb0634f)
- [x] Sidebar and icon buttons (D156): web `ui/sidebar/SidebarList.test.tsx`, `routes/root.test.tsx`, `ui/IconButton.test.tsx`, `ui/ConfirmButton.test.tsx`; `npm run api:check` green (CI origin/main 2026-12-13, commit eb0634f)
- [x] `e2e` green on prefix and lan with `notifications.spec.ts`, `social.spec.ts`, `collections.spec.ts`, `avatar.spec.ts`, `youtube.spec.ts`, `library-tabs.spec.ts`, `surprise.spec.ts`, `import.spec.ts`, `discover-detail.spec.ts`, `browse.spec.ts`, `player.spec.ts`, `admin.spec.ts`, `sidebar.spec.ts`, `a11y.spec.ts` (CI origin/main 2026-12-13, commit eb0634f)
- [ ] By hand on `:edge`: the home carousel shows the faces of "Django Unchained", "Halb Tot" and "Heute ich... morgen Du!" (not cut at the top) at 390 and 1440 px (deferred by the developer 2026-12-13, not run yet)
- [ ] By hand on `:edge`: a movie whose `theme.mp3` lies in the parent collection folder (for example the "Pirates of the Caribbean" collection) plays its theme on the detail page after a scan, without a manual refresh (deferred by the developer 2026-12-13, not run yet)
- [ ] By hand on `:edge`: an animated GIF as own avatar and as server logo (wide logo with lettering) keeps its animation and crop in Safari and Chrome; the logo shows on the sign-in page and top left (deferred by the developer 2026-12-13, not run yet)
- [ ] By hand on `:edge`: the output device choice in the player in Chrome and Firefox (device list or the browser picker) and AirPlay in Safari; the choice survives a reload and falls back to the default output when the device is gone (deferred by the developer 2026-12-13, not run yet)
- [ ] By hand on `:edge`: listening test of a 5.1 film on stereo headphones: dialogue clear, no missing channels, levels like the stereo track; switching to a 5.1 device changes the downmix (deferred by the developer 2026-12-13, not run yet)
- [ ] By hand on `:edge`: Live TV over a watched episode leaves it watched (no progress bar), over a started episode moves its position only forward (deferred by the developer 2026-12-13, not run yet)
- [ ] By hand on `:edge` against the real Plex server: invite a Plex account as a new user (name and picture prefilled, the account mapped after redemption, history and watchlist with the next run); friends' watchlists imported where visible, private ones counted; a user self-import (watchlist, playlists, watched state, ratings) incl. a skipped account (deferred by the developer 2026-12-13, not run yet)
- Superseded, no checkbox: the YouTube library by channel follows (D164 removed following by URL, handle and the import; see section 29)
- [ ] By hand on `:edge`: library tabs on the real libraries: Start, Stoebern, Regal, Kollektionen, Genres; an anime library shows "Aktuelle Season", "Laeuft gerade" and "Heute neu" with plausible titles (deferred by the developer 2026-12-13, not run yet)
- [ ] By hand on `:edge`: a real request becoming available and a new episode of a watchlisted show (aired and on the shelf) arrive in the notification box; switching a kind off stops it (deferred by the developer 2026-12-13, not run yet)
- [ ] By hand on `:edge`: icon buttons review: every icon button has a tooltip with its name, works by keyboard (focus visible, Enter and Space), the new symbols are understandable; the buttons on the approved keep-text list still show text (deferred by the developer 2026-12-13, not run yet)

## 25. App API prerequisites (plan `app-api-prerequisites`, D157)

What goes live on `:edge`: migration `AddAppSyncTimestamps` on both providers (new columns `UserItemState.UpdatedAt`
with index `(UserId, UpdatedAt)` and `User.AccessChangedAt`, backfilled; after going live only reversible by a restore);
commit-time stamps of `Item.UpdatedAt`, `UserItemState.UpdatedAt` and `CleanupCandidate.ChangedAt`; `updatedSince` on
`GET /items/{id}/children`, header `Snugshelf-Sync-Point`, 410 `sync.reset_required`, `GET /items/ids`, `GET /items?ids=`;
ETags and 304 on every JSON list with signed image URLs; `expiresAt` and the 500-id limit (400) of `POST /images/sign`;
concurrent sign-ins and device-code redemptions never answer 500 (503 with `Retry-After: 1` after the retries); `decide`
with `fallback: decodeError` and the WebUI's forced transcode after a decode error; the blocking CI job
`openapi:breaking` (oasdiff) in front of `build:image`, and `openapi:breaking:main` (non-blocking).
Mixed states: rows in "Mixed states in parallel operation" (old WebUI tab, restored sessions, rollback via restore, apps
without delta sync).

- [x] Migration on a populated DB: `tools/check-migrations.sh` green, `AddAppSyncTimestamps` applied on both providers in `test:server:pg18` and the SQLite run; `Sync/AppSyncMigrationTests` (backfill values incl. the seeded system user) green (CI origin/main 2026-12-13, commit 23e443b)
- [x] Delta sync: `Sync/DeltaSyncTests` (change matrix, images, sync point on 200 and 304, scan lag, cleanup run committing late) green on both providers (CI origin/main 2026-12-13, commit 23e443b)
- [x] Reset signal: `Sync/SyncResetTests` (access, `MaxAge`, `UnratedPolicy`, role, a walk started 30 s before the change, no second 410, `db restore`) green on both providers (CI origin/main 2026-12-13, commit 23e443b)
- [x] Id list: `Sync/ItemIdsTests` (sorted visible ids, removal, purge, access loss, 304, `ids` filter 500/501) green on both providers (CI origin/main 2026-12-13, commit 23e443b)
- [x] ETags and image signing: `Etags/ImageEtagCoverageTests` (every route with signed URLs from the OpenAPI document, 304, new ETag after the window, seed rule), `Metadata/ImageSignTests` (`expiresAt`, 400 above 500 ids) green on both providers (CI origin/main 2026-12-13, commit 23e443b)
- [x] Concurrent sign-ins: `Auth/ConcurrentLoginTests` (6 concurrent logins, a device-code redemption among concurrent logins, the same device twice, a persistent conflict -> 503 with `Retry-After: 1`, a login racing `logout-all`) and `DeviceCodes/DeviceCodeRaceTests` green on both providers (CI origin/main 2026-12-13, commit 23e443b)
- [x] Decode fallback: `Playback/DecodeFallbackTests`, `Streaming.Tests` `ForcedTranscodeTests` and `StreamRevisionKeyTests`, web player machine and engine tests, E2E "Seek bar (open GOP)" without `test.fail` in Chromium and Linux WebKit (job `e2e`) (CI origin/main 2026-12-13, commit 23e443b)
- [x] Breaking-change check: `tools/verify/openapi-breaking.test.mjs`, `tools/verify/ci-rules.test.mjs` green; the first `openapi:breaking` run prints "no release tag yet, nothing to compare" and passes (CI origin/main 2026-12-13, commit 23e443b)
- [ ] By hand on `:edge`: seek far into an open-GOP file in Chrome with software decoding (hardware acceleration off) and in Safari: playback continues past the target, at most one switch to transcode, no error message

## 26. M8 wave 1 schema (plan `m8-wave1-schema`, D160)

Goes live with `:edge`: migration `AddM8Wave1Schema` (new tables `AddonState`, `AddonData`, `ClientCatalogue`,
`UserBlock`, new columns `User.Sections` and `ServerSettings.AdminContact`, `SecurityAudit.Kind` widened to 200) and
the empty project `Snugshelf.Addons.Abstractions`. Nothing reads or writes the new tables yet except the lifecycle
participants (purge, library deletion, merge, user deletion). Mixed states: none in operation (no reader of the new
columns); the previous image refuses to start on the newer schema (D50), a rollback needs the restore of the pre-migration
backup (DATABASE "Migrations").

- [x] Migration on a populated DB: `tools/check-migrations.sh` green, `AddM8Wave1Schema` applied on both providers in `test:server:pg18` and the SQLite run; `Addons/AddonSchemaTests` (uniqueness per scope, scope CHECK, lowercase id, purge, library deletion, merge, user deletion, `UserBlock`, round trips, audit kind length, Down/Up) green on both providers (CI origin/main 2026-12-14, commit d695180)
- [x] Contract baseline: `Addons.Abstractions.Tests/BaselineTests` (requested `[10.0.0, )`, version 1.0.0, no forbidden references) and `ArchitectureTests` (layering row, abstractions namespaces) green (CI origin/main 2026-12-14, commit d695180)

## 27. M8 wave 1: addon contract and loader (plan `m8-addon-loader`, D161)

Goes live with `:edge`: migration `AddAddonLoaderColumns` (Postgres widens `Job.Kind` from 64 to 200 and
`AdminNotice.Code` from 100 to 200, both providers add `AddonState.RestorePending`), the addon contract 1.0.0, the
loader in start step 8a, the host registries, the addon store, the admin API `GET /addons`, `PUT /addons/{id}/enabled`,
`GET /addons/{id}/openapi.json` and `POST /admin/restart` (setting `Server:AllowRestart`, default true). Without an
`AddonState` row nothing loads: until the installation plan no image path creates one, so in operation the loader finds
no addon and the admin API lists none.

Mixed states:
- Image old, schema new: the previous image refuses to start on the newer schema (D50, exit code 65); a rollback needs
  the restore of the pre-migration backup (DATABASE "Migrations"), which also brings back the old `Job` and
  `AdminNotice` column widths.
- Image new, schema old: the start migrates first (backup before the migration), so the new image never runs on the old
  schema.
- Clients: `/api/v1` answers of existing endpoints do not change (`openapi:breaking`); the new admin routes are
  additive, the WebUI has no addon page yet.
- `POST /admin/restart` is live from this image on: with the compose examples (`restart: unless-stopped`) and in
  Kubernetes the server comes back; an operator without a restart policy must set `Server:AllowRestart=false`
  (DEPLOYMENT "Restart policy").

- [ ] Migration on a populated DB: `tools/check-migrations.sh` green, `AddAddonLoaderColumns` applied on both providers; `Addons/HostCatalogTests.Wider_job_kind_and_notice_code_and_RestorePending_round_trip` and `Down_returns_to_the_previous_migration_keeping_addon_rows_and_up_again_starts_with_RestorePending_false` green on both providers
- [ ] Older image refuses the newer schema (D50): `Database/StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it` green on this commit; rollback only by restore of the pre-migration backup (by hand, not checkable in operation without a rollback)
- [ ] Load checks refuse exactly the failing addon and the server starts: `Addons/LoaderTests` (manifest rules, reserved id, store schema higher, settings, throwing `Configure`, newer shared assembly, missing folder, disabled row, unknown folder) and `LoaderContributionTests.A_refused_contribution_fails_only_that_addon`
- [ ] Load context: `Addons/LoadContextTests.Two_addons_with_conflicting_library_versions_each_run_their_own_on_the_host_contract`
- [ ] Contract boundary: `ArchitectureTests/AddonContractTests` (no host assembly or type in the abstractions or a fixture, the leaky fixture is found)
- [ ] Registries: `Addons/RegistryTests` (job, timer, lock band, client event rule, audit kind, setting from `settings.json` and env, home hub visibility, health degraded keeps ready 200, start-up slot, meter name)
- [ ] Store: `Addons/AddonStoreTests` (scopes, versions, literal prefix, 256 KiB in bytes, total in characters without secrets, rollback, upgrade) and `SecretsTests`
- [ ] Core transactions: `Addons/AddonStoreLifecycleTests` (purge, library deletion, user deletion and merge callbacks, a throwing callback rolls back with `addon.failed` naming the addon, export part `addons`)
- [ ] Restore follow-up: `Addons/RegistryRestoreTests` and `HostCatalogTests.A_restore_runs_the_steps_of_loaded_addons_once_and_marks_every_other_addon_RestorePending`
- [ ] Admin API and OpenAPI: `Addons/EndpointAdminTests` (list, enable and disable with audit and `restartPending`, 404/400, admins only, availability) and `Addons/EndpointTests` (addon document, host document without addon endpoints, policies, prefixed problem codes, image ETag 304)
- [ ] Restart: `Addons/RestartTests` (202 with audit and exit code 0, 403 wrong password, 409 `feature.unavailable`, 409 `server.busy`, users refused)
- [ ] Restart in the target operation: after `POST /admin/restart` the container comes back by its restart policy (by hand, right after the rollout)
- [ ] Host collection with addons loaded: `Database/HostCollectionTests` green on both providers

## 28. People photos, user language and theme music languages (plan `people-theme-languages`, D162)

Goes live with `:edge`: migration `AddPeopleThemeLanguages` (new table `ItemTheme` replaces the theme columns of
`Item`, new columns `Item.OriginalLanguage`, `Person.PhotoPath`, `Person.PhotoBlurHash`, `User.ThemeOwnLanguage`,
`User.Locale` nullable and set to `null` for every user; after going live only reversible by a restore), the addon
contract 1.1.0 (theme sources), person photos cached in `{Paths:Cache}/images/people` with the route
`GET /people/{id}/photo` and the housekeeping step `person-photos`, the original language from TMDB on the next refresh,
`PUT /users/me/language` and `PUT /users/me/theme-language` with the events `user-language` and `theme-language`, theme
music per language (local `theme.<ll>.<ext>` files, tvthemes as the built-in source) selected per user, and the account
page with the language select and the theme option.

Mixed states:
- Image old, schema new: the previous image refuses to start on the newer schema (D50, exit code 65); a rollback needs
  the restore of the pre-migration backup (DATABASE "Migrations"), which also brings back the theme columns and the old
  `Locale` values.
- Image new, schema old: the start migrates first (backup before the migration), so the new image never runs on the old
  schema.
- Open WebUI tab of the old image after the rollout: it keeps the old `themeUrl` without `v`; it still plays, because the
  route is unchanged and selects the variant for the token's user at request time. Its photo URLs still point to the
  `/images/tmdb/` pass-through, which keeps working; a reload brings the new URLs.
- Apps and other clients: every `/api/v1` change is additive (`openapi:breaking`); a client must treat a changed `v` in
  `themeUrl` as a new file. Users without a stored language see the UI in the base of the server's `MetadataLanguage`
  when it is `de` or `en`, otherwise `en`; signed out the WebUI follows the browser language.
- Person photos and original languages fill in on the next metadata refresh of a title; until then the photo route
  fetches a missing photo once on the first request.

- [ ] Migration on a populated DB: `tools/check-migrations.sh` green, `AddPeopleThemeLanguages` applied on both providers; `Migrations/PeopleThemeLanguagesMigrationTests` (moved theme rows keep source, path, size and time, every `Locale` null, a second row of the same source and language refused, Down) green on both providers
- [ ] Older image refuses the newer schema (D50): `Database/StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it` green on this commit; rollback only by restore of the pre-migration backup (by hand, not checkable in operation without a rollback)
- [ ] Lifecycle: `Purge/ItemThemeParticipantTests` (purge removes the item's rows, merge drops the source's rows and keeps the target's) green on both providers
- [ ] User language: `Users/UserLanguageTests` (stored, reset and returned; 400 for other values and a missing body; event to the own user only; admin lists without language; invited user unset, export with the stored value; effective language from the server language; `decide` without `uiLanguage` uses the effective language for forced subtitles), `Core.Tests/UiLanguagesTests`, `Server.Tests/EventFormatTests` and `EventHubTests`, web `i18n/userLanguage.test.ts` and `pages/account.test.tsx`, E2E `admin.spec.ts` (setup admin stores `en` before the D120 case)
- [ ] Person photos: `Metadata/PersonPhotoTests` (prefetch outside the transaction, changed path, no download for a stored path, guest stars only through the route, widths and formats, token and visibility, single download for parallel requests and the 10 min failure memory, refetch after a lost file), `Metadata/CastTests`, `Housekeeping/PersonPhotoStepTests`, `Metadata.Tests/ImageStoreTests` green on both providers
- [ ] Original language: `Metadata/OriginalLanguageTests` (ISO 639-1 only, no `ItemIdentityChanged`, a refresh without it keeps it), `Addons.Tmdb.Tests/Client/TmdbMetadataTests` green on both providers
- [ ] Theme languages and selection: `Metadata/ThemeTests` (one row per language, the scan sees an added language file, a local language row suppresses downloads of that language, `ThemeDownload` off removes downloaded rows, the route serves the variant each user selects and `v` follows the option and the file), `Metadata.Tests/ThemeSelectionTests`, `ThemeFilesTests`, `Scanning.Tests/ThemeFileDetectionTests` green on both providers
- [ ] Theme sources (contract 1.1.0): `Addons/ThemeSourceTests` (addon source for movies and shows, throwing source keeps its rows, a disabled addon loses them without a restart, longest addon id and source name fit), `Addons/LoaderContributionTests` (unlisted theme source refused), `Addons.Abstractions.Tests/BaselineTests` (version 1.1.0) green
- [ ] Theme option: `Users/ThemeLanguageTests` (stored and returned, 400 without a value, event to the own user only, admin lists without the option), web `pages/account.test.tsx` (switch disabled while theme music is off, payload, event, invalidation) and `ui/ThemeMusic.test.tsx` (another `v` is another file)
- [ ] By hand on `:edge` after the rollout: a German and an English test account each see the UI in their account language; on a title with local theme variants (for example `theme.mp3` and `theme.de.mp3`) the theme option changes the played variant

## 29. Feedback J: YouTube per user and detail page findings (plan `feedback-j`, D164)

Goes live with `:edge`: migration `ReplaceYouTubeFollowsWithAccountLinks` (drops `YouTubeChannel`, `YouTubeFollow`,
`YouTubeVideo`, `ServerSettings.YouTubeApiKeyEncrypted` and every `youtube-video` notification; new tables
`YouTubeAccountLink`, `YouTubeChannelMute`, `YouTubeSeenVideo`; `YouTubeVideoState.UpdatedAt`; after going live only
reversible by a restore), the YouTube account link on `/account/youtube` with live Data API reads, the RSS ticker with
per-channel bells, channel and playlist pages, continuous play, the removal of 15 YouTube operations (listed in
`docs/api/breaking-allowed.txt`), the extended `play-target` answer, the detail page play button with Resume and From
start, the poster progress, the compact "Ueberrasch mich" tile and the modal scroll lock.

Mixed states:
- Image old, schema new: the previous image refuses to start on the newer schema (D50); a rollback needs the restore of
  the pre-migration backup, which brings back follows, videos and the API key.
- Image new, schema old: the start migrates first (backup before the migration).
- Open WebUI tab of the old image after the rollout: its YouTube page calls removed operations and shows errors until a
  reload; every other page keeps working (`play-target` is additive).
- Existing YouTube users lose their follows by design (D164) and have to link their account; operators must set the
  Google client to "In production" (DEPLOYMENT) or links fall to `needs-relink` after 7 days.

- [x] Migration on a populated DB: `tools/check-migrations.sh` green, `Migrations/YouTubeAccountLinkMigrationTests` green on both providers (CI origin/main 2026-12-17, commit cf79c96)
- [x] Older image refuses the newer schema (D50): `Database/StartupTests` green on this commit; rollback only by restore (by hand, not checkable in operation without a restore); the restore rollback itself not checked (CI origin/main 2026-12-17, commit cf79c96)
- [x] Link, unlink, relink reasons, token never in answers, logs or export, SecurityAudit kinds: `YouTube/*` integration tests green on both providers (CI origin/main 2026-12-17, commit cf79c96)
- [x] Ticker dedupe, bells, retention, notification text at read time: `YouTube/*` and `Housekeeping/*` green on both providers (CI origin/main 2026-12-17, commit cf79c96)
- [x] Play target, season to open, detail header progress and caption: `Items/PlayTargetTests`, `Views/Routes/Items/*`, `Metadata.Tests/PlayTargetRulesTests` green (CI origin/main 2026-12-17, commit cf79c96)
- [x] `e2e` green on prefix and lan with `youtube.spec.ts`, `layout.spec.ts`, `detail-play.spec.ts`, `surprise.spec.ts`, `item-edit.spec.ts`, `player.spec.ts` (CI origin/main 2026-12-17, commit cf79c96)
- [ ] By hand on `:edge` with a real Google client in "In production" behind an https redirect URI: link, subscriptions, playlists, channel page, new video notification end to end, bell off and on
- [ ] By hand on `:edge`: the link still works 8 days later (no `needs-relink`); revoking access on the Google permissions page sets `needs-relink` at the next ticker run
- [ ] By hand on `:edge`: quota exhaustion shows the quota message and RSS notifications go on
- [ ] By hand on `:edge`: continuous play starts the next video after the countdown in Chrome, Safari and iOS Safari (autoplay), and falls back to the normal start when autoplay is blocked
- [ ] By hand on `:edge`: detail page of a started series opens the season of the last watched episode, shows "Fortsetzen" and "Von vorn", the poster progress and season and episode below

## 30. M8 wave 2: neutral item kinds (plan `m8-neutral-item-kinds`, D165)

Goes live with `:edge`: migration `NeutralItemKinds` (rewrites `Item.Kind` from the PascalCase enum names `Movie` ..
`Clip` to the lowercase registered kinds `movie` .. `clip`, both providers; `Down` restores the old values; after going
live only reversible by a restore) and the item kind registry `IItemKinds`: core features decide by role, flag and
content kind of the kind a library type registers, never by its name. API values (`movie`, `show`, `season`,
`episode`, `clip`), the OpenAPI enum `ItemKind`, the import vocabulary `ImportItemKind` and every stored import
`IdentityHash` stay unchanged.

Mixed states (image x database):

| Image | Database | Result | Evidence |
|---|---|---|---|
| old | old (before `NeutralItemKinds`) | today's state | previous releases |
| new | old | the start backs up, then migrates; every item keeps its kind under the lowercase name | `Kinds/NeutralItemKindsMigrationTests`, `BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema` |
| new | new | normal operation | the whole IntegrationTests project |
| old | new (migrated) | not supported: the start refuses the unknown migration (D50) and touches nothing; roll back by pinning the old digest and restoring the pre-upgrade backup | `Database/StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it` |

An open WebUI tab of the old image keeps working after the rollout: the API values of item kinds are unchanged.

- [x] Migration on a populated DB: `tools/check-migrations.sh` green, `Kinds/NeutralItemKindsMigrationTests` (the five video kind names lowercased by `Up`, an unknown stored kind left as is, all restored exactly by `Down`) green on both providers. Ran green locally on the plan branch on 2026-12-17 (Postgres 18 and SQLite); green in the origin/main pipeline of 47d3c0da (2026-12-18)
- [x] Older image refuses the newer schema (D50): `Database/StartupTests` green in the origin/main pipeline of 47d3c0da (2026-12-18); the restore rollback itself not checked (by hand)
- [x] Registry, value type and conversion: `Core.Tests/Items/Kinds/*`, `Kinds/RegistryStartTests`, `Kinds/KindPersistenceTests`, `Kinds/KindQueryTests`, `Kinds/KindJsonTests`, `ArchitectureTests/ItemKindNames` green in the origin/main pipeline of 47d3c0da (2026-12-18)
- [x] Roles, not names: `Kinds/Role*Tests` (test library types `testfilms`, `testserien`, `testschnipsel`) and `Kinds/OrphanKindTests` green on both providers in the origin/main pipeline of 47d3c0da (2026-12-18)
- [x] Import hashes unchanged: `Import.Tests/SourceSnapshotTests` (golden `IdentityHash` values) green in the origin/main pipeline of 47d3c0da (2026-12-18)
- [x] By hand on `:edge` after the rollout: a movie, a show with seasons and episodes and a clip library browse, play, resume and schedule as before; a Plex import run finds no new unmatched items. Checked on `:edge` on 2026-12-19/20: browse, play, resume and schedule confirmed by hand; the Plex dry run on 0.1.0-edge.187 (import fix 6dbc1d1e) succeeded with every library below 2 % unmatched, except a Plex-only library that has no Snugshelf counterpart (all unmatched by design)

## 31. M8 wave 2: catalogue ids (plan `m8-catalogue-ids`, D166)

Goes live with `:edge`: migration `CatalogueIds` (both providers; TMDB ids of requests, wishes, recommendations and
notification targets become catalogue ids `tmdb` plus key, `MediaRequest.TvdbId` moves into `AlternateIds`, people and
TMDB collections get `ProviderId`/`ProviderKey`, `Collection.Kind` `Tmdb` becomes `Provider`, `AddedAtSource` `Arr`/`Nfo`
become `Provider` with `AddedAtProvider` `snugshelf.arr`/`snugshelf.nfo`, `MatchQuery` becomes `MatchKey`, changed items
get a new `UpdatedAt`; after going live only reversible by a restore) and the breaking API change to `catalogueId`
(`tmdb:603`) in routes, query and sort values and ten schemas, `CollectionKind` `provider` and `AddedAtSource`
`provider` with `addedAtProvider`, item views with `catalogueId`.

Mixed states (image x database):

| Image | Database | Result | Evidence |
|---|---|---|---|
| old | old (before `CatalogueIds`) | today's state | previous releases |
| new | old | the start backs up, then migrates; every id keeps its value under the new columns | `Migrations/CatalogueIdsMigrationTests`, `BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema` |
| new | new | normal operation | the whole IntegrationTests project |
| old | new (migrated) | not supported: the start refuses the unknown migration (D50) and touches nothing; roll back by pinning the old digest and restoring the pre-upgrade backup | `Database/StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it` |

Mixed states (client x API, breaking change):

| Client | Result | Evidence |
|---|---|---|
| WebUI tab of the old image, open during the rollout | Discover reads (`/discover/{kind}/603`) and writes (wish, request, recommendation with `tmdbId`) answer 400 `discover.id_invalid` until the page is reloaded; nothing is stored | `RequestCatalogueIdTests.Malformed_ids_answer_400_and_a_provider_no_catalogue_serves_answers_404` |
| Bookmarks and shared links `/discover/{kind}/{number}` | the new WebUI shows the 400 error of the title; no redirect (D166 (7)) | not checkable automatically (by hand on `:edge`) |
| API-key clients and view clients holding `discover/movie/603` | 400 on the raw API, `view.not_found` on the view route | `DiscoverViewTests.Discover_and_the_title_page_pass_the_kit_and_carry_the_store_policy` |
| Delta sync clients | items whose added-at source changed come with the next delta (`UpdatedAt` set by the migration) | `Migrations/CatalogueIdsMigrationTests` |
| Consumers of the user export | keys `catalogueId`/`targetCatalogueId` instead of `tmdbId`/`targetTmdbId`; aired notification payloads keep `tmdbId` | `Purge/SocialRowsTests.Full_export_lists_only_the_own_social_rows`, `Requests/RequestExportTests` |

- [x] Migration on a populated DB: `tools/check-migrations.sh` green, `Migrations/CatalogueIdsMigrationTests` (exact values after `Up` and `Down`, NFO set without provider, `UpdatedAt`, SQLite search triggers intact, `Down` refuses foreign providers) green on both providers in the origin/main pipeline of 09cced9b (2026-12-19, the first green one after the merge commit; fix 7cba9fcf)
- [x] Older image refuses the newer schema (D50): `Database/StartupTests` green in the origin/main pipeline of 09cced9b (2026-12-19, the first green one after the merge commit; fix 7cba9fcf); the restore rollback itself not checked (by hand)
- [x] Value type and contract: `Core.Tests/Catalogue/CatalogueIdTests`, `Server.Tests/OpenApiCatalogueIdTests` and `ArchitectureTests/CatalogueLiterals` (scan for `"tmdb"` in Core and Data) green in the origin/main pipeline of 09cced9b (2026-12-19, the first green one after the merge commit; fix 7cba9fcf); `openapi:breaking` reported the intended break in the pipeline of the merge commit, now listed in `docs/api/breaking-allowed.txt`
- [x] Discover, wishes and requests: `Requests/RequestCatalogueIdTests`, `Metadata/DiscoverDetailsTests`, `Views/Routes/Browse/DiscoverViewTests`, `Arr/ArrRequestSenderTests` (tvdb id from `AlternateIds`) green on both providers in the origin/main pipeline of 09cced9b (2026-12-19, the first green one after the merge commit; fix 7cba9fcf)
- [x] Recommendations, notifications and export: `Social/RecommendationTests`, `Notifications/EpisodeAirCheckTests` (aired notification not repeated over the upgrade), `Purge/SocialRowsTests` green in the origin/main pipeline of 09cced9b (2026-12-19, the first green one after the merge commit; fix 7cba9fcf)
- [x] People, collections, added at, items, admin content: `Metadata/ProviderLinkTests`, `Items/ItemCatalogueIdTests`, `Collections/CollectionTests`, `Scanning/ScanTests`, `Import/Runs/ImportRunTests`, `Admin/AdminContentTests` green on both providers in the origin/main pipeline of 09cced9b (2026-12-19, the first green one after the merge commit; fix 7cba9fcf)
- [x] WebUI: `test:web` and `e2e` (discover detail on `/discover/movie/tmdb:603`, a11y) green in the origin/main pipeline of 09cced9b (2026-12-19, the first green one after the merge commit; fix 7cba9fcf)
- [x] By hand on `:edge` after the rollout: Discover detail, wish, request (movie and show with Sonarr), recommendation and a request-available notification work with `tmdb:` ids; a TMDB collection shows as provider collection; an old bookmark `/discover/movie/603` shows the error, a reload of an open old tab works. Checked on `:edge` 0.1.0-edge.186 on 2026-12-19: confirmed by hand, two request-available notifications written after the update

## 32. M8 wave 2: neutral core tables (plan `m8-neutral-core-tables`, D167)

Goes live with `:edge`: migration `NeutralCoreTables` (both providers; `ArrInstance`, `ArrRequestTarget`,
`ArrLibraryEntry`, `ArrUnmonitorPending` and `YouTubeVideoState` become `ExternalService`, `ExternalServiceTarget`,
`ExternalHolding` with `ExternalHoldingCatalogueId`, `ExternalPendingAction` and `FeedEntryState`, every row with its id;
the *arr columns of `MediaRequest` become `ServiceId`, `ExternalEntryKey` and `TargetSettings`; new empty tables
`FeedSource`, `FeedFollow`, `FeedEntry`; after going live only reversible by a restore) and the request locks
`request-title` (rank 33) and `request-send` (rank 34) instead of `arr-request:`. No API change: `openapi.json`,
`schema.gen.ts`, `web-contract.json`, the WebUI and the locales are untouched by the plan's diff.

Tick state: "plan branch" = the per-task class runs of T1c to T4 on both providers and
`VERIFY_LEVEL=quick node .claude/verify.js` on the plan tree. Items that need the full `Snugshelf.IntegrationTests` run,
the origin/main pipeline or `:edge` stay open until then.

Mixed states (image x database):

| Image | Database | Result | Evidence |
|---|---|---|---|
| old | old (before `NeutralCoreTables`) | today's state | previous releases |
| new | old | the start backs up, then migrates; every row keeps its id and its values in the new tables | `BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema`, `Migrations/NeutralCoreTablesMigrationTests.Up_carries_every_row_over_with_its_id_and_Down_restores_the_old_rows_exactly` |
| new | new | normal operation | the whole IntegrationTests project |
| old | new (migrated) | not supported: the start refuses the unknown migration (D50) and touches nothing; roll back by pinning the old digest and restoring the pre-upgrade backup (`Down` only by restore after going live; a `Down` that would lose a row refuses and changes nothing) | `Database/StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it`, `Migrations/NeutralCoreTablesMigrationTests.Down_refuses_a_row_the_old_schema_cannot_hold_and_changes_nothing`; the restore rollback itself not checked (by hand) |

Mixed states (external systems x new image):

| System | Result | Evidence |
|---|---|---|
| Sonarr/Radarr webhooks configured against the old image | keep working: the URL `/hooks/arr/{instanceId}` names a kept id, the secret hash is carried over | `Migrations/NeutralCoreTablesServiceViewTests.The_migrated_api_key_still_decrypts_and_the_seeded_webhook_secret_is_accepted` |
| Sonarr/Radarr API calls of the new image | the API key written by the old image still decrypts (Data Protection purpose kept) | `Migrations/NeutralCoreTablesServiceViewTests.The_migrated_api_key_still_decrypts_and_the_seeded_webhook_secret_is_accepted` (`test` answers `ok: true`) |
| A pending unmonitor written by the old image | carried over as `ExternalPendingAction` with the exact action kind, payload, attempts and last error, then processed and removed by the new processor like a new one | values: `Migrations/NeutralCoreTablesMigrationTests.Up_carries_every_row_over_with_its_id_and_Down_restores_the_old_rows_exactly`; processing of a new row: `Cleanup/ArrDelete/DeleteViaManagerTests.A_deleteViaArr_rule_on_monitored_episodes_is_stored_answered_and_executed_with_the_pinned_names`; a migrated row processed end to end not checked (by hand on `:edge`) |
| An `Executing` `DeleteViaArr` candidate started on the old image | resumes on the new image at its stored step: the stored action value `DeleteViaArr` is unchanged, `FilesDeleted.instanceId` names a kept service id | stored value: `Cleanup/ArrDelete/DeleteViaManagerTests.A_deleteViaArr_rule_on_monitored_episodes_is_stored_answered_and_executed_with_the_pinned_names`; ids kept: `Migrations/NeutralCoreTablesMigrationTests.Up_carries_every_row_over_with_its_id_and_Down_restores_the_old_rows_exactly`; the resume across an image change not checkable automatically (by hand) |
| API clients and the WebUI | no change: same paths, schemas and values (`deleteViaArr`, `inArrMonitored`, `arrKind`, `kind: "sonarr"`, `is4K`, target fields, export `quality: "4k"`) | plan diff leaves `docs/api/openapi.json`, `web/src/api/schema.gen.ts` and `web-contract.json` unchanged; `Migrations/NeutralCoreTablesServiceViewTests`, `Migrations/NeutralCoreTablesRequestViewTests.Carried_over_requests_answer_their_overrides_and_their_chosen_targets` |

Items per acceptance criterion of the work package:

- [x] (1) No replaced table, column or symbol: `ArchitectureTests/NeutralCoreTablesTests` (`No_source_outside_the_migrations_names_a_replaced_table_column_or_symbol`, `The_model_snapshots_of_both_providers_hold_no_replaced_table_or_column`, `The_replaced_members_no_longer_exist`, negative controls `The_scan_reports_every_line_of_the_fixture`, `The_snapshot_check_reports_old_tables_and_the_old_request_columns`) green on the plan branch (quick verify)
- [x] (2) Migration: `tools/check-migrations.sh` and `Migrations/NeutralCoreTablesMigrationTests` (`Up_carries_every_row_over_with_its_id_and_Down_restores_the_old_rows_exactly`, `Down_refuses_a_row_the_old_schema_cannot_hold_and_changes_nothing`, `On_sqlite_the_rebuilt_MediaRequest_table_equals_the_one_of_a_fresh_database`), `Migrations/CatalogueIdsMigrationTests`, `Cleanup/ArrOwnershipUpgradeTests`, `Migrations/YouTubeAccountLinkMigrationTests`; settings records `Integrations.Tests/ArrSettingsTests` green on both providers on the plan branch
- [x] (3) No API change: the plan diff leaves `docs/api/openapi.json` and `web/src/api/schema.gen.ts` unchanged, `npm run api:check` green in quick verify on the plan branch
- [x] (4) Old-schema rows served after the migration: `Migrations/NeutralCoreTablesServiceViewTests` (`The_migrated_sonarr_service_answers_its_view_with_both_targets`, `The_migrated_api_key_still_decrypts_and_the_seeded_webhook_secret_is_accepted`, `Renaming_the_migrated_sonarr_service_keeps_the_armed_rule_armed_and_the_holdings`), `Migrations/NeutralCoreTablesRequestViewTests.Carried_over_requests_answer_their_overrides_and_their_chosen_targets` green on both providers on the plan branch
- [x] (5) Service and target writes: `Arr/ArrTests.Instances_and_targets_are_stored_as_service_rows_of_the_arr_addon_with_one_default_per_content_kind_and_quality` (incl. 409 `arr.unmonitor_pending`) green on both providers on the plan branch
- [x] (6) Content kind: `Core.Tests/Items/Kinds/LibraryTypeRegistryTests.A_type_whose_top_level_kinds_name_two_content_kinds_or_none_gives_no_content_kind`, `Core.Tests/Integrations/ArrKindsTests`, `Arr/ArrOwnershipTests.Coverage_lists_the_instances_whose_root_lies_in_a_library_folder`, `Libraries/LibraryTests.Arr_kind_follows_the_type_and_a_library_change_needs_no_cleanup_lock`, `Scanning/ScanTests.No_date_added_without_an_instance_of_the_kind_and_no_lookup_for_clips` green on both providers on the plan branch
- [x] (7) Locks: `Data.Tests/JobLockKeysTests` (`Request_keys_carry_the_catalogue_provider_and_the_old_arr_request_key_is_unknown`, `Title_keys_sort_before_every_send_key_and_send_keys_by_service`, `Catalog_order_matches_the_documented_ranks`), `Core.Tests/Requests/RequestLockKeysTests`, `Requests/RequestLockProtocolTests` (`Two_creates_of_one_title_to_two_services_give_one_request_and_one_duplicate`, `A_create_whose_default_moves_to_another_service_before_the_lock_sends_to_the_new_service`, `A_create_whose_default_moves_on_every_round_answers_conflict_after_three_rounds_and_writes_nothing`, `A_retry_whose_target_now_resolves_to_another_service_sends_there`, `A_send_whose_service_moved_after_the_lock_makes_no_arr_call_and_stays_approved`, `Cancel_waits_only_for_the_send_lock_of_its_service_and_an_approve_without_season_change_takes_no_title_lock`) green on both providers on the plan branch
- [x] (8) Holdings: `Arr/ArrLibrarySyncTests.A_series_keeps_one_holding_whose_catalogue_id_rows_follow_the_ids_of_its_entry`, `Integrations.Tests/ArrLibraryRowsTests.Entry_keys_come_in_numeric_order_with_one_catalogue_id_row_per_known_id`, `Requests/ArrLibraryQueriesTests.Held_titles_come_in_numeric_entry_order_a_tvdb_only_series_is_found_and_the_cutoff_is_24_hours` (since D170 `HoldingQueriesTests` and `ArrHoldingsTests`, ordinal entry order), `Metadata/DiscoverTests.A_holding_on_the_profile_of_a_sent_4K_request_counts_as_4K_and_as_standard_without_it` green on both providers on the plan branch
- [x] (9) Deletion through a media manager: `Cleanup/ArrDelete/DeleteViaManagerTests.A_deleteViaArr_rule_on_monitored_episodes_is_stored_answered_and_executed_with_the_pinned_names`, `Cleanup.Tests/ArrDelete/DeleteViaArrUnitTests` (since D170 `DeleteViaManagerUnitTests`), `Core.Tests/CleanupContractsTests`, `ArchitectureTests/WebContractTests` (`web-contract.json` unchanged) green on both providers on the plan branch
- [x] (10) Service change: `Cleanup/CleanupArrOwnershipTests.A_sonarr_base_url_change_resets_the_series_rules_deletes_its_holdings_and_a_running_candidate_refuses_its_delete` green on both providers on the plan branch
- [x] (11) YouTube states: `YouTube/YouTubeFeedEntryStateTests` (state write and read back, unlink, housekeeping 181/179 days, export part `youTube`), `Feeds/FeedTablesTests.Deleting_a_user_deletes_the_users_follows_and_feed_entry_states_of_every_source_kind`, `Users/UserDeletionTableTests` green on both providers on the plan branch
- [x] (12) Feed tables: `Feeds/FeedTablesTests` (cascades from library, user and source; uniqueness of follows and entries) green on both providers on the plan branch
- [x] (13) Docs: D167, DATA_MODEL, ADDONS.md 2.2 and 6.3, ARCHITECTURE.md lock catalogue, REQUESTS, DELETION_RULES, this section and the CLAUDE.md files updated within budget; the roadmap task ticked by the main session
- [x] (14) The full `Snugshelf.IntegrationTests` run (`dotnet test`) green against a CI-style `postgres:18` on the Docker host and on SQLite, and quick verify green on the final plan tree (2026-12-18 on the code of `113f6823`: 3516 total, 3471 passed, 42 skipped, 3 failed on Postgres only: `VersionsTests` (2) and `ReactivationTests` (1), merge on match, code this plan does not touch; both classes green alone, 45 of 45)
- [x] The whole chain (`check:migrations`, `test:server:pg18`, `test:web`, `e2e`) green in the origin/main pipeline of 09cced9b (2026-12-19)
- [x] By hand on the first `:edge` with this migration: the start backs up and applies `NeutralCoreTables`; the *arr instances, request targets and requests look as before in the WebUI; a Sonarr/Radarr webhook still triggers a scan; a request to Sonarr and to Radarr sends; held titles show on Discover after the next library sync; a pending unmonitor (if any) is processed; a YouTube video's watched state is kept (2026-12-19 on `:edge`, server log and database: backup then both migrations at the first start, 4 services and 4 targets carried, 3 webhooks triggered a partial scan, two movie and two show requests sent, 2196 holdings after the sync, no pending unmonitor, a YouTube position of 2026-12-17 kept)

## 33. M8 wave 2: library types, views and notifications on the addon contract (plan `m8-ext-library-types`, D168)

Goes live with `:edge`: addon contract 1.3.0 (library types, view contributions, notification kinds, translations,
named endpoints); the built-in video types and views run through the same adapters as addon contributions; the library
type registry is frozen after start step 8a (a built-in conflict ends the start with exit code 79); migration
`WiderAddonKeys` (both providers: `UserNotification.Kind` 32 -> 200 characters, `User.NotificationPrefs` without its
2000-character limit; `Down` refuses while a value does not fit; after going live only reversible by a restore); new
operation `GET /library-types` (`listLibraryTypes`); `ItemKind` in `openapi.json` is an open string (the 25
`openapi:breaking` lines of D168 (6) in `docs/api/breaking-allowed.txt`); additive fields `typeAvailable` (libraries),
`text` (notification list), `switches` (notification prefs); client event `addons-changed`. Without a third-party
addon installed, every built-in view document, library and notification answers as before (golden fixtures), except the
deliberate additive `text` field of the notification list in `notifications.json` (D168 (c)).

Tick state: "plan branch" = the per-class runs of the plan's IntegrationTests on both providers and
`VERIFY_LEVEL=quick node .claude/verify.js` on the plan tree. Items that need the full `Snugshelf.IntegrationTests`
run, the origin/main pipeline or `:edge` stay open until then.

Mixed states (image x database):

| Image | Database | Result | Evidence |
|---|---|---|---|
| old | old (before `WiderAddonKeys`) | today's state | previous releases |
| new | old | the start backs up, then migrates; existing notifications and prefs are kept unchanged | `BackupRestoreTests.Start_and_db_upgrade_back_up_before_migrating_an_existing_schema`, `Database/WiderAddonKeysTests.Long_addon_keys_are_stored_and_read_back` |
| new | new | normal operation | the whole IntegrationTests project |
| old | new (migrated) | not supported: the start refuses the unknown migration (D50) and touches nothing; roll back by pinning the old digest and restoring the pre-upgrade backup (`Down` refuses while a kind is longer than 32 or prefs longer than 2000 characters and changes nothing) | `Database/StartupTests.Older_image_against_a_newer_schema_aborts_without_touching_it`, `Database/WiderAddonKeysTests.Down_refuses_a_long_kind_or_long_prefs_and_runs_once_they_fit`; the restore rollback itself not checked (by hand) |

Mixed states (clients x new image):

| Client | Result | Evidence |
|---|---|---|
| A client generated from the old `openapi.json` (closed `ItemKind` enum) | unchanged while no addon library type is installed: the built-in kinds and their values are the same five; once an addon type registers kinds, its items reach such a client with an unknown kind value, which the open string of D168 (6) allows and a strict enum client may refuse | `openapi:breaking` reports only the 25 allowed lines (`CI_COMMIT_BEFORE_SHA=3ca565d7 node tools/ci/openapi-breaking.mjs parent`); built-in kinds: `Addons/LibraryTypeTests.List_library_types_names_every_type_with_labels_capabilities_and_kinds_for_any_signed_in_user`; a real strict generated client not checked |
| An open WebUI tab of the old image | keeps working: every changed answer only adds fields (`typeAvailable`, `text`, `switches`), the old prefs `off` and `kinds` stay | `npm run api:check`; `Addons/AddonNotificationTests`; the old tab itself not checked (by hand) |
| Server views of a catalogue registered before the rollout | built-in documents unchanged in all four catalogues, except the deliberate additive `text` field of the notification list in `notifications.json` (D168 (c)) | `Views/Golden/GoldenViewTests` (fixtures committed before the change; `notifications.json` gained `text` on purpose) |

Items per acceptance criterion of the work package:

- [ ] Contract 1.3.0 and layering: `Addons.Abstractions.Tests/BaselineTests`, `ArchitectureTests/Layering` (the library type project -> abstractions; since D176 section 40), `ArchitectureTests/RegistrySourceScans` (with negative controls) green on the plan branch
- [ ] Built-ins on the contract, documents unchanged except the deliberate `text` field in `notifications.json` (D168 (c)): `Views/Golden/GoldenViewTests` and every existing suite green on both providers on the plan branch
- [ ] Frozen registry: `Core.Tests/Items/Kinds/LibraryTypeRegistryTests`, `Kinds/RegistryStartTests` (exit code 79), `Addons/LibraryTypeTests.A_slot_12_step_sees_the_addon_type_and_no_singleton_reads_the_registry_while_it_is_built` green on both providers on the plan branch
- [ ] Books fixture: `Addons/LibraryTypeTests` (scan counts and index numbers, invalid chain, `shelf_color_invalid`), `Addons/AddonViewTests` (every contribution, URL guard, admin section), `Addons/LibraryFixtureLoadTests` (next to `Fixtures.Old`) green on both providers on the plan branch
- [ ] Loader refusals: `Addons/LoaderContributionTests` green on both providers on the plan branch
- [ ] 9.2 rows: `Addons/LibraryTypeUnavailableTests`, `Cleanup/CleanupArrUpgradeStepTests`, `Addons/AddonNotificationTests.While_the_addon_is_disabled_its_notifications_are_hidden_and_its_switch_survives_a_core_change` green on both providers on the plan branch
- [ ] Runtime disable: `Addons/AddonViewTests.Disabling_at_runtime_takes_the_contributions_away_at_once_and_sends_addons_changed` green on both providers on the plan branch
- [ ] `listLibraryTypes`, open `ItemKind`: `Addons/LibraryTypeTests.List_library_types_*`, `npm run api:check`, `openapi:breaking` with only the allowed lines
- [ ] Addon notifications and problems: `Addons/AddonNotificationTests`, `Addons/AddonProblemTextTests`, `Server.Tests/Localization/NotificationTextsTests` green on both providers on the plan branch
- [ ] Migration: `tools/check-migrations.sh`, `Database/WiderAddonKeysTests` green on both providers on the plan branch
- [ ] WebUI: `web/tests/library-type-literals.test.ts` (with negative control), the unit tests of `ui/libraries`, `ui/items`, `notifications/model`, `account/NotificationPrefsSection`, E2E `admin.spec.ts` (type list in the dialog), `library-tabs.spec.ts`, `notifications.spec.ts` green in quick verify and E2E
- [ ] The whole chain (`check:migrations`, `test:server:pg18`, `test:web`, `e2e`, `openapi:breaking`) green in the origin/main pipeline after the push
- [ ] By hand on the first `:edge` with this migration: the start backs up and applies `WiderAddonKeys`; `/admin/libraries` shows the type select with Movies, Shows, Filler and YouTube in both languages and each existing library row with its type label, no "Addon disabled" marker; existing libraries browse, play and scan as before; the library tabs and the settings tabs are unchanged; the notification bell lists the existing notifications with their lines and `/account` shows the five notification switches with their states kept; Live TV channels keep their fillers and no `livetv.fillers_unavailable` or `cleanup.rule.library_type_unavailable` notice appears
- [ ] By hand with a test addon (only where an addon package can be placed below `/config/addons` of a test instance, not on the production `:edge`): an addon library type appears in the type select; disabling the addon and restarting marks its library "Addon disabled" for admins and hides it from users; enabling it again brings the library and its notifications back

## 34. M8 wave 2: metadata and catalogue providers on the addon contract (plan `m8-ext-metadata-catalogue`, D169)

Goes live with `:edge`: addon contract 1.4.0 (metadata providers, catalogue providers, provider images); the built-in
NFO and TMDB providers run through the same adapters as addon providers; the provider registries are frozen with the
library types after start step 8a; library setting `MetadataProviders` (no migration, absent = the type's default
`["nfo", "tmdb"]` for movies and shows); new operations `GET /metadata-providers` (`listMetadataProviders`),
`GET /discover/lists` (`listDiscoverLists`) and `GET /images/provider/{providerId}/{key}` (`getProviderImage`);
additive `provider` on `listMatchCandidates`, `GET /discover?provider=&list=`, `defaultMetadataProviders` on
`listLibraryTypes`, `requestable` on Discover titles. **Behaviour change:** without an active catalogue provider (no
TMDB key and no addon catalogue) the Discover operations, person titles and similar titles answer 409
`feature.unavailable` instead of 503 `metadata.provider_unavailable`, and fix-match candidates and match without an
active metadata provider answer 409 `metadata.no_provider` instead of 503. Without a third-party addon and with a TMDB
key every view document answers as before (golden fixtures), except the deliberate anime rows of `discover.json`
(the `discover` view shows every Discover list, D169 (6)) and `requestable: true` in the three catalogue title
fixtures.

Tick state: "plan branch" = the per-class runs of the plan's IntegrationTests on both providers and
`VERIFY_LEVEL=quick node .claude/verify.js` on the plan tree. Items that need the full `Snugshelf.IntegrationTests`
run, the origin/main pipeline or `:edge` stay open until then.

Mixed states (image x database): no migration. Stored values keep their form (tmdb person photo paths, wish and request
posters, `tmdb.aired`), so a library without a stored `MetadataProviders` behaves as before.

| Image | Database | Result | Evidence |
|---|---|---|---|
| new | data of the old image | libraries use the type's default list, shows keep `tmdb.aired`, existing tmdb photo files are reused without a download | `Addons/ProviderRegistryTests.The_default_ordering_follows_the_first_registered_provider_with_orderings_even_when_it_is_inactive`, `Metadata/PersonPhotoTests.A_second_title_crediting_a_stored_path_downloads_nothing`, `Metadata.Tests/ProviderImageKeysTests.Cache_sources_keep_tmdb_paths_and_prefix_other_keys_with_the_provider` |
| old (rollback by pinning the old digest) | data the new image wrote | expected: the old image does not read the stored `MetadataProviders` key and refreshes with NFO and TMDB as before; an ordering of an addon provider is unknown to it | not checked (by hand on a rollback) |

Mixed states (clients x new image):

| Client | Result | Evidence |
|---|---|---|
| An open WebUI tab of the old image, or an app generated from the old `openapi.json` | additive answers keep working (`requestable`, `defaultMetadataProviders`, new operations unused); the only change is 503 -> 409 without a catalogue provider (Discover, person titles, similar titles, title details, requests and recommendations of Discover titles) and 503 -> 409 `metadata.no_provider` for fix-match without a provider; clients are expected to treat both as "feature off" | `openapi:breaking` reports no change (`CI_COMMIT_BEFORE_SHA=420009b9 node tools/ci/openapi-breaking.mjs parent`; every changed operation declares its 409), `npm run api:check`; `Catalogue/CatalogueProviderTests.Without_an_active_catalogue_provider_every_discover_operation_answers_409_and_the_views_drop_their_entries`; the old tab itself not checked (by hand) |
| Old Discover URLs (`/discover?category=&list=&kind=`, bookmarks, the old WebUI) | keep working: the API maps the legacy triple to provider `tmdb`, the new WebUI maps old links through the triple of `listDiscoverLists` | `Metadata/DiscoverTests` (existing, unchanged), `Catalogue/CatalogueProviderTests.Discover_lists_name_every_active_provider_with_labels_places_conditions_and_the_tmdb_legacy_triple`, `web/src/discover/discover.test.tsx` (legacy links) |
| Server views of a catalogue registered before the rollout | built-in documents unchanged in all four catalogues except `discover.json` (anime rows) and the `requestable` field of the catalogue title fixtures | `Views/Golden/GoldenViewTests` (catalogue fixtures recorded before wave 2, changed only on purpose) |

Items per acceptance criterion of the work package:

- [ ] Contract 1.4.0 and layering: `Addons.Abstractions.Tests/BaselineTests`, `Providers/ProviderContractTests`, `ArchitectureTests/Layering` (`Metadata` -> abstractions), `GuardSelfTests` green on the plan branch
- [ ] Built-ins on the contract, documents unchanged except the deliberate changes above: `Views/Golden/GoldenViewTests` and every existing suite green on both providers on the plan branch; the changed expectations listed in D169
- [ ] Loader refusals: `Addons/ProviderLoaderTests` green on both providers on the plan branch
- [ ] Books fixture (`bookdb`): `Addons/MetadataProviderTests.A_book_series_takes_title_summary_id_poster_writer_photo_collection_and_volume_numbering`, `Fix_match_and_unmatched_use_the_providers_of_the_library`, `Catalogue/CatalogueProviderTests` (lists, titles, details, wish, person titles, Stoebern tab, provider groups) green on both providers on the plan branch
- [ ] Full fixture (`fullmeta`): `Addons/MetadataProviderTests` (fill order with `nfo`, `tmdb`, `fullmeta` and with `fullmeta` first, throwing, outage, late provider (mode `slow` past the 10 s limit on a fake clock: other fields kept, refresh succeeds, one `addon.handler_failed`), no call inside the transaction) green on both providers on the plan branch
- [ ] 9.2 rows: `Addons/MetadataProviderTests.Without_an_active_provider_fix_match_answers_409_and_the_refresh_counts_no_provider`, `Addons/MetadataProviderTests.With_the_books_addon_disabled_a_books_refresh_counts_no_provider_and_keeps_the_items`, `Catalogue/CatalogueProviderTests.Without_an_active_catalogue_provider_every_discover_operation_answers_409_and_the_views_drop_their_entries`, `Catalogue/CatalogueProviderTests.With_the_tmdb_key_a_bookdb_title_has_no_request_and_answers_404_once_its_addon_is_disabled`, `Catalogue/CatalogueProviderTests.A_title_of_an_addon_catalogue_has_details_a_wish_person_titles_and_similar_titles_but_no_request`, `Requests/RequestFlowTests.Without_a_catalogue_provider_approve_and_retry_go_on_from_the_stored_request_and_requests_stay_listed`, `Notifications/EpisodeAirCheckTests.Without_a_catalogue_provider_the_check_only_moves_its_date` green on both providers on the plan branch
- [ ] Library settings: `Libraries/MetadataProviderSettingsTests`, `Core.Tests/Items/Kinds/MetadataProviderRegistryTests`, `Core.Tests/EpisodeOrderingRulesTests` green on the plan branch
- [ ] Provider image route: `Images/ProviderImageRouteTests`, `Addons/MetadataProviderTests.Two_providers_with_the_same_photo_key_store_two_photo_files`, `Metadata.Tests/ProviderImageKeysTests` green on both providers on the plan branch
- [ ] Air check: `Notifications/EpisodeAirCheckTests.A_watched_bookdb_wish_notifies_once_with_the_provider_in_the_dedupe_key_and_the_catalogue_id` and the existing tmdb cases green on both providers on the plan branch
- [ ] OpenAPI: `docs/api/openapi.json` exported, `npm run api:check`, `openapi:breaking` with no change
- [ ] WebUI: `web/tests/provider-literals.test.ts` (with negative control), `web/src/metadata/providers.test.ts`, `web/src/discover/discover.test.tsx`, E2E `admin.spec.ts`, `discover-detail.spec.ts`, `a11y.spec.ts`, `sidebar.spec.ts`, `social.spec.ts`, `library-tabs.spec.ts`, `browse.spec.ts` green in quick verify and a local E2E run
- [ ] The whole chain (`test:server:pg18`, `test:web`, `e2e`, `openapi:breaking`) green in the origin/main pipeline after the push
- [ ] By hand on the first `:edge` with a TMDB key: Discover, the Stoebern tabs of movie, show and anime libraries, title details, person titles and similar titles look as before; the library dialog shows the provider list (NFO, TMDB) with its order and the episode orderings of a shows library; fix-match lists TMDB candidates with posters; a refresh keeps titles, posters and people
- [ ] By hand on a test instance without a TMDB key: the sidebar has no Discover entry, the Stoebern tab is absent and its URL redirects to Start, an item's similar titles and trailers are absent, the person page shows no titles and no bio, stored wishes and requests are still listed; a shows library keeps `tmdb.aired`
- [ ] By hand with test addons (only on a test instance where an addon package can be placed below `/config/addons`, not on the production `:edge`): a movies library with the list `nfo`, `tmdb`, `fullmeta` keeps the NFO and TMDB values and takes only fields both left empty from `fullmeta`; reordering the list in the library dialog to put `fullmeta` first refreshes the library and takes its title; fix-match with two searching providers offers the provider choice and the candidates of each; disabling the addon and restarting drops its provider from the dialog list, the stored list keeps the id until the list is changed

## 35. M8 wave 2: request backends and media managers on the addon contract (plan `m8-ext-requests-managers`, D170)

Goes live with `:edge`: addon contract 1.5.0 (request backends, media managers, `IAddonServices`, service events); the
built-in Sonarr/Radarr code runs as request backend and media manager `snugshelf.arr` through the same adapters as addon
services; new route `POST /api/v1/hooks/addon/{serviceId}` (`addonServiceWebhook`); `GET /addons` lists
`requestBackends` and `mediaManagers`; new codes `media_request.advanced_unsupported`,
`cleanup.rule.manager_unavailable` (now also a start step and an `arm` refusal), `service.webhook_unauthorized`,
`service.webhook_payload_too_large`. Migration `ManagerEntryKeys` (both providers): `ExternalService.Points`, the
`FilesDeleted` keys `fileKey`/`serviceId`/`entryKey` as strings, `MediaRequest.FailureCode` 200 characters; after going
live only reversible by a restore. **Behaviour changes:** without any *arr service with a target (and no addon backend)
`createRequest` answers 409 `feature.unavailable` instead of `media_request.no_target`, and Discover titles carry
`requestable: false` (golden views `discover_movie_tmdb_329865`, `discover_show_tmdb_70523`, `discover_show_tmdb_95396`
recorded without a service); approve and retry of a request whose service is not active answer 409
`feature.unavailable`; holdings come in ordinal entry key order; a `FilesDeleted` element from before D145 with a
service but without an entry fails the entry-removal step with `cleanup.arr_mismatch`.

Tick state: "plan branch" = the per-class runs of the plan's IntegrationTests on both providers and
`VERIFY_LEVEL=quick node .claude/verify.js` on the plan tree. Items that need the full `Snugshelf.IntegrationTests`
run, the origin/main pipeline or `:edge` stay open until then.

Mixed states (image x database):

| Image | Database | Result | Evidence |
|---|---|---|---|
| new | data of the old image | the start applies `ManagerEntryKeys`: every service gets both points, `FilesDeleted` keys are renamed (element order kept), an element without `instanceId` stays without `serviceId`; *arr services, targets, holdings, requests and open unmonitors work on | `Migrations/ManagerEntryKeysMigrationTests` (both providers), the existing `Arr`, `Cleanup/ArrDelete` and `Requests` suites |
| new | an `Executing` candidate from before D145 with an *arr service but no entry key | delete and unmonitor finish, the entry-removal step fails with `cleanup.arr_mismatch`; the admin finishes it in Sonarr/Radarr | `Cleanup/ArrDelete/DeleteViaManagerAvailabilityTests.A_file_recorded_without_its_entry_key_fails_the_entry_removal_as_a_mismatch_whatever_the_settings` |
| old (rollback by restoring the pre-migration backup) | data the new image wrote | only through the backup: `Down` refuses keys, services or failure codes the old columns cannot hold | `Migrations/ManagerEntryKeysMigrationTests` (refusals); the rollback itself not checked (by hand) |

Mixed states (clients and *arr x new image):

| Client | Result | Evidence |
|---|---|---|
| An open WebUI tab of the old image, or an app generated from the old `openapi.json` | unchanged answers apart from the new route and the deliberate 409 `feature.unavailable` without a request backend (clients treat it as "feature off") | `openapi:breaking` against `85d78259` with no finding, `npm run api:check`, `web/tests/backend-contract.test.ts` |
| Sonarr/Radarr with the webhook set up before the rollout | `POST /hooks/arr/{instanceId}` unchanged (secret, triggers, partial scan, sync triggers) | `Arr/ArrTests` webhook cases, `Integrations.Tests/ManagerScanDebouncerTests` |

Items per acceptance criterion of the work package:

- [ ] Contract 1.5.0: `Addons.Abstractions.Tests/BaselineTests`, `Services/ServiceContractTests`, `Core.Tests/Integrations/Registries/ServicePointRegistryTests` green on the plan branch
- [ ] Loader: `Addons/ServiceLoaderTests`, `Addons/ServiceRegistryTests` green on both providers on the plan branch
- [ ] `IAddonServices`: `Addons/AddonServicesTests` (own rows only, points, secret, participants, default targets, delete refused with pending actions) green on both providers on the plan branch
- [ ] Webhook route: `Addons/AddonWebhookTests`, `Addons/MediaManagerTests.The_vault_webhook_hands_the_body_to_the_addon_and_queues_one_debounced_partial_scan`, `Addons/MediaManagerTests.Webhook_refusals_of_the_vault_answer_their_codes_and_a_throwing_handler_answers_204_with_one_notice` green on both providers on the plan branch
- [ ] No core consumer uses an *arr type: `ArchitectureTests/ManagerLiterals` (`ManagerMentions` since D180) (with negative control), `ArchitectureTests/Layering` green on the plan branch
- [ ] Migration: `Migrations/ManagerEntryKeysMigrationTests` green on both providers on the plan branch
- [ ] *arr through the contract: `IntegrationTests` `Arr`, `Cleanup` (with `ArrDelete`), `Requests`, `Metadata/DiscoverTests`, `Scanning`, `Views/Routes/Browse/DiscoverViewTests`, `Integrations.Tests`, `Cleanup.Tests` green on both providers on the plan branch; the changed expectations listed in D170
- [ ] Fixture backend `bookshop`: `Addons/RequestBackendTests` green on both providers on the plan branch
- [ ] Fixture manager `vault`: `Addons/MediaManagerTests` (delete with keys and pending action, `managerMonitored`, date added) green on both providers on the plan branch
- [ ] Failing addon services: `Addons/ServiceUnavailableTests.Throwing_slow_and_invalid_bookshop_answers_fail_the_send_and_keep_the_holdings_with_one_notice_for_the_addon`, `Throwing_slow_and_invalid_vault_answers_leave_ownership_unknown_and_fail_the_step_without_deleting` green on both providers on the plan branch
- [ ] 9.2 rows: `Addons/ServiceUnavailableTests.With_the_full_fixture_disabled_requests_refuse_and_its_requests_and_holdings_stay_as_they_were`, `With_the_full_fixture_disabled_its_vault_row_holds_deletion_rules_back_until_the_admin_arms_them_again`, `Cleanup/ManagerUnavailableStepTests`, `Cleanup/ArrDelete/DeleteViaManagerAvailabilityTests`, `Requests/RequestFlowTests.Failures_no_target_unreachable_with_retry_and_a_deleted_instance`, `Catalogue/CatalogueProviderTests` green on both providers on the plan branch
- [ ] API: `docs/api/openapi.json` exported, `npm run api:check`, `openapi:breaking` against `85d78259` with no finding, `web/tests/backend-contract.test.ts` green
- [ ] The whole chain (`test:server:pg18`, `test:web`, `e2e`, `openapi:breaking`) green in the origin/main pipeline after the push
- [ ] By hand on the first `:edge` with this migration: the start applies `ManagerEntryKeys`; existing Sonarr and Radarr instances, targets and the webhook setup look as before in the integrations area
- [ ] By hand on `:edge`: a movie request sent to Radarr and a series request (two seasons) sent to Sonarr create the entries with the target's profile, folder and tags; the download progress shows on the title; once the files are imported and scanned the requests turn `Available`
- [ ] By hand on `:edge`: a title added in Radarr by another tool shows "requested" on Discover within about a minute (webhook and holdings sync)
- [ ] By hand on `:edge`: an armed `DeleteViaArr` rule (scope movie, and scope season on a series) deletes the files through Radarr/Sonarr, unmonitors the movie or season and, with "remove entry after delete" on, removes the movie entry with an import exclusion; nothing is deleted directly
- [ ] By hand on a test instance without any Sonarr/Radarr service: Discover titles offer no request, `createRequest` answers 409 `feature.unavailable`, a `DeleteViaArr` rule cannot be armed (no covering service), scans and playback work as before

## 36. M8 wave 2: import and feed sources on the addon contract (plan `m8-ext-import-feeds`, D171)

Goes live with `:edge`: addon contract 1.6.0 (import sources with watchlists, account profiles and self-import, feed
sources, user-scoped addon secrets); the built-in Plex source runs as import source `snugshelf.plex` (type `plex`)
through the same adapter as addon sources, and every import consumer (source service, run, self-import, history sync,
schedule) reaches it only through the registry; `GET /addons` lists `importSources` and `feedSources`; new operations
`listImportSourceTypes` (`GET /import/source-types`, admin), `listFeedFollows`, `followFeed`, `unfollowFeed`,
`listFeedEntries`, `setFeedEntryState`, `getFeedEntryPlayTarget`; response field `ImportSourceView.typeAvailable`; new
codes `import.source_type_unavailable`, `import.source_failed`, `feed.input_invalid`, `feed.not_found`,
`feed.source_failed`; core notification kind `feed-entry` (a new switch in the notification settings); job `feed-fetch`
with the timer `Feeds:FetchInterval` (default 1 h) and the housekeeping step `feed-retention`; export part `feeds`; core
feed view and route `feed-entry/{entryId}`. Migration `WidenImportSourceType` (both providers): `ImportSource.Type` 32
-> 200 characters, data unchanged; after going live only reversible by a restore. **Behaviour changes:** the
watchlist step and the self-import watchlist match local titles only through the identity keys of the registered
metadata providers, so a library without identity keys (for example nfo-only) matches nothing locally and those
entries become wishes; the wish's catalogue id is the first external id of a registered catalogue provider; the
self-import start answers 409 `import.source_type_unavailable` for a registered but unavailable type. Plex codes
(`plex.*`) and stored values stay.

Tick state: "plan branch" = the per-class runs of the plan's IntegrationTests on both providers and
`VERIFY_LEVEL=quick node .claude/verify.js` on the plan tree. Items that need the full `Snugshelf.IntegrationTests`
run, the origin/main pipeline or `:edge` stay open until then.

Mixed states (image x database):

| Image | Database | Result | Evidence |
|---|---|---|---|
| new | data of the old image | the start applies `WidenImportSourceType` (column widened, rows unchanged); Plex sources, mappings, records, schedules and self-import keep working with type `plex` | `Migrations/ImportSourceTypeMigrationTests` (both providers), the existing `Import` and `Import/Plex` suites; a real Plex run by hand (below) |
| new | a source of an addon type while that addon is disabled or removed at this start | listed with `typeAvailable: false`, source calls answer 409 `import.source_type_unavailable`, a queued run fails with that code, the schedule skips it, records and events stay | `Import/SourceTypeUnavailableTests`, `Import/SelfImportAddonTypeTests.With_its_addon_disabled_a_start_answers_409_and_a_queued_job_fails_unavailable`, `Addons/ImportFeedUnavailableTests` |
| old (rollback by restoring the pre-migration backup) | data the new image wrote | only through the backup: `Down` refuses while a type is longer than 32 characters; feed rows and user secrets of the new image are not read by the old one | `Migrations/ImportSourceTypeMigrationTests` (refusal); the rollback itself not checked (by hand) |

Mixed states (clients x new image):

| Client | Result | Evidence |
|---|---|---|
| An open WebUI tab of the old image, or an app generated from the old `openapi.json` | unchanged answers apart from the additions (new operations, the optional `typeAvailable`, a 409 on `startSelfImport`); the old WebUI shows a `feed-entry` notification with its generic line and no switch for it | breaking report against `10f73ae3` with additions only, `npm run api:check`, `web/tests/backend-contract.test.ts` |
| A native client rendering server views | a feed library answers the core feed view, entries open `feed-entry/{entryId}` with a Play `engine` action; a client without the engine gets the hand-off or no action per VIEWS.md 6.4; following needs the API (no view form in 1.6.0) | `Views/FeedViewTests` |

Items per acceptance criterion of the work package:

- [ ] Contract 1.6.0: `Addons.Abstractions.Tests/BaselineTests`, `Imports/ImportContractTests`, `Feeds/FeedContractTests` green on the plan branch
- [ ] Loader: `Addons/ImportFeedLoaderTests` green on both providers on the plan branch
- [ ] Registries and guarded calls: `Addons/ImportRegistryTests`, `Addons/FeedRegistryTests`, `Core.Tests/Import/Registry/ImportSourceRegistryTests`, `Core.Tests/Feeds/FeedSourceRegistryTests`, `Import.Tests/Registries/ImportSourceMappingTests`, `ContractImportSourceAdapterTests` green on the plan branch
- [ ] Migration: `Migrations/ImportSourceTypeMigrationTests` green on both providers on the plan branch
- [ ] User secrets: `Addons/UserSecretTests` green on both providers on the plan branch
- [ ] `fullimport` end to end: `Addons/ImportSourceTests`, `Import/SelfImportAddonTypeTests` green on both providers on the plan branch
- [ ] Plex unchanged in behaviour: `IntegrationTests` `Import` (with `Import/Plex`), `Import.Tests` green on both providers on the plan branch; the changed expectations listed in D171
- [ ] Import 9.2 row: `Import/SourceTypeUnavailableTests`, `Addons/ImportFeedUnavailableTests` (import cases) green on both providers on the plan branch
- [ ] `fullfeed` end to end: `Addons/FeedSourceTests`, `Feeds/FeedFollowTests`, `Feeds/FeedFetchTests` green on both providers on the plan branch
- [ ] `Feeds:FetchInterval`: `Server.Tests/FeedSettingsValidationTests`, `Feeds/FeedFetchTests.The_timer_enqueues_one_run_a_minute_after_the_start_and_then_one_per_configured_interval`, `The_timer_run_needs_a_follow_and_never_queues_beside_another_timer_run_while_a_targeted_run_does_not_hold_it` green on the plan branch
- [ ] Feed retention, export, user deletion: `Feeds/FeedFetchTests` retention cases, `Feeds/FeedUserDataTests` green on both providers on the plan branch
- [ ] Feed 9.2 row: `Addons/ImportFeedUnavailableTests` (feed cases) green on both providers on the plan branch
- [ ] Core feed view: `Views/FeedViewTests` (golden files in all four catalogues) green on both providers on the plan branch
- [ ] Literal rules: `ArchitectureTests/ImportLiterals` (with negative control; `PlexMentions` since D181), `ArchitectureTests/ManagerLiterals` (`ManagerMentions` since D180), `ArchitectureTests/Layering` green on the plan branch
- [ ] API and texts: `docs/api/openapi.json` exported, `npm run api:check`, breaking report against `10f73ae3` with additions only, `web/src/i18n/i18n.test.ts`, `NotificationPrefsSection.test.tsx`, `Server.Tests/Localization/NotificationTextsTests` green
- [ ] The whole chain (`test:server:pg18`, `test:web`, `e2e`, `openapi:breaking`) green in the origin/main pipeline after the push
- [ ] By hand on the first `:edge` with this migration: the start applies `WidenImportSourceType`; the existing Plex source, its library mappings, account mappings and schedule look as before in the admin import area
- [ ] By hand on `:edge` against a real Plex server: test, account list, a DryRun and an executed run of the existing Plex source report the same matched, unmatched and imported counts as the last run before the rollout (a second run imports nothing new); the watchlist step reports its counts; an "Invite as new user" from an unmapped account carries name and picture
- [ ] By hand on `:edge`: the self-import at `/account/plex` (PIN sign-in at plex.tv, server list, import of watchlist, playlists and watched state from the configured server) works as before; a repeat updates the playlists instead of duplicating them
- [ ] By hand on `:edge`: with Plex reachable, an armed or DryRun deletion rule run triggers the history sync before it (`IHistorySync`), and a play made in Plex shortly before shows up in Snugshelf; with the Plex server stopped the sync reports `Unreachable` and the rule run treats the items as unknown
- [ ] By hand on `:edge`: a library without identity keys (an nfo-only list) gets watchlist entries as wishes instead of local marks (the behaviour change); a movie library with `tmdb` keeps marking local titles
- [ ] By hand on a test instance without any addon: the admin import page, its type list (`plex` only) and `GET /import/source-types` (`plex`) work; no feed library exists, `GET /libraries/{id}/feeds` on a movie library answers 409 `feature.unavailable` on `followFeed`; the notification settings show the `feed-entry` switch; the job `feed-fetch` does not run without follows
- [ ] By hand on a test instance with `Fixtures.Full` and `Fixtures.Library` in `/config/addons`: a source of type `org.example.full:fullimport` can be created, tested and run (the WebUI shows its raw type); a `casts` library follows `feed:<name>` through the API, the `feed-fetch` job fills its entries, the server views of a native client (or `GET /api/v1/views?route=library/<id>` with a registered catalogue) show follows and entries, the entry page plays through `audio-player`, and a `feed-entry` notification arrives; after disabling `Fixtures.Full` and a restart the import source shows `typeAvailable: false`, the play target answers 409 and the entries stay readable

## 37. Feed retention never removes a committed follow (plan `2026-12-22-feed-follow-race`, D172)

Goes live with `:edge`: migration `FeedFollowSourceNoAction` (both providers) turns the foreign key
`FeedFollow.FeedSourceId -> FeedSource` from CASCADE into NO ACTION, rows unchanged; `Down` restores CASCADE, so the
migration is reversible without a restore. The housekeeping step `feed-retention` deletes unfollowed sources behind a
savepoint and retries the batch once on a foreign key violation; a second violation skips the step for the night
(counter `feed-retention-skipped`, job `Succeeded`). No API, view or text change.

Mixed states (image x database):

| Image | Database | Result | Evidence |
|---|---|---|---|
| new | data of the old image | the start applies `FeedFollowSourceNoAction`; follows, sources and entries unchanged; a followed source can no longer be deleted | `Migrations/FeedFollowSourceNoActionMigrationTests` (both providers) |
| old (image downgrade without restore) | migrated by the new image | the foreign key stays NO ACTION; the old step without retry fails on the race (`Failed` housekeeping job) instead of losing the follow; every other path is unchanged | by reasoning from the schema: the old step's statement is the same `DELETE`, refused by the same constraint (`FeedFetchTests` race tests on the new step) |
| old (after `db downgrade` to the previous migration) | `Down` applied | CASCADE again, the old behaviour including the race | `Migrations/FeedFollowSourceNoActionMigrationTests` (`Down`) |

Items per acceptance criterion of the work package:

- [x] Race: `Feeds/FeedFetchTests.A_follow_committed_while_the_retention_delete_waits_on_it_keeps_its_source_and_entries` (Postgres) red on `923ebfe4` (local run during the plan, 2026-12-22), green after the fix in `test:server:pg18` of the origin/main pipeline of 848892db (2026-12-22; the pipeline of the fix 8c7dff6c reused this green backend record)
- [x] Existing race: `Feeds/FeedFetchTests.A_follow_committed_right_before_the_retention_delete_keeps_its_source_and_entries` green on both providers, unchanged in `test:server:pg18` of the origin/main pipeline of 848892db (2026-12-22; the pipeline of the fix 8c7dff6c reused this green backend record)
- [x] Second violation: `Feeds/FeedFetchTests.A_second_follow_committed_while_the_retried_delete_waits_on_it_skips_the_step_and_rolls_everything_back` (Postgres) green in `test:server:pg18` of the origin/main pipeline of 848892db (2026-12-22; the pipeline of the fix 8c7dff6c reused this green backend record)
- [x] Table rule: `Feeds/FeedTablesTests.Deleting_a_source_with_a_follow_is_refused_and_one_without_follows_takes_its_entries` green on both providers in `test:server:pg18` of the origin/main pipeline of 848892db (2026-12-22; the pipeline of the fix 8c7dff6c reused this green backend record)
- [x] Migration: `Migrations/FeedFollowSourceNoActionMigrationTests` green on both providers in `test:server:pg18` of the origin/main pipeline of 848892db (2026-12-22; the pipeline of the fix 8c7dff6c reused this green backend record)
- [x] Classification: `Data.Postgres.Tests/PostgresConstraintErrorTests`, `Data.Sqlite.Tests/SqliteConstraintErrorTests` green in `test:server:pg18` of the origin/main pipeline of 848892db (2026-12-22; the pipeline of the fix 8c7dff6c reused this green backend record)
- [x] Feed suites unchanged: `Feeds/*`, `Addons/FeedSourceTests`, `Addons/FeedRegistryTests`, `Views/FeedViewTests` and the `Migrations` namespace green on both providers in `test:server:pg18` of the origin/main pipeline of 848892db (2026-12-22; the pipeline of the fix 8c7dff6c reused this green backend record)
- [x] `test:server:pg18` and the migrations check green in the origin/main pipeline after the push: both green in the pipeline of 848892db (2026-12-22), whose only red job was a flaky `test:web` focus assertion; the whole chain including `e2e`, `publish:edge` and `deploy:trigger` green in the pipeline of the fix 8c7dff6c (2026-12-22)

No manual check beyond the automated tests: the race needs two transactions interleaved at a lock, which only the tests can arrange.

## 38. Addon installation and updates (plan `2026-12-23-m8-addon-install`, D174)

Goes live with `:edge`: addon installation from `/config/addons/packages/`, a package URL or an admin-added repository
(inspect, then commit with the admin password), Ed25519 publisher signatures against trusted keys, the content digest
checked at every load, pending versions with rollback, the daily update check, remove and "Delete data", `/config/addons`
in backup and restore, and the WebUI page `/admin/addons` (nav admin 72). Migration `AddonInstallation` (both
providers): tables `AddonRepository` and `AddonPublisherKey`, new `AddonState` columns, `Status` widened from 10 to 32
characters, existing rows `UnsignedConfirmed = true`; after going live only reversible by a restore (the Postgres
`Down` fails while a row is `awaiting-confirmation`). New operations under `/api/v1/addons` (`inspectAddonPackage`,
`installAddon`, `inspectAddonUpdate`, `confirmAddon`, `removeAddon`, `undoAddonRemoval`, `deleteAddonData`,
`checkAddonUpdates`, repositories and keys), new fields of `listAddons`, problem codes `addon.*` with de/en texts,
notices `addon.update_available`, `addon.update_failed`, `addon.awaiting_confirmation`, `addon.package_refused`,
`addon.repository_unreachable`, job kinds `addon-update-check` (timer 05:00 while a repository exists) and
`addon-delete-data`, lock `addon-install:{addonId}` (rank 15), setting `Addons:MaxPackageMiB` (1 to 2048), new
dependency `BouncyCastle.Cryptography`. **Behaviour changes:** the signature check at load is real, so a file changed
in an addon folder refuses that addon; the install commit refuses with 409 `server.busy` while a backup runs; backups
grow by the installed addon folders.

Tick state: "plan branch" = the per-folder runs of the plan's IntegrationTests on both providers and
`VERIFY_LEVEL=quick node .claude/verify.js` on the plan tree. Items that need the full `Snugshelf.IntegrationTests`
run, the origin/main pipeline or `:edge` stay open until then.

Mixed states (image x database and archive):

| Image | Database or archive | Result | Evidence |
|---|---|---|---|
| new | data of the old image (addon rows from the D161 loader) | the start applies `AddonInstallation`; existing rows read `UnsignedConfirmed = true` and keep loading, their content digest is computed and stored at the first load | `Migrations/AddonInstallationMigrationTests.Up_confirms_existing_rows_and_new_rows_keep_their_values` (both providers), `Addons/Loading/SignatureCheckTests.A_row_without_a_digest_gets_the_folder_digest_and_its_contributes_stored` |
| new | an archive written by the old image (no `addons` flag) | `db restore` keeps the current `/config/addons` | `Backup/AddonBackupTests.An_archive_without_the_flag_keeps_the_current_folder` |
| new | the backup before the migration (start step 7) | holds no `addons/` entry, so the old image can restore it | `Backup/AddonBackupTests.The_backup_before_the_addon_installation_migration_has_no_addons` |
| old (rollback) | migrated by the new image | refused by D50 (newer schema); the way back is the pre-migration backup | by reasoning (D50 rule, `StartupTests` schema checks); the rollback itself by hand (below) |
| new | an archive of a state with addons, restored | the addon set of that time comes back, the current `packages/` stays, a row without its folder is `missing` | `Backup/AddonBackupTests.Backup_holds_the_version_folders_and_restore_swaps_them_keeping_the_current_packages`, `A_restored_row_without_its_folder_loads_as_missing` |

Mixed states (clients x new image):

| Client | Result | Evidence |
|---|---|---|
| An open WebUI tab of the old image, or an app generated from the old `openapi.json` | additions only (new operations and fields, new status values `installed` and `awaitingConfirmation` in `listAddons`); the old WebUI has no addon page | `npm run api:check`, `openapi:breaking` in the pipeline, `web/tests/backend-contract.test.ts` |

Items per acceptance criterion of the work package:

- [x] Migration: `Migrations/AddonInstallationMigrationTests` (all four cases) green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24); `tools/check-migrations.sh` green in `migrations:check` of the same pipeline
- [x] Inspection refusals with code, reason key and no folder left: `Addons/Install/InspectRefusalTests.An_inspection_refuses_with_its_code_and_reason_and_leaves_no_folder`, `Server.Tests/Addons/Packages/AddonPackageReaderTests`, `Addons/Api/AddonInstallApiTests.Inspect_refuses_a_bad_body_a_blocked_or_unreachable_url_a_wrong_hash_a_damaged_file_and_an_older_version`, `Inspect_answers_413_for_a_package_above_the_limit` green in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Digest and signature: `Server.Tests/Addons/Packages/AddonContentDigestTests` (golden digest), `AddonSignatureTests` (RFC 8032 key 1 fingerprint) green in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Inspect then commit: `Addons/Install/InstallCommitTests.A_signed_package_inspects_with_its_details_and_commits_a_new_installed_row`, `An_unsigned_package_commits_only_with_the_confirmation`, `A_package_signed_by_an_unknown_key_counts_as_unsigned_and_names_the_fingerprint`, `An_expired_token_answers_not_found_and_the_next_inspect_deletes_its_staging_folder`, `Addons/Api/AddonInstallApiTests.A_signed_url_package_is_inspected_without_installing_then_committed_with_the_password_and_audited`, `Install_refuses_without_token_or_password_a_wrong_password_an_unknown_token_and_unsigned_without_confirmation`, `Install_answers_429_after_too_many_wrong_passwords` green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Signed install loads, changed or added file refused, untrusted key waits: `Addons/Loading/SignatureCheckTests` (all cases) green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Interrupted install: `Addons/Install/InstallCommitTests.An_install_stopped_between_extraction_and_switch_leaves_no_version_folder`, `Addons/Startup/PreLoadTests.The_staging_folder_is_emptied_and_open_inspections_expire` green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Rollback: `Addons/Loading/PendingVersionTests` (all nine cases) green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Volume packages: `Addons/Startup/PreLoadTests` (signed, unsigned, unsigned newer, refused, long name), `Addons/Api/AddonListApiTests.An_unsigned_volume_package_waits_loads_after_confirm_and_restart_and_its_file_is_gone_then` green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Reinstall and repair: `Addons/Install/InstallCommitTests.A_row_without_its_folder_takes_any_version_as_reinstall_and_keeps_its_data`, `A_failed_row_accepts_the_same_version_as_a_repair_and_replaces_the_folder`, `Addons/Startup/PreLoadTests.A_removal_deletes_the_folder_keeps_the_data_and_the_same_package_installs_again` green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Downloads (SSRF): `Server.Tests/Addons/Downloads/AddonDownloaderTests`, `AddonAddressCheckTests` green in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Concurrency: `Addons/Install/InstallCommitTests.A_taken_addon_lock_answers_busy_and_the_token_stays_valid`, `A_held_backup_lock_answers_server_busy`, `Addons/Api/AddonInstallApiTests.Install_answers_409_while_the_addon_lock_or_the_backup_lock_is_held_and_404_after_the_inspection_expired`, `AddonLifecycleApiTests.Enabling_takes_the_addon_lock`, the lock cases of confirm, remove and delete data, `Data.Tests/JobLockKeysTests.The_addon_install_key_ranks_15_between_backup_and_scan` green in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Repositories and keys: `Addons/Repositories/RepositoryServiceTests`, `PublisherKeyServiceTests`, `RepositoryIndexTests`, `Addons/Api/RepositoryEndpointTests` green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Update check: `Addons/Repositories/UpdateCheckTests` (all cases incl. the timer), `Addons/Api/AddonInstallApiTests.Update_inspects_the_found_version_and_refuses_an_unknown_addon_and_an_addon_without_update`, `Update_refuses_a_package_with_another_id_or_version_than_the_found_entry`, `Update_check_answers_202_and_returns_the_queued_job_instead_of_a_second` green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Remove and delete data: `Addons/Api/AddonLifecycleApiTests` (remove, undo, delete data), `Addons/DataDeletion/AddonDataDeletionCheckTests`, `AddonDeleteDataJobTests` (exact rows, busy, held `cleanup-run`, executing candidate, rerun), `Requests/AddonDataDeletedTests` green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Backup and restore: `Backup/AddonBackupTests` (all cases), `Backup/BackupArchiveTests.Round_trip_with_addons_keeps_nested_paths_without_packages_and_dot_folders`, `Addons_are_left_out_without_the_manifest_flag`, `Entries_outside_dump_keys_avatars_and_addon_paths_are_rejected` green on both providers in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24)
- [x] Codes, texts, contract: `ArchitectureTests` (problem code inventory and texts), `ArchitectureTests/WebContractTests`, `Server.Tests/Localization/ServerTextCatalogueTests`, `npm run api:check`, `web/tests/backend-contract.test.ts` green: the .NET tests in `test:server:pg18` of the origin/main pipeline of 0e0229a0 (2026-12-24), `api:check` and the web tests in `test:web` of the same pipeline
- [x] WebUI: unit tests of `web/src/addons/**`, `web/e2e/addons.spec.ts` ("lists a loaded and a failed addon, removes one and undoes it") and `web/e2e/addons-install.spec.ts` (inspect and commit of a signed package, an unsigned one needing the checkbox, a hash mismatch refusal) green in `e2e` of the origin/main pipeline of 0e0229a0 (2026-12-24), in both projects `prefix-addons` and `lan-addons`
- [x] The whole chain (`test:server:pg18`, `test:web`, `e2e`, `openapi:breaking`, `license:check` with `BouncyCastle.Cryptography`) green in the origin/main pipeline after the push: every named job green in the origin/main pipeline of 0e0229a0 (2026-12-24), including `publish:edge` and `deploy:trigger`; its red jobs were `gitleaks` (the public RFC 8032 test key) and `openapi:breaking:main` (allow_failure, the new status values), both addressed by 2e3f43aa
- [x] By hand on the first `:edge` with this migration: the start applies `AddonInstallation`; `GET /api/v1/addons` answers with the new fields; `/admin/addons` lists no addon and offers install, repositories and keys (2026-12-24 on `0.1.0-edge.203` and `.205`: the page shows no addon, the install and update buttons, repositories and trusted keys; `GET /api/v1/addons` returned `restartAllowed`, `restartPending` and an empty `addons`, the served spec carries every new item field; the migration is evidenced indirectly, the server starts and the repository and key endpoints on the new tables answer 200)
- [ ] By hand on `:edge`: install a signed package from a URL (with its SHA-256) after trusting its key: the inspection shows publisher, license, source, "signed by <key name>" and contributions, the commit needs the password, the addon is `installed` and loads after the restart with `trust: signed`; an unsigned package needs the checkbox
- [ ] By hand on `:edge`: put a package into `/config/addons/packages/` and restart: a signed one is installed and its file gone; an unsigned one shows "waits for confirmation", loads only after "confirm" and a restart; a damaged file stays with the notice `addon.package_refused`
- [ ] By hand on `:edge`: a backup with an installed addon holds `addons/<id>/<version>/`; restoring an older archive into a test instance brings back the addon set of its time and keeps `packages/`; an addon removed since then is `missing` and installs again with its data
- [ ] By hand (rollback, test instance): restoring the backup taken before `AddonInstallation` with the previous image works and its addon rows load as before

## 39. First-party addon packaging (plan `2026-12-25-m8-first-party-packaging`, D175)

Goes live with `:edge`: the image carries `/app/addons/first-party/` with `first-party-key.pub` (the production key
of the pipeline) and no package yet; the start reads the bundle after the configuration preflight (a broken bundle =
exit code 78 before migrations), the pre-load step installs bundled `snugshelf.*` packages (none yet), the backup leaves
`/config/addons/snugshelf.*/` out, the server CLI gets `addons keygen`, `public-key`, `pack` and `fingerprint`, and
`listAddons` gets the required field `firstParty` (additive). New problem code `addon.first_party` (409, de/en),
notice `addon.first_party_invalid`, WebUI marker "Built-in" / "Eingebaut". No migration. `build:image` on `main` and
tags fails without the protected CI variable `SNUGSHELF_ADDON_SIGNING_KEY` or with a fingerprint other than the pinned
`SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT`.

| Client | Result | Evidence |
|---|---|---|
| An open WebUI tab of the old image, or an app generated from the old `openapi.json` | additions only (`firstParty` in `listAddons`, the 409 `addon.first_party` on endpoints of `snugshelf.*` rows, of which none exist yet); old clients ignore the field | `openapi:breaking` without an allowlist entry |
| A `/config` of the previous image | no first-party rows exist and the bundle has no package, so the start changes no row and raises no notice | checked on `0.1.0-edge.208` with the existing `/config` (2026-12-27): `/admin/addons` lists no addon, no repository and no key, `/admin/notices` has no open notice |
| A backup of the previous image restored by this image | unchanged (no `snugshelf.*` folders existed) | `Backup/AddonBackupTests` |

Items per acceptance criterion of the work package:

- [x] CLI and signing: `Server.Tests/Addons/Packages/AddonPackageSignerTests`, `AddonsCommandTests` and the D174 golden digest and signature tests green in `test:server:pg18` of the origin/main pipeline after the merge: green in the origin/main pipeline of 14c027a9 (2026-12-27)
- [x] Bundle reading and exit code 78: `Server.Tests/Addons/FirstParty/FirstPartyBundleTests`, `FirstPartyBundleStartupTests` green in the origin/main pipeline: green in `test:server:pg18` of the origin/main pipeline of 14c027a9 (2026-12-27)
- [x] Install, versions, repair and key change, failure, separation: `IntegrationTests/Addons/Install/FirstPartyInstallTests`, `IntegrationTests/Addons/FirstParty/FirstPartyVersionTests`, `FirstPartyRepairTests`, `FirstPartyFailureTests`, `FirstPartySeparationTests` green on both providers in the origin/main pipeline: green in `test:server:pg18` of the origin/main pipeline of 14c027a9 (2026-12-27)
- [x] API and delete data: `Addons/Api/FirstPartyApiTests`, `Addons/DataDeletion/FirstPartyDataDeletionTests` green on both providers (the unremovable-folder case runs only outside root containers, so locally): green in `test:server:pg18` of the origin/main pipeline of 14c027a9 (2026-12-27); the unremovable-folder case, skipped there, green locally on both providers on 14c027a9 (2026-12-27)
- [x] Backup: `Backup/AddonBackupTests` (first-party folder left out) green on both providers in `test:server:pg18` of the origin/main pipeline of 14c027a9 (2026-12-27)
- [x] WebUI: unit tests of `web/src/addons/**` and `web/e2e/addons.spec.ts` (first-party stub case) green in `test:web` and `e2e` of the origin/main pipeline of 14c027a9 (2026-12-27); `e2e` green on the retry, its first run was red with one unrelated Live TV test (ROADMAP Backlog)
- [x] Build and CI: `tools/verify/first-party-pack.test.mjs`, `ci-rules.test.mjs`, `dockerfile-cache.test.mjs` green in `license:check`, with its measured duration recorded here; `build:image` on `main` passes the fingerprint check: green in the origin/main pipeline of 14c027a9 (2026-12-27); `license:check` took 184 s, 130 s of it `first-party-pack.test.mjs`; `build:image` signed with the CI key and passed the check against the pinned fingerprint
- [x] By hand on the first `:edge` with this change: `/app/addons/first-party/` holds only `first-party-key.pub`, `snugshelf addons fingerprint /app/addons/first-party/first-party-key.pub` prints the pinned fingerprint; the start logs the empty bundle, `/admin/addons` shows no new addon and no new notice (2026-12-27 on `0.1.0-edge.208`, the image of 14c027a9: folder and fingerprint checked in the published amd64 image; the running server reports that version and shows no addon and no open notice; the log line "First-party bundle: 0 packages, 0 skipped" with the pinned fingerprint is evidenced by the `smoke:image` starts of the same image on amd64 and arm64, the log of the running server was not read)

## 40. First-party addon `snugshelf.video` (plan `2026-12-27-m8-video-addon`, D176)

Goes live with `:edge`: the image carries `snugshelf.video.snugaddon`, and the first start installs and loads it. The library
types movies, shows and clips, their item views, settings checks, texts and the theme source `tvthemes` come from the
addon; the built-in types of the previous image are gone, YouTube stays built in. No migration, no new problem code. API:
`addonId` of the three types is `snugshelf.video` instead of `null`, their item and library views are also stale on
`addons-changed`, `listItems` and `getItemFacets` get the optional parameter `topLevel`.

| Who meets whom | Result | Evidence |
|---|---|---|
| New image, `/config` of the previous image | the row `snugshelf.video` is created (audit `AddonInstalled`) and the addon loads in the same start; libraries, items, states, rules and channels are unchanged, no rule goes to DryRun | `VideoUpgradeTests.The_upgrade_installs_and_loads_the_addon_and_changes_no_other_row`; the real previous image by hand (below) |
| New image, second start | no audit row, no write to the addon row | `VideoUpgradeTests.A_second_start_with_the_same_version_writes_nothing` |
| New image, the package fails on a fresh row | no earlier version to return to: the server starts, video libraries are hidden from non-admins, armed rules on them go to DryRun and stay there, notice `addon.*` | `smoke:image` stops such an image before `publish:edge`; behaviour: `Addons/VideoUnavailable` tests |
| Next image, the package fails as an update | rollback to the installed version, notice `addon.update_failed` | section 39 (`FirstPartyFailureTests`) |
| Rollback to the previous image (empty bundle) | the row becomes `missing`, the image uses its built-in types; theme rows go back to the old name at the next refresh | row state: `VideoUpgradeTests.An_image_without_the_addon_marks_the_row_missing_and_the_next_one_with_it_reinstalls_it_and_shows_everything`; the whole image by hand (below) |
| Rollback between two images that both carry the addon | the lower version loads in the same start, the higher one again afterwards | `VideoUpgradeTests.A_lower_version_and_the_higher_one_again_load_in_the_same_start_and_change_no_other_row` |
| Forward again after a rollback | the `missing` row is reinstalled, everything is visible | same test as "Rollback to the previous image" |
| "Delete data" on the `missing` row, then forward | the row, the folder and the addon's theme rows are deleted (they return at the next refresh); the next image installs the addon as new. Refused with 409 `addon.data_in_use` while no type serves existing video libraries | `VideoUpgradeTests.Delete_data_of_the_missing_row_removes_row_and_folder_and_the_next_image_installs_the_addon_as_new`, `Delete_data_is_refused_while_no_type_serves_the_video_libraries_and_the_next_image_shows_everything`; with video libraries on the real previous image, which serves the types itself: by hand (below) |
| Self-built image, rebuilt with other content under a `dev` or `local` version | another version by the content suffix, so pending with rollback | `tools/verify/first-party-pack.test.mjs` "other content under the same dev version is another version" |
| Rollback to an image with D174 but without D175 | the row is not loaded, the built-in types work; never confirm the waiting row there | read in the code only, not run: residual risk |
| Rollback to an image before D174 | other database schema: needs the restore of the backup taken before that migration | D50, section 38 |
| Backup of the previous image restored by this image | the row is absent, the next start installs the addon | `VideoUpgradeTests.A_restored_backup_without_the_row_gets_the_addon_installed_at_the_next_start` |
| An open WebUI tab of the old image, or an app generated from the old `openapi.json` | same routes, codes and settings keys; `addonId` set where it was `null` | `openapi:breaking` without an allowlist entry, `e2e` |
| Third-party addon with a provider for `movie` or `show` | loads as before, also while `snugshelf.video` is disabled | `VideoMetadataAndThemesTests.An_addon_provider_for_movies_loads_with_the_video_addon_enabled_and_disabled` |

**Rollback procedure:** start the previous image on the same `/config`; no migration, so no restore. Then check the deletion
rules: a rule that went to DryRun while the library types were absent must be armed again by hand. Acknowledge an open
`livetv.fillers_unavailable`, it does not close by itself (DEPLOYMENT.md "Image rollback and first-party addons").

Items per acceptance criterion of the work package. The named tests ran green locally on the plan branch before the merge
(both providers where they use a database); an item is ticked when they are green in the origin/main pipeline of the merge:

- [x] Layering and contract: `ArchitectureTests` (`Layering`, `ItemKindNames`), `Addons.Abstractions.Tests/BaselineTests` (1.7.0), the `Full` fixture built for 1.6 loads
- [x] Addon: `Addons.Video.Tests` (types, parser table, settings checks, item views, texts, theme source)
- [x] Views: `Views/Golden/GoldenViewTests` (fixtures differ from the previous state only by `addons-changed` in `staleOn`), `Views/Sections/AddonItemSectionsTests`, `Server.Tests/Views/Engine/HostBuiltSectionTests`
- [x] A catalogue provider that does not answer: `Views/Sections/CatalogueBudgetTests`, `SharedProviderCallsTests`
- [x] Shelf for every type and `topLevel`: `Views/Library/AddonShelfViewTests`, `Views/Library/TwoKindsShelfTests`, `Items/TopLevelFilterTests`, `Addons/AddonViewTests`; `openapi:breaking` without an allowlist entry
- [x] Load order, problem codes, settings keys, kinds without a type: `Addons/Loading/FirstPartyRulesTests`
- [x] Theme rows: `Metadata/ThemeTests`, `Addons/ThemeSourceTests`
- [x] Upgrade, second start, rollback row state, restore: `Addons/VideoUpgrade/VideoUpgradeTests` (all cases of the matrix)
- [x] ADDONS.md 9.2 with the addon disabled: `Addons/VideoUnavailable` (`VideoLibrariesUnavailableTests`, `VideoRulesAndChannelsTests`, `VideoMetadataAndThemesTests`, `VideoRequestsAndImportTests`, `VideoSwitchTests`)
- [x] Build, package version and image: `tools/verify/first-party-pack.test.mjs`, `smoke-addons.test.mjs`, `ci-rules.test.mjs`, `dockerfile-cache.test.mjs`; `smoke:image` on amd64 and arm64
- [x] By hand before the push, on a copy of an existing `/config`: the new image shows every library and no open notice, also on the first detail page after the start; the previous image on the same copy afterwards does too; neither start downloads a cached theme again
- [x] By hand before the push, on the same copy: with the previous image and existing video libraries run "Delete data" on the `missing` row, then start the new image: the addon is installed again, every library and item is visible, theme rows return at the next refresh. Both items ran on 2026-12-28 on a copy of a real library (about 46,000 items, Postgres, no clips, no deletion rules) in a network without internet access, so provider answers and downloads were not part of it
- [x] By hand on the first `:edge`: `/admin/addons` shows `snugshelf.video` as loaded and built in, no open notice, every library visible for a non-admin, no rule newly in DryRun, a detail page and a library page open

## 41. Addon contract 1.8.0: host services for `snugshelf.youtube` (plan `2026-12-28-m8-addon-host-services`, D177)

Goes live with `:edge` without a visible change: YouTube stays built in, no addon in the image uses the new members, no
migration, no new problem code, `openapi.json` unchanged. What runs differently at once: audit entries of addons carry the
client address of the request; the CSP header comes from a new snapshot (same strings); a failed read of it keeps the last
policy; the notice about a failing addon housekeeping step is written after the transaction; a problem of an addon endpoint
keeps its status when the client accepts no JSON.

| Who meets whom | Result | Evidence |
|---|---|---|
| New image, `/config` of the previous image | no migration, no new rows; `snugshelf.video` arrives as a new version by the image version | `VideoUpgradeTests`, `migrations:check` |
| Rollback to the previous image | nothing of this change is stored except audit addresses, which it reads already | no migration in the diff, `VideoUpgradeTests` |
| Third-party addon built for contract 1.7 or earlier | loads and answers as before; its new audit entries carry the client address | `BaselineTests` (1.7 signatures pinned), fixtures `Library` (1.4) and `Full` (1.6) |
| Addon that needs `>=1.8` on the previous image | refused with the contract reason | the loader tests of the contract range (`Addons/LoaderTests`, `Server.Tests/Addons/AddonLoadingTests`) |
| An open WebUI tab or app of the old image | no change | `openapi:check`, `openapi:breaking`, `e2e` |

Items per acceptance criterion of the work package; the named tests ran green locally on the plan branch before the merge
(both providers where they use a database). They ran green in the
origin/main pipeline of 2026-12-28 (the merge plus a fix of the bundle build test); the check by hand followed the same day:

- [x] Contract: `Addons.Abstractions.Tests/BaselineTests` (1.8.0), `ArchitectureTests`
- [x] Operations of the host's API: `Addons/Legacy/LegacyOpenApiTests`, `LegacyOperationTests`, `LegacyLoaderTests`, `ServerUrlsTests`; `Addons.Abstractions.Tests/AddonResultTests`, `AddonLegacyRequestTests`
- [x] One transaction: `Addons/Transactions/AddonTransactionTests`, `BoundConflictTests`, `Addons/UserDeletion/CombinedTransactionTests`, `Addons/HostWiring`
- [x] Audit address, store across users: `Addons/Transactions/AuditAddressTests`, `StoreAcrossUsersTests`
- [x] Feed entry states, own notifications, housekeeping, small services: `Addons/HostServices`
- [x] User deletion: `Addons/UserDeletion/UserDeletingTests`, `Addons/AddonStoreLifecycleTests`
- [x] CSP: `Addons/Csp/LibraryCspTests`, `Server.Tests/SecurityHeaderTests`
- [x] Web page hand-off: `Views/Sections/AddonWebPageTests`, `Server.Tests/Views/Engine/HostBuiltSectionTests`, `AddonViewLinksTests`
- [x] By hand on the first `:edge` with this change: `/admin/addons` shows `snugshelf.video` as loaded, no open notice; a YouTube library shows its videos and thumbnails, plays one and lists the account link

## 42. First-party addon `snugshelf.youtube` (plan `2026-12-29-m8-youtube-addon`, D178)

Goes live with `:edge`: the image carries `snugshelf.youtube.snugaddon`. The first start installs and loads it and copies
links, mutes, seen ids and the OAuth client into the addon's data; the built-in YouTube code is gone. No migration, no new
problem code; `openapi.json` only gains the 404 `addon.not_found` on four YouTube operations. Public values that change:
D178 "Changed public values". Unlink, relink and the deletion of a user remove the old rows for good, so a rollback does
not bring such a link back.

| Who meets whom | Result | Evidence |
|---|---|---|
| New image, `/config` of the previous image | the data is copied once, links work without a new consent | `YouTubeUpgradeTests.The_upgrade_copies_and_the_links_work_with_the_old_token`, `Addons/FirstPartyData/YouTubeDataCopyTests`; the real previous image by hand (below) |
| New image, second start | nothing copied, no row changed | `YouTubeUpgradeTests.A_second_start_copies_nothing_and_changes_no_row` |
| New image, the copy fails | the addon is `failed` for this start and nothing is written, YouTube is off, the next start tries again | `YouTubeDataCopyTests`; behaviour while off: `Addons/YouTubeUnavailable` |
| Rollback to the previous image | its code finds the rows as of the upgrade, without users who unlinked, relinked or left; bells and links of the new image are missing, videos of the last 7 days may be notified again | rows: `YouTubeUpgradeTests.The_previous_image_finds_its_rows_as_of_the_upgrade_without_users_who_unlinked_relinked_or_left`; the whole image by hand (below); the repeated notifications are read in the code only |
| Forward again after a rollback | no second copy, the addon goes on with its data from before the rollback | `YouTubeUpgradeTests.After_a_rollback_the_new_image_goes_on_with_its_store_from_before` |
| Backup of the previous image restored by this image | the copy runs again | `YouTubeUpgradeTests.A_restored_backup_from_before_the_upgrade_is_copied_again` |
| Later version with store schema 2 straight from the previous image | copy to version 1, then the addon's own upgrade | `DataCopyLoaderTests` |
| An open WebUI tab or app of the old image | same paths and codes; a new notification shows its server text and links to the library; with `youtube-video` switched off, saving the switches answers 400 until a reload | `openapi:breaking` without an allowlist entry, `YouTube/YouTubeOldNamesTests` |
| Addon disabled, failed or missing | data stays, no call to Google after the restart, operations answer 404 | `Addons/YouTubeUnavailable` |

**Rollback procedure:** start the previous image on the same `/config`; no migration, so no restore. Never use "Delete data"
on the `missing` row `snugshelf.youtube`, it deletes the watched states both images share (DEPLOYMENT.md "Rollback to an
image without `snugshelf.youtube`").

**Known gap:** videos first seen between disabling the addon and the restart are never notified (ADDONS.md 4.3, open roadmap
task).

Items per acceptance criterion of the work package. The named tests ran green locally on the plan branch before the merge
(both providers where they use a database); an item is ticked when they are green in the origin/main pipeline of the merge:

- [x] Layering and names: `ArchitectureTests` (`Layering`, `YouTubeMentions`)
- [x] API: `openapi:check`, `openapi:breaking` without an allowlist entry
- [x] Operations, account, library, feed job, settings on the addon: `YouTube/*`, unit `Addons.YouTube.Tests`
- [x] Copy, upgrade, rollback row state, restore: `Addons/FirstPartyData`, `Addons/YouTubeUpgrade/YouTubeUpgradeTests`
- [x] Concurrent writers, an unlink during the nightly deletion on Postgres included: `YouTube/YouTubeConcurrencyTests`
- [x] 1000 subscribed channels: `Addons/YouTubeUpgrade/YouTubeFeedLoadTests` (measured 2026-12-29: a run at most 0.70 s, the longest transaction 0.22 s); retention over several batches: `YouTubeRetentionTests`
- [x] Views: `Views/Golden/GoldenViewTests`, a YouTube that does not answer
- [x] ADDONS.md 9.2 with the addon disabled, failed and missing, empty bundle: `Addons/YouTubeUnavailable`
- [x] Build and image: `tools/verify/first-party-pack.test.mjs`, `smoke-addons.test.mjs`; `smoke:image` on amd64 and arm64 with both addons
- [x] WebUI: `youtube.spec.ts`, notification web tests
- [x] By hand before the push, on a copy of an existing `/config` with a linked account: the new image shows subscriptions and new videos without a new consent and no open notice; the previous image on the same copy afterwards does too. Nobody unlinks on the copy, that revokes the real token. Ran on 2026-12-29 on a copy of a real library (Postgres, 531 subscriptions, 9 muted channels, 9,898 seen ids, 548 notifications): new image, previous image (built from the same source as the live one), new image again; no error in any log, one feed run succeeded per start
- [x] By hand on the first `:edge`: `/admin/addons` shows `snugshelf.youtube` as loaded and built in, no open notice; the linked account shows its subscriptions; the next `snugshelf.youtube:feeds` run succeeds; unlink and link once. Ran on 2026-12-29: data copied, first feed run with 12 new and no duplicate notification; the unlink cleared the old rows, the new link got its feed run at once

## 43. First-party addons `snugshelf.tmdb` and `snugshelf.nfo` (plan `2026-12-29-m8-tmdb-nfo-addons`, D179)

Goes live with `:edge`: the image carries four addon packages. The first start installs and loads the two new ones; the
built-in TMDB, NFO and AniList code is gone. No migration, no data copy, no new problem code. Public values that change:
D179 "Changed public values".

| Who meets whom | Result | Evidence |
|---|---|---|
| New image, `/config` of the previous image | key, ids, items, wishes, requests, orderings and photos work unchanged, no request for known images; the mapping is loaded again within minutes | `Addons/TmdbNfoUpgrade`; the real previous image by hand (below) |
| A queued `anime-mapping` at the update | fails once with `jobs.no_handler`, the addon's timer queues its own | `Addons/TmdbNfoUpgrade` |
| Rollback to the previous image | its code finds every row it knows and ignores the addon rows; a queued `snugshelf.tmdb:anime-mapping` fails once | rows: `Addons/TmdbNfoUpgrade`; the whole image by hand (below) |
| Rollback with only `Addons:snugshelf.tmdb:api-key` set | TMDB is inactive until `Metadata:TmdbApiKey` is set, stored data stays | read in the code only; advice in DEPLOYMENT.md |
| Forward again after a rollback | as the first row | `Addons/TmdbNfoUpgrade` |
| Restore of an older backup | nothing special, there is no data step | none needed |
| An open WebUI tab or app of the old image | same paths, parameters and codes; the new job kind shows its raw name until a reload | `openapi:breaking` without an allowlist entry |
| One or both addons disabled | stored values, ids, numbers and images stay; Discover is off without `snugshelf.tmdb` | `Addons/TmdbNfoUnavailable` |
| Third-party addon built for contract 1.8 | loads, its images and lists work | `OlderContractAddonTests` |

**Rollback procedure:** start the previous image on the same `/config`, with the key under `Metadata:TmdbApiKey` or its
`_FILE` (DEPLOYMENT.md "Rollback to an image without `snugshelf.tmdb` and `snugshelf.nfo`").

Items per acceptance criterion of the work package; an item is ticked when its tests are green in the origin/main pipeline
of the merge:

- [x] Layering and names: `ArchitectureTests` (`Layering`, `MetadataProviderMentions`)
- [x] Contract 1.9.0 additive: `Addons.Abstractions.Tests` (`BaselineTests`), `OlderContractAddonTests`
- [x] API: `openapi:check`, `openapi:breaking` without an allowlist entry
- [x] Metadata, Discover, NFO, anime and images on the addons: `IntegrationTests/Metadata`, `Images`, unit `Addons.Tmdb.Tests`, `Addons.Nfo.Tests`
- [x] Key: old name, new name, `_FILE`, none, never in a log or answer: `Metadata/TmdbAddonTests` and `Addons.Tmdb.Tests`
- [x] A TMDB that does not answer, a slow current season, a series with 40 seasons, a redirect of the image host, a broken body: `IntegrationTests/Metadata`, `Addons.Tmdb.Tests`
- [x] Reserved ids and identity keys: `Addons/Loading/ReservedProviderTests`
- [x] Upgrade, rollback row state, upgrade again: `Addons/TmdbNfoUpgrade`
- [x] ADDONS.md 9.2 with TMDB off, NFO off, both off: `Addons/TmdbNfoUnavailable`
- [x] Views: `Views/Golden/GoldenViewTests` (only `addons-changed` and addon ids changed)
- [x] Build and image: `tools/verify/first-party-pack.test.mjs`, `smoke-addons.test.mjs`; `smoke:image` on amd64 and arm64 with four addons
- [x] By hand before the merge, on a copy of an existing `/config` with a TMDB key: the new image shows Discover with posters, title details, a person page, the current season of an anime library and a refresh without open notices; the previous image on the same copy afterwards too. Ran on 2026-12-30 over the API on a copy of a real library (Postgres, 46,075 items), outgoing traffic only to TMDB, AniList and the mapping file: all 26 lists with posters, current season 36 shows and 5 films, first load 7.9 s, 8,324 mapping pairs with the largest row at 11 KB; six refreshed titles kept ids, credits, images and children, only an empty original language was filled and one rating followed TMDB; no new notice. Previous image (built from the same source as the live one) and the new image again: the same, the two addons show as `missing` in between
- [x] By hand on the first `:edge`: `/admin/addons` shows four built-in addons as loaded, no open notice; Discover, one refresh per library type and the first `snugshelf.tmdb:anime-mapping` run succeed. Ran on 2026-12-30: four addons loaded, no error in the log, no failed job; Discover lists and title details answered 200; refreshes of the movie library and both show libraries succeeded with `noProvider` 0; current season after switching the anime setting on 7.8 s, then 8 ms; first mapping run stored 8,324 pairs. Two notices `metadata.versions_unconfirmed` are open (one from before the update, one for a second copy of a film added that day), both the known behaviour of D75

## 44. First-party addon `snugshelf.arr` (plan `2026-12-30-m8-arr-addon`, D180)

Goes live with `:edge`: the image carries five addon packages. The first start installs and loads the new one; the
built-in Sonarr and Radarr code is gone. No migration, no data copy. Public values that change: D180 "Changed public
values".

| Who meets whom | Result | Evidence |
|---|---|---|
| New image, `/config` of the previous image | instances, keys, webhook addresses and secrets, targets, requests, held titles and armed rules unchanged; an interrupted deletion and open unmonitors finish with the same requests to Radarr and Sonarr | `Addons/ArrUpgrade` (`The_upgrade_installs_and_loads_the_addon_and_changes_no_other_row`, `After_the_upgrade_...`) |
| Rollback to the previous image | reads every row, armed rules stay armed, the row `snugshelf.arr` is `missing`; a request failed in the new image shows its code without a text | `Addons/ArrUpgrade` (`On_the_previous_image_the_row_is_missing_everything_else_stays_and_armed_rules_stay_armed`, `What_the_new_image_stores_...`, `A_request_that_failed_on_the_new_image_...`); the whole image by hand (below) |
| "Delete data" on that `missing` row | deletes every instance the previous image uses, sent requests fail, dependent rules go to DryRun; can stop halfway | `Addons/ArrUpgrade` (`Delete_data_of_the_missing_row_...`); warning below and in DEPLOYMENT.md |
| Forward again after a rollback | as the first row | `Addons/ArrUpgrade` (`The_new_image_after_the_previous_one_...`) |
| The addon disabled or not loaded | rules that need it go to DryRun, nothing is deleted directly, requests wait, operations 404 `addon.not_found`, webhook 401 or 404 | `Addons/ArrUnavailable` |
| Sonarr or Radarr of any version supported today | the same requests as before, call by call | `Arr/Recorded` |
| An open WebUI tab or app of the old image | same paths, schemas and `arr.*` codes; a new send failure shows its raw code until a reload | `openapi:breaking` without an allowlist entry |
| Third-party addon built for contract 1.9 | loads, its backend and manager work and may take longer | `OlderContractAddonTests` |

**Rollback procedure:** start the previous image on the same `/config`. **Never use "Delete data" on the `missing` row
`snugshelf.arr`** (DEPLOYMENT.md "Rollback to an image without `snugshelf.arr`").

Items per acceptance criterion of the work package; an item is ticked when its tests are green in the origin/main pipeline
of the merge (2026-12-30: all test jobs green, 10,947 .NET tests with 0 failed and 48 skipped; only the secret scan was
red, on a fake test key):

- [x] Layering and names: `ArchitectureTests` (`Layering`, `ManagerMentions` with its negative control)
- [x] Contract 1.10.0 additive: `Addons.Abstractions.Tests` (`BaselineTests`), `OlderContractAddonTests`
- [x] API: `openapi:check`, `openapi:breaking` without an allowlist entry
- [x] *arr, request, cleanup and scan behaviour on the addon, both providers: `IntegrationTests/Arr`, `Requests`, `Cleanup`, `Scanning`; unit `Addons.Arr.Tests`
- [x] Requests to Sonarr and Radarr unchanged, never `deleteFiles=true` on `/movie` or `/series`: `Arr/Recorded`
- [x] Refusals with their texts, audit entry and secrets: `Arr/ArrInstanceChangeTests`, `ArrTargetTests`, `ArrProblemTextTests`, `ArrAddonHostTests`
- [x] A slow, silent or broken instance: nothing deleted, no `addon.handler_failed`, dates of finished series kept: `Addons.Arr.Tests`, `Arr/ArrAddonHostTests`, `Scanning/PartialArrDatesScanTests`
- [x] Upgrade, rollback, upgrade again: `Addons/ArrUpgrade`
- [x] ADDONS.md 9.2 with the addon off: `Addons/ArrUnavailable`
- [x] Build and image: `tools/verify/first-party-pack.test.mjs`, `smoke-addons.test.mjs`; `smoke:image` on amd64 and arm64 with five addons
- [x] Speed before and after on one machine (2026-12-30, medians): cleanup preview SQLite 655 and 648 ms, Postgres 924 and 911 ms; holdings sync into an empty table 156 and 144 ms, 430 and 396 ms, unchanged 62 and 63 ms, 101 and 106 ms; Discover page of held titles 1.6 and 1.5 ms, 11.9 and 10.2 ms
- [x] Added dates in one scan (B7, SQLite, 2 s per call, two instances per kind, developer machine, 2026-12-30): Sonarr 50,000 files of 100 series in 363 s with 202 requests, Radarr 50,000 files in 300 s with 2 requests, every file with its date
- [x] By hand before the merge (2026-12-30, Postgres copy of a running instance with two Sonarr and two Radarr instances, sparse files as media, a proxy that lets only GET through; the copy had no rule, so one *arr rule for movies and one for episodes was created in DryRun; preview, all added dates and held titles equal on both images after the same number of scans), on a copy of a real `/config` with every rule set to DryRun before the first start and no approval of requests: connection test, library coverage, one scan and one holdings sync succeed, the DryRun preview of one *arr rule lists the same titles on the previous and the new image, the added dates load without errors in Sonarr (4 calls at once); the previous image starts on the same copy afterwards
- [x] By hand on the first `:edge` (2026-12-30): `/admin/addons` shows five built-in addons as loaded and the connection test of each of the four instances succeeds (developer); no new notice after the start; webhook events started partial scans; two movies requested through Radarr were sent; one movie deleted through Radarr by a rule for exactly this title (file gone, audit `Unmonitored` and `DeletedViaArr`). "Armed rules are still armed" was not checkable, the instance had no rule before the update; covered by `Addons/ArrUpgrade`. The first deletion run stopped with `cleanup.mount_missing` because four library folders were empty (the safety net as documented, ROADMAP Backlog)

## 45. First-party addon `snugshelf.plex` (plan `2026-12-30-m8-plex-addon`, D181)

Goes live with `:edge`: the image carries six addon packages. The first start installs and loads the new one; the
built-in Plex code is gone. No migration; the client identifier is copied into the addon store. Public values that change:
D181 "Changed public values".

| Who meets whom | Result | Evidence |
|---|---|---|
| New image, `/config` of the previous image | sources, tokens, mappings, schedules, records, playlists and the client identifier unchanged; the next run writes no play twice | `Addons/PlexUpgrade` (`The_upgrade_...`, `After_the_upgrade_...`) |
| Rollback to the previous image | reads every row and uses its column; an identifier first created on the new image is not in it, plex.tv then sees one more device; a job that failed on the new image shows its code without a text | `Addons/PlexUpgrade` (`An_identifier_first_created_...`; the previous image is the new server without the package); the whole image by hand (below) |
| "Delete data" on the `missing` row | previous image: deletes only the copied identifier, sources stay; new image without the package: 409 `addon.data_in_use` while a Plex source is not archived | `Addons/PlexUpgrade` (`Without_the_package_...`, `With_every_source_archived_...`); previous image by hand (below) |
| Forward again after a rollback | as the first row, the identifier of the addon store is kept | `Addons/PlexUpgrade` (`The_new_image_after_the_previous_one_...`, `Without_an_addon_row_...`) |
| Restore of a backup of the previous image | the copy runs again at the next start; queued runs are interrupted as after every restore | `Addons/PlexUpgrade` (`A_restored_backup_...`) |
| The addon disabled or not loaded | sources stay as not available, runs are refused, nothing is deleted on a missing history, link and tab of the self-import are gone | `Addons/PlexUnavailable` |
| A Plex server and plex.tv | the same requests as before, call by call; exception: a history sync for more than 200 rating keys | `Import/Plex/Recorded` |
| API client that reads `plex.*` codes | gets the new code with the same status | D181 (4) |
| An open WebUI tab of the old image | same paths and schemas; a renamed code shows the general message until a reload | `openapi:breaking` without an allowlist entry |
| Third-party addon built for contract 1.6 to 1.10 | loads and works, its codes stay, its slow calls may take longer | `OlderContractAddonTests` |

**Rollback procedure:** start the previous image on the same `/config` (DEPLOYMENT.md "Rollback to an image without
`snugshelf.plex`").

Items per acceptance criterion of the work package; an item is ticked when its tests are green in the origin/main pipeline
of the merge:

- [ ] Layering and names: `ArchitectureTests` (`FirstPartyAddonReferences`, `PlexMentions`, each with a negative control)
- [ ] Contract 1.11.0 additive: `Addons.Abstractions.Tests` (`BaselineTests`), `OlderContractAddonTests`
- [ ] API: `openapi:check`, `openapi:breaking` without an allowlist entry; codes and texts: `Import/ImportProblemTextTests`
- [ ] Import, watchlists, invitation, self-import and history sync on the addon, both providers: `IntegrationTests/Import`; unit `Addons.Plex.Tests`
- [ ] Requests to Plex and plex.tv unchanged, nothing but GET, the GraphQL query and the PIN POST: `Import/Plex/Recorded`, `PlexReadOnlyTests`
- [ ] A slow, silent or broken Plex is an outage without `addon.handler_failed`, a hanging plex.tv leaves the owner: `Addons.Plex.Tests`
- [ ] Bad entries never fail a run: `Import/Plex/PlexBadEntriesTests`
- [ ] No token in a log, problem, job, report or store row: `Import/Plex/PlexTokenLogTests`, `PlexTokenFailureTests`
- [ ] Upgrade, rollback, upgrade again, restore: `Addons/PlexUpgrade`, `Addons/FirstPartyData/PlexDataCopyTests`
- [ ] ADDONS.md 9.2 and deletion safety with the addon off: `Addons/PlexUnavailable`; WebUI `import.test.tsx`, `adminUnavailable.test.tsx`
- [ ] Build and image: `tools/verify/first-party-pack.test.mjs`, `smoke-addons.test.mjs`; `smoke:image` on amd64 and arm64 with six addons
- [x] Speed before and after on one machine (`PlexImportBenchmark`, 40,000 items and 20,000 plays, median of 5, limit 1.2 times): SQLite 14,982 ms (14,897 to 15,314) and 16,049 ms (15,885 to 16,094); Postgres 38,287 ms (36,676 to 39,793) and 38,654 ms (37,630 to 39,272); reading from the source alone 201 and 213 ms, 213 and 241 ms
- [x] By hand before the merge, on a copy of a real `/config` with every rule set to DryRun before the first start and a proxy that lets only GET and the GraphQL query through to Plex and plex.tv: connection test and account list succeed; a DryRun import gives the same counts of items, unmatched items and new plays on the previous and the new image; the longest time to the first state of an account is at most 5 min; "Delete data" on the previous image leaves the sources; the previous image starts on the same copy afterwards; with the addon switched off in the browser link and tab are gone and the admin page shows the source as not available
- [ ] By hand on the first `:edge`: `/admin/addons` shows six built-in addons as loaded, no new notice; the connection test of the Plex source succeeds; the next run imports only plays since the last one; one self-import sign-in with the watchlist (developer)
