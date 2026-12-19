# Baseline v2 rollout: AI and human index, English docs with _DE copies, roadmap Backlog

Implementation plan: [2026-11-30-baseline-rollout](../plans/2026-11-30-baseline-rollout.md)

## Goal

Bring snugshelf under AI baseline v2 (config repo `ai-baseline-v2.md`, step 10 of section 9 and the
checklist in section 8): the root `CLAUDE.md` becomes the lean AI index, `docs/README.md` the human index,
the roadmap gets a `## Backlog`, the open items of the old worklog move there, and every Markdown file is
English. German originals of documents meant for people are kept as `<name>_DE.md` (baseline 5.3).

## Starting point

- Root `CLAUDE.md`: 75 lines, 23.6k characters, German, a mix of status history, build notes, contracts,
  core rules and the author's environment; no `developer-index` marker, no `## Units` table.
  `index-check --check` reports 45 deviations (no unit table for 27 units, 44 docs files unreachable).
- 39 sub `CLAUDE.md` files under `src/`, `web/`, `tools/` (about 250k characters), all German.
- Human docs, all German: `README.md`, `docs/ARCHITECTURE.md`, `docs/DEPLOYMENT.md`, `docs/M0_TASKS.md`,
  `docs/OPEN_QUESTIONS.md`, `docs/ROADMAP.md`, `docs/sprache.md`, `docs/features/{DATA_MODEL,DATABASE,
  DELETION_RULES,IMPORT,PLAYBACK}.md`, `docs/release/TESTPLAN.md` (13 files, about 750k characters).
- `docs/reviews/`: 29 committed plan reviews, no home under baseline 5.2.
- `docs/project.yml` and `docs/ROADMAP.md` exist (milestones M0 to M5 with M3.5), no `## Backlog`.
- `.claude/WORKLOG.md` (local) has 39 open items; the developer has seen the list (2026-11-30).
- `.claude/plans/`: 30 old plans, all `done`, none active, so nothing to migrate.
- `.claude/verify.js` already supports `VERIFY_LEVEL=quick`.
- The privacy gate blocks root `CLAUDE.md` line 5 and lines 70-75 (environment knowledge) in tracked files;
  `CLAUDE.local.md` is untracked (`.git/info/exclude`) and already holds environment knowledge.

## Scope

1. Move `docs/reviews/` to `docs/archive/reviews/` (git mv), set the `docs/project.yml` exclude, and rewrite
   every reference to it in tracked Markdown files before the `_DE` copies are made.
2. Split the root `CLAUDE.md` content verbatim (before translation) into sub-files by folder; environment
   knowledge (line 5 and the section on the author's environment) verbatim into `CLAUDE.local.md`.
3. Translate to English:
   - the 13 human docs: copy the German original to `<name>_DE.md` with one header line, then translate
     `<name>.md` in place (history stays on the English source);
   - all `CLAUDE.md` files and `CLAUDE.local.md`: translate in place, no `_DE` copy;
   - `docs/project.yml`: comments and `description`.
4. One shared heading map and glossary for all translators, so cross-references to section titles
   (for example `DEPLOYMENT "Publishing"`) stay consistent between files.
5. `/developer-index init`: new English root `CLAUDE.md` (marker, as-of date, baseline 5.5 order, at most
   80 lines, `## Units` with all 27 units, change-type table 5.8 and guard facts 5.9 with snugshelf paths,
   the `release-check:` line kept) and `docs/README.md` (baseline 5.6, links to every doc and its `_DE`).
6. `docs/ROADMAP.md`: add `## Backlog` with the open worklog items (without the done `ItemEventPublisher`
   item and the D128 duplicate; the player item reduced to D130 "next episode"), English, neutral wording
   (no host, VM, node or pipeline numbers), plus one item for the German code comments and messages.
7. Config repo (`private/claude`): tick S10 "Roll out private/snugshelf" in `docs/ROADMAP.md` and remove
   the snugshelf `VERIFY_LEVEL=quick` item from its Backlog (already implemented), after the snugshelf commit.

## Out of scope

- Code comments, log and CLI messages, script comments (`.claude/verify.js`, `tools/`) in German: one
  Backlog item, not translated here.
- UI strings and locale files (`web/src/i18n/locales/**`), test fixtures, `docs/api/openapi.json`.
- `docs/archive/**` (the moved reviews), `.claude/plans/**`, `.claude/prompts/**`, `.claude/WORKLOG*.md`,
  session files: local or archived, stay as they are.
- Content changes beyond translation and the reference fixes of scope 1 and 2; a stale statement found
  while translating is reported, not fixed.
- Keeping the `_DE` copies in sync after this plan: they are a snapshot of 2026-11-30, updated only on request.
- Other projects; config repo changes beyond scope 7.

## Acceptance criteria

- [x] `docs/reviews/` no longer exists; its 29 files are under `docs/archive/reviews/`; no tracked file
      outside `docs/archive/`, `docs/plans/` and `docs/workpackages/` refers to `docs/reviews`.
- [x] Every line of the old root `CLAUDE.md` has a destination per the mapping table in the plan, and the
      audit finds each statement there.
- [x] Every translated file passes the parity check (plan T1): same heading count per level, same table row
      count, same fenced block count, same multiset of inline code spans and link targets, same checkbox
      sequence; non-ASCII only inside code spans or fenced blocks; accepted exception: 4 differences each in
      `docs/features/DATA_MODEL.md` and `docs/features/IMPORT.md` from a nested backtick in the German source.
- [x] Each of the 13 human docs has a `<name>_DE.md` equal to the German original (after the reference fix) plus a two-line header (note + blank line).
- [x] No German prose is left in translated files: the German word-list grep of the parity check has zero
      hits outside code spans, and the audit spot check finds none.
- [x] Root `CLAUDE.md` carries the marker and an as-of date, follows 5.5 order, has at most 80 lines and the
      `release-check:` line with unchanged paths; every sub `CLAUDE.md` is at most 15k characters.
- [x] `docs/README.md` follows 5.6 (principle, as-of date, content table, mermaid overview, building blocks,
      numbered data flows, `## Where is what in the code`).
- [x] `/developer-index check` criteria 8 to 10 pass; `index-check --check` reports nothing but the four links
      to `docs/plans/` and `docs/workpackages/`, which only exist after `plan-cli merge` archives this plan.
- [x] `docs/ROADMAP.md` keeps the milestone IDs and the checkbox states per milestone and has a `## Backlog`
      with exactly 38 items (37 worklog items + 1 for German code comments, see plan T12);
      `node "$CLAUDE_CONFIG_DIR/tools/privacy-scan.js" .` reports no BLOCK.
- [x] `node .claude/verify.js` (full) is green on the final tree.

## Post-merge checks

Moved out of the acceptance criteria with the developer's OK (2026-11-30): they can only hold after
`plan-cli merge`, which refuses while a criterion is open. They are run and reported right after the merge.

- `index-check --check` on `main` reports no deviations.
- `privacy-scan.js --tree HEAD` on `main` reports no BLOCK.
- `docs/plans/archive/` and `docs/workpackages/archive/` exist (checklist 8 item 4).
- Config repo: S10 snugshelf task ticked, the snugshelf `VERIFY_LEVEL` Backlog item removed.

## Open questions

None.
