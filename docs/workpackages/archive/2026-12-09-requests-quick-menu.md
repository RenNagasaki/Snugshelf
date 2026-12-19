# Requests B: quick request menu

Implementation plan: [2026-12-09-requests-quick-menu](../plans/2026-12-09-requests-quick-menu.md)

## Goal

Requesting a title takes one click in the common case. The request button opens a small menu "Standard", "4K",
"Custom" ("Eigene"); only "Custom" opens the request dialog. Standard, 4K and the dialog's submit send at once, and the
button itself shows what happened: a spinner beside its text while sending, a green check when the title is requested
or waits for approval, a red cross with a short text below it on an error. Today every request goes through the dialog
and its result panel, which is slow on a Discover page full of cards.

## Starting point

- D146: `web/src/requests/RequestButton.tsx` has `CardRequestButton` (Discover card, only while `canOfferRequest`) and
  `ItemRequestAction` (item slot `actions` 25: "Request in 4K" for movies without a 4K version, "Request missing
  seasons" for shows), both a private `DialogButton` that mounts `RequestDialog`.
- `RequestDialog` owns the create mutation (`useCreateRequest`) and replaces the form by `RequestResult` after a
  successful create; server errors show as `ErrorText` inside the form.
- `POST /requests` needs `seasons` for a show (`RequestSeasons.Normalize`: empty or missing -> 400
  `media_request.season_invalid`); the server drops present, requested and held (D148) seasons itself and answers 409
  `media_request.duplicate` or `media_request.already_available` when nothing is left. A movie request needs only
  `kind`, `tmdbId`, `is4K`.
- `GET /discover/{kind}/{tmdbId}` (query key `['discover','title',kind,tmdbId]`) gives availability, seasons and the
  rights with `hasDefaultTarget`/`hasDefault4KTarget`; `model.ts` derives `qualityChoices`, `seasonChoices`,
  `allSeasons` and `validateRequestDraft` from it.
- `ui/disclosure.ts` `useDisclosure` (disclosure, not an ARIA menu: Escape closes and refocuses, a click outside
  closes) is the pattern for small pop-up boxes (guide program details, app shell).
- D148: titles held in Sonarr/Radarr already show `requested`, so the card offers no request for them.

## Scope

- One shared component `RequestButton` (replaces `DialogButton`) used by the Discover card and the item slot. It owns
  the send state; the caller passes kind, TMDB id, title and the qualities it offers.
- Menu (disclosure via `useDisclosure`): "Standard" with the request right, "4K" with the 4K right, "Custom" ("Eigene")
  always. On opening, the title detail loads (the same query as the dialog); once it is there, "4K" disappears without
  a 4K default request target (as in `qualityChoices`) and a blocked quality is disabled with the dialog's
  `qualityBlocked` hint (`not set up yet`, `already on the shelf`, `already requested`). Before the detail arrives the
  entries stay enabled (the server stays authoritative). "Custom" opens `RequestDialog` preset to the first open
  quality.
- Quick send (Standard, 4K): the button reads the title detail through the query cache (`queryClient.query` with the
  shared `queryOptions` factory of `useDiscoverTitle` and a `staleTime` of 30 s, so a detail just loaded for the menu
  is not read again while an invalidated one is), builds the draft (movies: no seasons; shows: `allSeasons` of the quality, i.e. every open season above 0, as
  "All seasons" in the dialog), checks it with `validateRequestDraft` and posts it with the default request target
  (no advanced fields). No API change: a native app composes the same two calls (API-first).
- Dialog submit: `RequestDialog` no longer owns the mutation; a valid submit hands the body to the button and closes;
  the button sends it with the same state display. Local validation errors stay in the dialog. `RequestResult` and the
  texts only it uses are removed.
- Outcome rule (pure, `model.ts`), per quality:
  - created `pending` -> check, "Waiting for approval" ("Wartet auf Freigabe");
  - created `approved`, `sent` (every status but `pending` and `failed`) -> check, "Requested" ("Angefragt");
  - created `failed` (auto-approved, sending failed) -> red cross, text of `errors.<failureCode>`, without a code
    `requests.quick.failed` (also as the default for an unknown failure code);
  - 409 `media_request.duplicate` (server or local check) -> check, "Already requested" ("Schon angefragt");
  - 409 `media_request.already_available` (server or local check) -> check, "Already on your shelf";
  - every other API code (quota, no target, forbidden, season invalid, *arr errors, TMDB down, also from the detail
    load before the POST) and network errors -> red cross with the text `useErrorText` gives for the error object
    (unknown code -> `errors.generic` with the status, network -> `errors.network`). The outcome therefore carries a
    discriminated reason: `failed` (with the optional failure code), `local` (a code of the local check) or `error`
    (the error object).
  - A local check that blocks (for example a show whose open seasons exceed the remaining quota) posts nothing and
    shows its outcome; the quota text stays as it is, "Custom" lets the user pick fewer seasons.
  - 4K outcomes name the quality ("Requested in 4K" and so on), like the availability badges.
- Button states: idle (text "Request"), sending (from the click until the POST answers, including the detail load:
  spinner beside the text, `aria-busy`, `aria-disabled="true"` with clicks ignored (not the native `disabled`, so
  the focus stays on the button), so a second send cannot start), done (check + state text), error
  (cross + text "Request", error line below with `role="alert"`). After done or error the button stays mounted while
  the page lives, even when the card's availability no longer offers a request; a click opens the menu again with
  what is still open. While an outcome exists the button observes the title detail (so the invalidation after the
  send refetches it); when that detail leaves no open quality, the done button is `aria-disabled` the same way.
  The wrappers (card, item slot) keep only the fixed checks (a TMDB id, a movie or show, the user's rights) and pass the
  offered qualities; whether something is still offered is decided inside the button, so a refreshed card never
  unmounts a button that holds an outcome. A new send replaces the
  previous outcome. A card unmounted during a send loses the outcome; the request itself completes and the refreshed
  card shows its badge.
- Accessibility: the button's accessible name is its visible text plus the title in a visually hidden span
  ("Request The Matrix", "Requested The Matrix", "Waiting for approval The Matrix"), so the state is part of the name
  (WCAG 2.5.3); a visually hidden `role="status"` region beside the button (always mounted, only its text changes) announces a done outcome; choosing a menu entry closes the
  menu and returns the focus to the button.
- Every create refreshes the request and Discover queries also after an error (`onSettled`), so a 409 brings the card
  up to date too.
- Item slot: one request button instead of the two dialog buttons. Offered: movies "Standard" with the right when no
  standard version is local, "4K" with the 4K right when no 4K version is local; shows both by right (seasons may be
  missing, the detail refines). No button when nothing is offered.
- Strings de and en per `docs/sprache.md` (Anfrage, Freigabe, Regal imagery; no "download"); CSS in `requests.css`
  (spinner as a CSS animation with a static fallback under `prefers-reduced-motion`, check in `--ok`, cross in
  `--danger`, cross as a new `iconPaths.cross` in `ui/icons.tsx`); the menu box is positioned against a relative
  wrapper of the button with a z-index above the next grid row; no inline styles, no `window.confirm`. The glossary of
  `docs/sprache.md` gets "Eigene (Anfrage)" / "Custom".
- Docs: `docs/features/REQUESTS.md` (intro and request flow step 3 reworded for the single item page button; new
  quick request subsection: client composition, the outcome rule),
  `web/src/requests/CLAUDE.md`, a TESTPLAN section for what goes live, roadmap tick. Design canvas screens Discover,
  RequestDialog, Movie and Series follow the app in the same message as the UI change.

## Out of scope

- Server-side request logic, API or OpenAPI changes (a "seasons missing = all" rule was rejected, decision of
  2026-12-09).
- Backlog packages C to G (Discover detail page, navigation, backdrop, random row, icon buttons), the jellyfin-ffmpeg
  cache item, backlog flakes, splitting `web/CLAUDE.md`.
- The admin queue, "Meine Anfragen" and the approval dialog (unchanged).
- Native apps (D147 stays a rule for them; nothing here changes what the API returns).

## Acceptance criteria

- [x] The Discover card's request button opens a menu with "Standard", "4K" (only with the 4K right and, once the
      detail is loaded, a 4K default request target) and "Custom"; Escape closes it and returns the focus to the
      button, a click outside closes it (test).
- [x] "Standard" on a movie posts exactly `{ kind: 'movie', tmdbId, is4K: false }`; "4K" on a show posts `is4K: true`
      and the open seasons above 0 of that quality from the title detail (test, recorded request body).
- [x] From the click until the POST answers (detail load included) the button shows the spinner beside its text and
      is busy and `aria-disabled` while keeping the focus; a created `pending` request shows the check and "Waiting for approval", a created `sent`
      one the check and "Requested"; the accessible name carries the state and a status region announces it (test with
      held fake responses).
- [x] A failed detail load (503 `metadata.provider_unavailable`) and a local quota block show the red cross with
      their error text and post nothing (test, recorded calls).
- [x] A 409 `media_request.duplicate` shows the check and "Already requested", a 409
      `media_request.already_available` the check and "Already on your shelf"; neither shows an alert (test).
- [x] A 409 `media_request.quota_exceeded`, a created `failed` request with and without `failureCode` and a network
      error show the red cross and, in a line below the button with `role="alert"`, the quota text, the failure code's
      text, `requests.quick.failed` and `errors.network` (test).
- [x] After a success the button stays visible when the refreshed availability no longer offers a request, and a
      click opens the menu with the requested quality disabled (test).
- [x] "Custom" opens the dialog; its submit closes the dialog and the button shows the outcome; a local validation
      error keeps the dialog open (test).
- [x] The item slot shows one request button: a movie with only a standard version offers "4K" and "Custom" but not
      "Standard"; a show offers all three by right; a 4K movie without the standard right, a guest or an item without a
      TMDB id shows none (test).
- [x] Model tests for the outcome rule cover every branch listed in the scope with the concrete state and text key.
- [x] Every new string exists in de and en (`i18n.test.ts`); `grep -rn "requests\.result\.\|requests\.itemActions\."
      web/src` finds nothing and both locales no longer hold those keys; `grep -rn --include=*.tsx --include=*.ts
      "style=\|window\.confirm" web/src/requests web/src/discover/DiscoverCard.tsx` finds nothing.
- [x] `docs/features/REQUESTS.md`, `web/src/requests/CLAUDE.md` and a new TESTPLAN section describe the quick request;
      the roadmap task is ticked.
- [x] Design canvas screens Discover, RequestDialog, Movie and Series show the menu and the button states;
      `design-cli synced` recorded.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` for exactly the final tree.

## Post-merge checks

- After the developer's push: the origin/main pipeline is green (`test:web`, `e2e`, `publish:edge`).

## Open questions

None.
