# Feed retention never removes a committed follow (FK FeedFollow->FeedSource NO ACTION)

Implementation plan: [2026-12-22-feed-follow-race](../plans/2026-12-22-feed-follow-race.md)

## Goal

A follow that the API confirmed (`followFeed` answered 201 or 200) is never removed by the housekeeping step `feed-retention`, on either database. Today a follow committed on Postgres while the retention's source `DELETE` is already running is removed by `ON DELETE CASCADE`, so the user loses a follow the server confirmed. The database itself guarantees the fix, so it does not depend on a convention every future writer must follow.

## Starting point

- `FeedRetentionStep` (`src/Snugshelf.Integrations/Feeds/Fetch/FeedRetentionStep.cs`, D171 (15), (i)) deletes unfollowed sources through `HousekeepingDelete.BatchAsync` in one statement (`DELETE ... WHERE Id IN (SELECT ... WHERE NOT EXISTS (FeedFollow) ... LIMIT n)`) inside the per-step transaction of `HousekeepingJobHandler`. It is the only code that deletes `FeedSource` rows.
- `FeedFollow.FeedSourceId` references `FeedSource` with `ON DELETE CASCADE` (`FeedConfigurations.cs`), as do `FeedEntry.FeedSourceId` and the user and library keys of `FeedFollow`.
- Race (Postgres, READ COMMITTED): the `DELETE` evaluates `NOT EXISTS` against its statement snapshot. A follow whose transaction commits after that snapshot but before the `DELETE` locks the source row is not seen. Whether or not EF also updates the source (title change, which only re-checks the target row, never the `NOT EXISTS` subquery), the source is deleted, and the cascade trigger, which reads the latest committed state, deletes the new follow.
- Already handled: a `DELETE` committed first makes the follow's foreign key fail and `FeedFollowService.UpsertAsync` retries once and creates the source again. Tested: a follow committed right before the `DELETE` statement (`FeedFetchTests.A_follow_committed_right_before_the_retention_delete_keeps_its_source_and_entries`, both providers).
- SQLite serializes writers (the housekeeping transaction holds the write lock), so the window does not occur there; callers without a transaction are tests only.
- Further statements of the cascade: `FeedTablesTests.Deleting_a_source_deletes_its_follows_and_entries` (both providers), `docs/features/ADDONS.md` 6.3 feed row, the `FeedFollow` comment in `src/Snugshelf.Core/Entities/Feeds.cs`, and the D167 binding text (follows go with their source).
- `IDatabaseProvider` has no way to classify a constraint violation; no code in `src` detects a foreign key violation today.

## Scope

- Model and migration `FeedFollowSourceNoAction` (both providers, `tools/add-migration.sh`): the foreign key `FeedFollow.FeedSourceId -> FeedSource` changes from `CASCADE` to `NO ACTION` (EF `DeleteBehavior.NoAction`). `Down` restores `CASCADE`. The `FeedEntry`, user and library keys stay `CASCADE`.
- `IDatabaseProvider.IsForeignKeyViolation(Exception)`: true when the exception or one of its inner exceptions is the provider's foreign key violation (Postgres `PostgresException.SqlState` `23503`; SQLite `SqliteException` extended code `787` `SQLITE_CONSTRAINT_FOREIGNKEY`), implemented in both provider projects.
- `FeedRetentionStep`: the source delete runs behind a savepoint `feed_retention_sources` of the caller's transaction (none without a transaction), released after success; on a foreign key violation it rolls back to the savepoint and runs the same batch once more (the new statement sees the committed follow and leaves the source out); a second violation throws `HousekeepingStepSkippedException` with the provider exception as inner exception (Q1). The entry, cap and notification parts of the step are unchanged. The step takes `IDatabaseProvider` through its constructor.
- Tests (below), the rewritten cascade test in `FeedTablesTests`, and doc artifacts: DATA_MODEL `FeedFollow` row, DATABASE interface block and capabilities, ADDONS.md 6.3 feed row and the "Delete data" sentence in 4.3 (follows before sources), the entity comment in `Core/Entities/Feeds.cs`, `Feeds/CLAUDE.md`, decision D172 in `docs/OPEN_QUESTIONS.md` (amends D167, D171 (15), ADDONS.md 4.3 and 6.3), TESTPLAN section 37.

## Out of scope

- Any other cascade or retention step; the `FeedEntry -> FeedSource` cascade (entries are owned by the source and nobody else writes them concurrently with a confirmation to a user).
- A global in-process lock (rejected, convention only) and serializable isolation for housekeeping.
- The follow form and unfollow action in the feed views (backlog), the WebUI rebuild.
- Changing `FeedFollowService.UpsertAsync` (its existing one retry already covers the source deleted first).

## Acceptance criteria

- [ ] The Postgres test that holds an uncommitted follow insert, waits until the retention's source `DELETE` is blocked on it, then commits the follow, fails on the code before this plan (follow and source gone, result `(2, false)`; test name, failing assert and base commit recorded as a session decision before the fix is written) and passes after it: the follow, its source and the source's entries remain, an unfollowed control source of the same batch is deleted, and the step result counts exactly the deleted rows.
- [ ] The existing test `A_follow_committed_right_before_the_retention_delete_keeps_its_source_and_entries` stays green unchanged on both providers.
- [ ] Second violation: a Postgres test in which a second follow commits while the retried `DELETE` waits on it throws `HousekeepingStepSkippedException` whose inner exception `IsForeignKeyViolation` recognizes, and every source, follow and entry remains, the unfollowed control source included (the step's transaction rolls back).
- [ ] `FeedTablesTests.Deleting_a_source_deletes_its_follows_and_entries` is replaced on purpose (follows no longer go with their source, D172) by `Deleting_a_source_with_a_follow_is_refused_and_one_without_follows_takes_its_entries` (both providers): deleting followed source `a` throws, `IsForeignKeyViolation` is true, follows and entries unchanged; after deleting `a`'s follow the delete removes `a` and its two entries, `b` with its follow and entry stays. The class summary is updated.
- [ ] Migration test `FeedFollowSourceNoActionMigrationTests` on both providers: `Up` keeps existing follows, sources and entries, after it deleting a followed source fails with a recognized foreign key violation and changes nothing; after `Down` the same delete removes source and follow.
- [ ] `IsForeignKeyViolation` unit tests per provider: true for the provider's foreign key violation, also wrapped as the inner exception of a `DbUpdateException`; false for a unique violation, a not-null violation and an `InvalidOperationException` without inner exception; `ArgumentNullException` for `null`.
- [ ] All other existing feed tests (`Feeds/FeedFollowTests`, `FeedFetchTests`, `FeedTablesTests` apart from the replaced test, `FeedUserDataTests`, `Addons/FeedSourceTests`, `Addons/FeedRegistryTests`, `Views/FeedViewTests`) and the whole `Migrations` namespace stay green on both providers without changed expectations.
- [ ] Migrations for both providers created with `tools/add-migration.sh`; the migrations check of `verify.js` is green.
- [ ] Doc artifacts updated: DATA_MODEL `FeedFollow` row, DATABASE interface block and capabilities, ADDONS.md 6.3 feed row and 4.3 "Delete data", the `FeedFollow` comment in `Core/Entities/Feeds.cs`, `src/Snugshelf.Integrations/Feeds/CLAUDE.md`, D172 in `docs/OPEN_QUESTIONS.md` (with the replaced test under "Expectations changed on purpose" and the rule for future `FeedSource` deleters), TESTPLAN section 37.
- [ ] Green `VERIFY_LEVEL=quick node .claude/verify.js` for exactly the tree that is merged.

## Post-merge checks

- The origin/main pipeline after the developer's push is green including `test:server:pg18` (runs the new Postgres race test and the migration test) and the migrations check; the migration `FeedFollowSourceNoAction` goes live via `:edge` with it.

## Open questions

None. Q1 decided by the developer (2026-12-22): a second foreign key violation in the same run throws `HousekeepingStepSkippedException` with the provider exception as inner exception (the job stays `Succeeded`, counter `feed-retention-skipped`, the step's transaction rolls back and the next night retries). Rejected: propagating (job `Failed`).
