# First-party addon packaging (M8)

Implementation plan: [2026-12-25-m8-first-party-packaging](../plans/2026-12-25-m8-first-party-packaging.md)

## Goal

First-party addons (`snugshelf.*`) ship in the image as signed `.snugaddon` packages and reach the server through the
same install path as every other addon (decided 2026-12-17): every start installs the bundled package of each
first-party addon whose content differs from the installed one, admins can disable them but never remove them, and no
third party can publish a `snugshelf.*` addon. This plan builds that path and proves it with a first-party fixture
addon; the plans `snugshelf.video` and `snugshelf.youtube` (split on 2026-12-25) then only add their projects to the
bundle list. No first-party addon ships yet: after this plan the image carries the first-party key and an empty bundle.

## Starting point

- Binding spec: `docs/features/ADDONS.md` 4.1 to 4.3, 7, 8, 9, 10 (D159, D174 as built).
- D174 built the install path: `Addons/Install/AddonInstaller` (inspect, commit, confirm; version rule of 7.3 (5)),
  `Addons/Startup/AddonPreLoad` (staging, removals, stale folders, volume packages), `Addons/Loading/AddonLoader` with
  `ContentSignatureCheck` (content digest and trust at every load) and pending versions with rollback (7.4),
  `Addons/Packages` (`AddonPackageReader`, `AddonContentDigest`, `AddonSignature.Verify` with BouncyCastle,
  `PublisherKey`). Trusted keys exist only as rows of `AddonPublisherKeys`.
- `snugshelf.*` is refused in three places: the loader for a folder below `/config/addons`
  (`AddonManifest.cs`, `ReservedIdPrefix`), the installer (`addon.id_reserved`, `AddonInstaller.cs`) and the update
  check (skips such ids, `AddonUpdateCheck.cs`).
- Packages are only built in memory by tests (`tests/Snugshelf.Server.Tests/Addons/Packages/TestPackages.cs`, signing
  with deterministic Ed25519 keys). No signing code exists in `src/`, no pack step, no CI signing, and the image has
  no addon folder (`Dockerfile` publishes only `Snugshelf.Server` to `/app`).
- `ArrAddon.AddonId = "snugshelf.arr"`, `PlexServices.AddonId = "snugshelf.plex"` and `TransitionalFeeds` name
  first-party ids for built-in code that is not a package yet; they stay as they are.

## Scope

Developer decisions of 2026-12-25 (session file, two rounds) and plan determinations; together they become decision
D175 in `docs/OPEN_QUESTIONS.md` and the "as built" text of ADDONS.md. Terms: the **first-party bundle** is the set of
packages the image ships; the **bundle key** is the public key the server trusts for it; the **production signing
key** and an **ephemeral signing key** are private halves. Docs and code say "first-party", never "built-in", for
these addons (built-in stays the term for non-addon host code); only the WebUI marker reads "Built-in".

1. **Split (developer):** the roadmap item "First-party addons `snugshelf.video` and `snugshelf.youtube`" becomes three
   serial plans: this packaging plan, `snugshelf.video`, `snugshelf.youtube`. The legacy `/api/v1` paths through a
   host-only builder extension move to the YouTube plan (only YouTube has legacy endpoints).
2. **Signing tool (plan):** the server CLI gets `snugshelf addons keygen`, `addons public-key`, `addons pack` and
   `addons fingerprint` (start step 0, no host, no database).
   - `keygen --private <file> --public <file>` writes a new Ed25519 key pair (private: PKCS#8 DER in base64, file
     mode 0600 on Unix; public: SubjectPublicKeyInfo DER in base64, the `PublisherKey` format), both with
     `FileMode.CreateNew` (an existing file refuses, the public file is written only after the private one), and
     prints the fingerprint.
   - `public-key <private file> --out <file>` writes the public half of a private key (`CreateNew`) and prints the
     fingerprint.
   - `pack <folder> --key <private file> --out <file>` checks `addon.json` with `AddonManifestParser` (without the
     reserved-id rule), refuses a folder with a root `signature.json`, writes the zip with the root `signature.json` of
     7.3 (3), re-reads the written package with `AddonPackageReader` limits and default size limits (a package `pack`
     writes always passes extraction), and prints id, version, content digest and fingerprint.
   - `fingerprint <public file>` prints the fingerprint.
   - Exit codes from `Startup/ExitCodes`: `Usage` (64) for bad arguments, a new alias `DataError = 65` (EX_DATAERR,
     same value as `SchemaMismatch`) for an invalid manifest, key or folder, `CannotCreate` (73) for an existing output
     file.
   - Signing lives in `Addons/Packages` next to verification (BouncyCastle, already referenced); `TestPackages` signs
     through the same code, so there is one implementation of the signed text. Tests derive private keys from seeds
     at run time (no literal private key in tracked files).
3. **First-party bundle (plan):** the folder `addons/first-party/` next to the server assembly
   (`/app/addons/first-party/` in the image) with every `*.snugaddon` plus `first-party-key.pub`. It is read through
   `IFirstPartyBundle` (bundle key, packages with id, version and content digest); the default `FirstPartyBundle` takes
   its root through an internal constructor (tests cover the real class); bundle files never reach test outputs
   (item 12), so test hosts see an empty bundle unless a test replaces the service, and there is no setting (operators cannot point it elsewhere). The bundle is read and validated
   once right after the configuration preflight (steps 1 to 3) and before the database step (exit code 78 before
   migrations and the pre-migration backup) and cached for step 8a:
   - no folder, or a folder without packages and without key = empty bundle (one Information log);
   - a folder with a parsable `first-party-key.pub` and no packages = a valid bundle without packages (the image after
     this plan);
   - packages without `first-party-key.pub`, or a key file that does not parse (with or without packages) = exit code
     `Config` (78) with a log
     line naming the file (an image built wrong must not start without its first-party addons);
   - a package that is not a valid zip with a parsable `addon.json`, not `snugshelf.*`, or whose id appears in two
     packages = every package concerned is skipped with the admin notice `addon.first_party_invalid` (Error, scope =
     file name, cleared at the first start where the file is fine or gone); the start continues. An id that a skipped
     file names (when its manifest is readable) counts as **named by the bundle**, so it is not treated as retired.
4. **Bundle key trust (plan):** the bundle key counts as trusted only for `snugshelf.*` rows and packages; keys in
   `AddonPublisherKeys` never count for `snugshelf.*`, and the bundle key counts for other ids only if an admin trusts
   it like any key. The bundle key is never a row of `AddonPublisherKeys` and cannot be untrusted through the API. One
   trust source (`IAddonTrust`) answers "is this fingerprint trusted for this id" for the installer, the signature
   check, the pending-confirmation rule (`AddonPendingConfirmation.Waits`: confirm, pre-load, loader, admin list) and
   the admin list, so a first-party pending version never waits for a confirmation.
5. **`snugshelf.*` from elsewhere stays refused (plan):** volume packages, URL and repository installs keep
   `addon.id_reserved`, also when signed by the bundle key; the update check keeps skipping them. The loader loads a
   `snugshelf.*` version only when the bundle of this start has a package of that id whose content digest equals the
   version's stored digest and whose signature verifies with the bundle key; otherwise the row is handled by item 6
   or 9 before the loader runs, and a mismatch found by the loader anyway refuses it as today.
6. **Install at every start (developer: the image version always wins):** a pre-load step before the volume packages
   handles every valid bundled package in ordinal file name order. It commits the package through `AddonInstaller`
   (internal flag `IsFirstParty` on the inspect request; the API enum `AddonPackageSource` stays unchanged; audit detail
   `source: "firstParty"`, user null; the default package limits of 7.3, independent of `Addons:MaxPackageMiB`) when
   any of these holds for the row:
   - no row = new install (installed, enabled), audit `AddonInstalled`;
   - the bundle version differs from the installed version and from the pending version = pending version with the
     rollback of 7.4 (higher or lower), audit `AddonUpdated`;
   - the bundle version equals the pending version with another digest or fingerprint = replaces the pending version;
   - the bundle equals the installed version and digest while a pending version exists = the pending version is
     dropped (pending columns cleared, its folder goes at the next start, audit `AddonUpdated` with `previousVersion` =
     the dropped version);
   - the bundle version equals the installed version and its digest differs, or the stored fingerprint differs from
     the bundle key's (a key change re-signs identical files: the digest excludes `signature.json`), or the version
     folder is absent, or the folder's recomputed digest differs from the stored one (changed files) = replaced in place
     (kind `repair`; one folder digest per first-party addon per start);
   - the bundle equals the pending version and its digest while the pending folder is absent or its recomputed digest
     differs from the stored pending digest = the pending version is replaced (for example after a restore without
     first-party folders);
   - a `missing` row = reinstall (7.3 (5)); a `failed` row is repaired only by the previous bullet (a version that
     fails for another reason, store schema or `Configure`, is not re-installed every start);
   - a row with `RemovePending` cannot occur for `snugshelf.*` (item 8); found anyway it is cleared and the bundle
     installs.
   A disabled first-party addon still gets its pending version; it loads when it is enabled again (7.4).
7. **No retry of a failed version (developer):** when a bundled pending version failed (7.4 rollback, also "did not
   complete the start"), its `addon.update_failed` notice message names the content digest; the pre-load step does not
   commit a package whose digest an unacknowledged `addon.update_failed` notice of that addon names. A new image (other
   digest) or acknowledging the notice retries it. While an unacknowledged notice names the digest of the current bundle package, a successful load of the installed
   version keeps it (a successful load of that digest itself clears it) (the D174 rule that a successful load clears `addon.update_failed`
   applies to `snugshelf.*` only when the notice names another digest). So a broken first-party build never alternates
   crash and run.
8. **Disable only (developer):** `snugshelf.*` addons can be enabled and disabled; remove, undo removal and confirm
   answer 409 `addon.first_party` (new core code with inventory line and de/en texts, D173). "Delete data" answers 409
   `addon.first_party` too, except for a **retired** row: `missing` and no bundled file of this start names its id,
   valid or not (developer: retired first-party data can be deleted). `GET /addons` carries `firstParty: true` (required bool,
   additive) for them. The WebUI addon page shows them with the marker "Built-in" / "Eingebaut" (wording per
   `docs/sprache.md`) and without remove, undo and confirm actions; "Delete data" only in that retired case.
9. **No longer bundled (plan):** a `snugshelf.*` row whose id no bundled file names is not loaded: status `missing`,
   reason "The image no longer ships this addon.", folders and data stay (an image that ships it again reinstalls it
   through item 6); a disabled one becomes `missing` too. A row whose id only a skipped (invalid or duplicate) file
   names is not loaded either: status `failed`, reason "The bundled package of this addon is invalid." (notice
   `addon.first_party_invalid`), not retired.
10. **Downgrade below the store schema (plan, known limit):** a lower bundled version whose `storeSchemaVersion` is
    below the stored one is refused as a pending version before its store upgrade (7.4): the installed newer version
    keeps running with `addon.update_failed`, and item 7 stops the retry. An image rollback across an addon store
    upgrade needs a restore, as across a database migration (D50).
11. **Backup (developer):** first-party version folders (`/config/addons/snugshelf.*/`) are left out of the backup
    archive; rows and addon store data stay in it. After a restore the rows point at absent folders and item 6
    reinstalls them from the image (data kept; the reinstalled addon loads in step 8a and runs its restore steps in
    step 9 like any loaded addon). A backup that still contains such folders restores
    them, and item 6 then replaces them when they differ.
12. **Build (developer: ephemeral key per `obj/` folder):** `Snugshelf.Server.csproj` lists first-party addon projects as
    `FirstPartyAddon` items (none in this plan). One target after `Build`, and the publish counterpart reusing it,
    publishes each listed project through the MSBuild task into a per-project folder under `obj/first-party/`, packs it
    with the freshly built server's `addons pack` into `addons/first-party/` of the output (and of the publish
    folder) and writes `first-party-key.pub`. The private key comes from the MSBuild property
    `SnugshelfAddonSigningKeyFile`, read in place and never copied; without it the target uses `obj/first-party-key/`,
    creating the ephemeral signing key there when it is missing (stable until a clean, never committed, never trusted
    by the CI image). The bundle files go only into the server's own output and publish folders, never to referencing
    projects. Two first-party projects with the same addon id fail the build. A test-only property
    `FirstPartyAddonExtra` adds one project for the build test. The Debug OpenAPI export stays byte-identical.
13. **Image and CI (developer: the CI image trusts only the production key):** the `Dockerfile` publish `RUN` mounts the
    BuildKit secret `addon_signing_key` (only there, never in a layer or the build cache export) and passes the property
    only when the secret file exists; the build argument `FIRST_PARTY_KEY_FINGERPRINT`, when set, makes that `RUN` fail
    if the written `first-party-key.pub` has another fingerprint (checked before anything is pushed). `build:image`
    passes the protected CI file variable `SNUGSHELF_ADDON_SIGNING_KEY` as that secret in every build call and, on the
    default branch and on tags, fails when the variable is missing and sets `FIRST_PARTY_KEY_FINGERPRINT` to
    `SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT` (a public value in `.gitlab-ci.yml`). Release tags (`v*`) are protected
    tags, so the variable reaches them. Branch and local builds use their ephemeral key. The developer creates the
    production key with `addons keygen`, stores the private half as the CI variable and protects the tag pattern before
    the merge; the private half never enters the repository.
14. **Fixture (plan):** `tests/Snugshelf.Addons.Fixtures.FirstParty` (id `snugshelf.fixture`, one endpoint `GET ping`
    answering its version as the host loaded it from the manifest, read through the contract; tests may assert the
    version through `GET /addons` instead, `storeSchemaVersion` 1) proves items 3 to 11 in host tests through packages built and signed
    by `TestPackages` with a test key that only the test host's `IFirstPartyBundle` trusts. Variants by manifest
    rewrite at package time (versions 0.9.0, 1.0.0, 1.1.0, store schema 2) and a file `fail-configure` in the package
    that makes `Configure` throw (a version that passes inspection and fails at load, for the rollback tests).

## Out of scope

- The first-party addons themselves (`snugshelf.video`, `snugshelf.youtube`, `snugshelf.tmdb`, `snugshelf.nfo`,
  `snugshelf.arr`, `snugshelf.plex`) and moving any built-in code; the transitional first-party ids stay.
- The legacy `/api/v1` paths and the host-only builder extension (YouTube plan).
- Addon settings forms (wave 3), runtime loading, key rotation tooling beyond `keygen` (a new key is a new image).
- TESTPLAN section 38 items 20 to 23 and the D173 TESTPLAN backlog item.

## Acceptance criteria

- [x] CLI (tests): `addons keygen` writes a pair `PublisherKey.Parse` accepts, prints its fingerprint and refuses an
  existing file with 73; `addons public-key` of that private key writes the same public key; `addons pack` writes a
  package that `AddonPackageReader.ExtractAsync` accepts, whose `AddonSignature.Verify` is `signed` and whose content
  digest equals `AddonContentDigest.FromFolderAsync` of the source; an invalid `addon.json` exits 65 without writing;
  `addons fingerprint` prints `06e3fd8f...2fa9` for the RFC 8032 key 1 SPKI of 7.3.
- [x] `TestPackages` signs through the `src` signing code; the golden digest and signature tests of D174 stay green.
- [x] Bundle reading (tests of `FirstPartyBundle`): empty folder = empty bundle; key only = valid bundle without
  packages; packages without key and an unparsable key (with and without packages) end the start with 78 before
  migrations; a duplicate id and a non-`snugshelf.*` package raise
  `addon.first_party_invalid` and the start continues.
- [x] Install (host tests, both providers): a bundled `snugshelf.fixture` installs, is enabled and loads in the same
  start with audit `AddonInstalled` (source `firstParty`, user null); a second start with the same bundle writes no
  audit row and leaves `AddonState.UpdatedAt` unchanged; an operator `Addons:MaxPackageMiB` of 1 does not refuse a
  larger bundled package.
- [x] Versions (host tests): a higher and a lower bundled version each become pending and load in the same start; a
  bundle equal to the pending version with another digest replaces it; a first-party pending version is never
  `awaitingConfirmation` (list, loader, pre-load); a bundle back at the installed version drops
  the pending one; a disabled first-party addon keeps its pending version until enabled.
- [x] Repair and key change (host tests): the same files re-signed with a second bundle key load at the next start; a
  changed file, a deleted version folder and a deleted pending folder are repaired at the next start; a row without a bundled package becomes
  `missing` with the item 9 reason (also when disabled), a row named only by a duplicate file is `failed` with the
  invalid reason; after a restore without first-party folders the bundled version loads with its data kept and its
  restore steps run.
- [x] Failure (host tests): a pending version with `fail-configure` rolls back to the installed one with
  `addon.update_failed` naming its digest, and the next start with the same bundle does not commit it again (no
  audit row), and neither does the third start (the notice survives the installed version's successful load); after
  acknowledging the notice the next start retries it; a pending version whose start did not complete
  is discarded and not retried; a lower version below the stored store schema leaves the installed version running.
- [x] Separation (host tests): `snugshelf.*` is refused with `addon.id_reserved` from a volume package, a URL and a
  repository even when signed by the bundle key; a key in `AddonPublisherKeys` does not make a `snugshelf.*` row load;
  the bundle key does not make a third-party id load; the existing `LoaderTests` reserved-id case and `UpdateCheckTests`
  are updated to the new rules.
- [x] API (host tests): remove, undo removal and confirm of a `snugshelf.*` addon answer 409 `addon.first_party` with
  de/en texts, no audit row, no state change and no counted password attempt; delete data answers 409 except for a
  retired row, where it runs, and stays 409 when a duplicate bundled file names the id; enable and disable work; `GET /addons` returns `firstParty`;
  `docs/api/openapi.json` and `web/src/api/schema.gen.ts` regenerated and `openapi:breaking` passes without an
  allowlist entry; inventory line and `web-contract.json` updated (`ProblemTextsTests`, `WebContractTests` green).
- [x] WebUI: the "Built-in" marker and no remove, undo or confirm action for a first-party addon, delete data only when
  retired (vitest and `web/e2e/addons.spec.ts` against stubs); `errors.addon.first_party_invalid` (amended after the audit, developer 2026-12-26) and every new string in de
  and en.
- [x] Backup (host test): a backup archive leaves out `/config/addons/snugshelf.*/` and keeps third-party folders,
  rows and store data.
- [x] Build (`tools/verify/first-party-pack.test.mjs`, own temp `obj`/`bin`): a server build with `FirstPartyAddonExtra`
  = the fixture writes a signed package and `first-party-key.pub` into `addons/first-party/` of the build and the
  publish output with the same key; a second keyless build in the same `obj` keeps the key, a clean one creates a new
  one; the test runs in full verify and CI and is skipped with a printed reason under `VERIFY_LEVEL=quick`; with
  `SnugshelfAddonSigningKeyFile` the bundle key is that key's public half; no file under `obj/` or the outputs
  contains the private key bytes of the given key; two projects with one id fail the build; a Debug build leaves
  `docs/api/openapi.json` unchanged.
- [x] Image and CI: `Dockerfile` mounts the secret only in the publish `RUN` and checks `FIRST_PARTY_KEY_FINGERPRINT`;
  `build:image` passes the secret in every build call and requires key and fingerprint on the default branch and on
  tags; `tools/verify/ci-rules.test.mjs` and `dockerfile-cache.test.mjs` cover both and stay green; `glab ci lint`
  passes; the CI job that runs the node test has a timeout above its measured duration (T4 reports the measured
  time of a local run and of a branch pipeline run).
- [x] The developer created the production key with `addons keygen`, stored the private half as protected CI file
  variable `SNUGSHELF_ADDON_SIGNING_KEY`, protected the release tag pattern `v*`, and the fingerprint is committed as
  `SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT` (manual, before the merge).
- [x] D175 in `docs/OPEN_QUESTIONS.md`; ADDONS.md 4.1, 4.2, 4.3, 6.2 (backup), 7 (new 7.5), 8, 9, 10 and 11 as built;
  `docs/DEPLOYMENT.md` (bundle, key, CI variable, protected tags, image check); new `docs/release/TESTPLAN.md`
  section; CLAUDE.md files updated.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the plan branch.

## Post-merge checks

- The origin/main pipeline of the merge commit is green, including `build:image` with the fingerprint check.
- The `:edge` image contains `/app/addons/first-party/first-party-key.pub` with the pinned fingerprint and nothing
  else in that folder; it starts as before (no first-party rows, no new admin notice).

## Open questions

None.
