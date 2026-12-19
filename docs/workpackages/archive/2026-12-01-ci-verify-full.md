# Qualify the GitLab CI for ci-verify: full

Implementation plan: [2026-12-01-ci-verify-full](../plans/2026-12-01-ci-verify-full.md)

## Goal

The origin/main pipeline replaces the local full run of `node .claude/verify.js`. For that the repo carries
the marker line `ci-verify: full` in the root `CLAUDE.md`, which the verify convention (CI modes) allows only
when (a) the CI checks at least everything a full `verify.js` run checks, for every tree it lets through, and
(b) every deploy, release, mirror and publish job depends on the test jobs.

## Starting point

- `.gitlab-ci.yml` never runs `verify.js`; it has its own jobs. Mapping of the full run (checked 2026-12-01):

  | `verify.js` full step | CI job |
  |---|---|
  | `dotnet build` (TreatWarningsAsErrors in `Directory.Build.props`) | `test:server:pg18` (`dotnet build -c Debug`, restore in locked mode) |
  | web `api:check`, `lint`, `typecheck`, `test` | `test:web`; `openapi:check` proves the tracked `docs/api/openapi.json` equals the build output |
  | web `build` | `build:image` (Dockerfile `npm run build`) |
  | `tools/check-migrations.sh` | `migrations:check` |
  | `node --test tools/licenses/*.test.mjs tools/verify/*.test.mjs` | `license:check` (same globs, every pipeline) |
  | `dotnet test --solution Snugshelf.slnx` | `test:server:pg18` |
  | Playwright E2E (local: Debug build, prefix chain, `lan` setup only) | `e2e` (superset: same suite against the Release image, both chains in full) |

- Gap 1: `.backend-changes` skips `test:server:pg18`, `migrations:check` and `openapi:check` when a push
  changes no backend path, comparing with the previous push. After a red backend push, a following
  frontend-only push skips them, the pipeline turns green and `publish:edge` publishes a tree whose backend
  never passed.
- Gap 2: the backend domain (`affectsBackend` in `tools/verify/scope.js`, used locally by `verify.js` to skip
  the backend) is smaller than what the backend checks read: .NET tests read `web/src/i18n/locales/**`,
  `web/src/cleanup/**` and `web/index.html` (`CleanupTextsTests`, `LiveTvTextsTests`, `PlaybackTextsTests`,
  `CleanupVocabularyWebTests`, `SpaHostingTests`); `openapi:check` reads `docs/api/openapi.json`; the
  fingerprint ignores the file mode. A change there can break a skipped check, locally and in CI.
- Gap 3: `mirror:github` needs only `gitleaks` and `privacy-gate`; `ffmpeg:source` and
  `ffmpeg:source:github` have `needs: []`. `publish:edge` and `deploy:trigger` already depend on the tests
  through `smoke:image`, `e2e`, `scan:trivy` -> `build:image` -> test jobs.

## Scope

- Frontend files stay frontend (developer decision 2026-12-01: a frontend-only change must never run the
  ~21 min .NET tests). The .NET cross checks of web files move to the web side, one source each:
  - A .NET test in `Snugshelf.ArchitectureTests` writes and compares a backend contract fixture
    `tests/Snugshelf.ArchitectureTests/WebContract/web-contract.json` (backend domain): the error codes of
    cleanup (`CleanupErrors.All` + `cleanup.trash_left`), `item.protected`, the arr codes and `library.busy`,
    Live TV (`LiveTvErrors.All`), playback errors, notices and reasons, and the cleanup vocabulary
    (`CleanupConditions.Vocabulary` in API JSON). Rewrite with `SNUGSHELF_UPDATE_FIXTURES=1`, as today.
  - Vitest tests in `web/tests/` read that fixture and check what the .NET tests checked so far: every code
    has a non-empty text in every locale, the files hold only these codes (same counting rules), the reasons
    likewise, `web/src/cleanup/testVocabulary.json` deep-equals the vocabulary of the fixture, the cleanup area
    keeps no copy of the vocabulary outside tests (same rule: three or more field names that are not value
    kinds), and `web/index.html` has no inline script (scripts only with `src` or the JSON data block, no
    `on*=` handler).
  - `CleanupTextsTests`, `LiveTvTextsTests`, `PlaybackTextsTests` and the web-reading facts of
    `CleanupVocabularyWebTests` are removed (`Facet_names_are_lists_of_item_facets` stays); `SpaHostingTests`
    no longer reads `web/index.html` (built `wwwroot` and rendered output stay).
- Backend domain in `tools/verify/scope.js`: `affectsBackend` also returns true for `docs/api/openapi.json`
  (read by `openapi:check`); the fingerprint hashes path, mode and blob. A new `treeFingerprint(root, rev)`
  hashes a commit (`git ls-tree`, immune to untracked caches) with the same helper. A guard test fails when a
  .NET test or test project reads a repo path under `web/` or `docs/` outside the domain.
- Backend green record in CI, replacing the `changes` skip:
  - `backend:fingerprint` (every pipeline) computes the commit fingerprint and asks the package registry
    whether a green record `backend-green/<fingerprint>` exists; it hands `BACKEND_FP` and `BACKEND_COVERED`
    to the backend jobs as a dotenv report. The covered value is bound to the pipeline
    (`covered:$CI_PIPELINE_ID`), so a pipeline, push-option or project variable `BACKEND_COVERED` (which take
    precedence over dotenv) can never skip the backend. Tags and pipelines not started by a push always get
    `BACKEND_COVERED=0` (full run, as today).
  - `test:server:pg18`, `migrations:check` and `openapi:check` run in every pipeline; their first
    `before_script` line ends the job green when the record covers this pipeline, otherwise they run fully.
    `test:server:pg19` (manual) never short-circuits: the record is evidence for pg18 only. Cost per covered
    pipeline: three jobs that start their pod and services and end in the first line (measured after the
    merge).
  - `backend:green` uploads the record after the three jobs and `license:check` passed (idempotent).
  - `.backend-changes` and the CI path list are removed; the backend domain lives only in `scope.js`.
  - A canceled or still running backend pipeline only means the next pipeline runs the backend fully; no red
    pipeline without a red check.
- `needs` of `mirror:github`, `ffmpeg:source` and `ffmpeg:source:github` include `smoke:image`, `e2e` and
  `scan:trivy`, keeping their existing needs, rules, `when: manual` and `allow_failure`.
- A deterministic test over the parsed `.gitlab-ci.yml`: every job of the stages `mirror`, `publish`,
  `deploy` and `.post`, and every job with a `resource_group`, transitively needs all test jobs; the `include`
  list matches an allowlist (today only the privacy gate). YAML parser: the package `yaml` (eemeli/yaml,
  ISC) as a new explicit devDependency in `web/package.json` (not yet in the lockfile; named here as a new
  dependency).
- Docs: coverage mapping and the new jobs in `docs/DEPLOYMENT.md`, `tools/CLAUDE.md`, `tests/CLAUDE.md`, the
  header comments of `.claude/verify.js` and `scope.js`; last, the marker line `ci-verify: full` with a short
  note in the root `CLAUDE.md`.

## Out of scope

- Running `verify.js` itself in CI (rejected: duplicates ~25 min of jobs that already cover it).
- A gate job next to a `changes` skip (rejected in review: auto-canceled or running backend pipelines would
  turn the common "backend push, then UI fix" sequence red).
- Widening the backend domain to the locale and cleanup files instead of moving the cross checks (rejected:
  every locale edit would run the ~21 min backend).
- Short-circuiting `smoke:image` and `scan:trivy` on frontend-only pushes (possible later with a runtime
  record; the developer accepts them running).
- `test:server:pg19` (manual, allow_failure; not part of `verify.js` either), the manual state of
  `mirror:github` (Backlog), other repos' CI, the hooks in the Claude config repo.
- Pruning old records: one package version per backend fingerprint stays; GitLab's cleanup policy only
  prunes duplicate files, pruning would need the Packages API.
- Trust: any job with a job token can write a record. A forged record needs Developer access to the
  project, the same trust as a push.
- The `:<short-sha>` and `:buildcache` pushes of `build:image` before the verify stage: internal
  intermediate tags, not a publish.
- Image tags that move (`mcr.microsoft.com/dotnet/sdk:10.0`, `postgres:18`) are not part of the fingerprint,
  like locally: a new image under the same tag is checked by the next pipeline that changes a backend file.
- devDependencies are not license-checked (`license:check` covers npm `production` only); `yaml` is ISC.

## Acceptance criteria

- [x] `affectsBackend` is true for `docs/api/openapi.json` and false for `web/index.html`,
  `web/src/i18n/locales/de/cleanup.json`, `web/src/cleanup/x.tsx`, `web/src/app.tsx`, `docs/ROADMAP.md`,
  `CLAUDE.md`; `backendFingerprint` and `treeFingerprint` include the file mode; on a
  clean checkout both are equal (tests in `tools/verify/scope.test.mjs`).
- [x] A node test fails when a `.cs` file under `tests/` combines a repo root with a literal `"web"` or
  `"docs"` path whose prefix is outside the backend domain (after the move no .NET test reads `web/`, so it passes; it
  reports a synthetic offender). Also caught: string literals starting with `web/` or `docs/` in
  `.cs` files and `..\..\web` or `..\..\docs` items in test `.csproj` files. Known limit, documented in
  `tests/CLAUDE.md`: paths built in other ways (interpolation, helpers) are not seen.
- [x] The web contract fixture exists, the .NET test that owns it is green and red when a code is added
  without regenerating; the vitest tests in `web/tests/` are red when a locale lacks a code, holds an extra
  code, `testVocabulary.json` differs from the fixture, a cleanup source file names three vocabulary fields,
  or `web/index.html` gets an inline script (each shown by a test on synthetic input); the four removed
  .NET checks have no remaining counterpart only on the .NET side.
- [x] `tools/verify/backend-green.mjs` has `status` (writes the dotenv file; 200 -> covered, 404 -> 0,
  tag or non-push pipeline -> 0 without a request; the covered
  value written is `covered:<CI_PIPELINE_ID>`, otherwise `0`, other answers -> 0 with a warning) and `mark` (no-op when
  the record exists, otherwise PUT with up to 3 attempts on network error or 5xx, then GET to accept a
  refused duplicate; exit 1 when no record exists afterwards, with a separate text for 401/403 "package
  registry not reachable"); a fingerprint that is not 40 hex chars or missing CI variables exit 2 without a
  request. Covered by node tests with `fetch` injected.
- [x] `.gitlab-ci.yml`: `backend:fingerprint`, `backend:green`; `test:server:pg18`, `migrations:check`,
  `openapi:check` need `backend:fingerprint` and short-circuit only on `BACKEND_COVERED=covered:$CI_PIPELINE_ID`;
  `test:server:pg19` has no short-circuit; `migrations:check` and `openapi:check` pull their NuGet cache only; `.backend-changes`
  and the path list are gone; `build:image` needs the three without `optional`.
- [x] `mirror:github`, `ffmpeg:source` and `ffmpeg:source:github` need `smoke:image`, `e2e` and `scan:trivy`
  in addition to their existing needs.
- [x] `tools/verify/ci-rules.test.mjs` parses `.gitlab-ci.yml` and checks: the needs chain for every job of
  the stages `mirror`, `publish`, `deploy`, `.post` and every job with `resource_group` (red against the old
  file for `mirror:github`, `ffmpeg:source`, `ffmpeg:source:github`); the include allowlist; the scripts of
  `backend:fingerprint` (`status`) and `backend:green` (`mark`); the short-circuit line as the first
  `before_script` entry of the three backend jobs; no `changes` rule left. A synthetic config with a publish
  job missing `e2e` is reported.
- [x] `license:check` runs the tools tests after `npm ci` in `web/`; `yaml` is a devDependency in
  `web/package.json` with the lockfile updated.
- [x] `glab ci lint` (or the GitLab CI lint) accepts the changed `.gitlab-ci.yml`, or the plan records why it
  could not run.
- [x] `web/CLAUDE.md` / `web/src/cleanup/CLAUDE.md` and `tests/CLAUDE.md` say where the cross checks live
  now and how to regenerate the fixture.
- [x] Docs: `docs/DEPLOYMENT.md` (coverage mapping, job rows, `build:image` row without the skip),
  `tools/CLAUDE.md`, `tests/CLAUDE.md`, header comments of `.claude/verify.js` and `tools/verify/scope.js`
  describe the record and the domain; nothing states the old gap; no pipeline or job numbers added.
- [x] Root `CLAUDE.md` carries the line `ci-verify: full` at line start (outside code blocks) with a note on
  what qualifies it and where the mapping is; `wc -c CLAUDE.md` stays under 25k.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` for exactly the final tree.

## Post-merge checks

- After the developer's push: the origin/main pipeline is green (ci-watch), `backend:fingerprint` reported
  `BACKEND_COVERED=0`, the backend jobs ran fully and `backend:green` wrote the record (package
  `backend-green` in the project's package registry).
- The first frontend-only push afterwards (a locale edit counts): `BACKEND_COVERED=covered:<pipeline id>`, the three backend
  jobs end within their first line, `build:image` and the rest run, the pipeline is green. Record the time from
  pipeline start to the start of `build:image` (cost of the short-circuit jobs) in `docs/DEPLOYMENT.md`.

## Open questions

None.
