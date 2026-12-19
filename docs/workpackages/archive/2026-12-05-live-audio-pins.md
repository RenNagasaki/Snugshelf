# Live TV: audio track pins per channel and item

Implementation plan: [2026-12-05-live-audio-pins](../plans/2026-12-05-live-audio-pins.md)

## Goal

A channel editor (admin or channel owner) can fix which audio track an item plays on that channel. Case that
triggered it: a movie with two German tracks (the original dub and a comedy dub); the channel rule
(`Channel.AudioLanguage`, default flag first, then lowest index) always plays the same one and nobody can choose.
The pin belongs to (channel, item), not to a schedule entry, so it holds whatever source delivers the item: a single
movie or episode entry, a season, a show, a playlist, a clip as filler, and later collections. Viewers still get no
track choice in the live player (D141 (5) stays for viewers); the choice is the editor's and applies to everyone on
the channel, in both playback modes, so the shared live HLS stream stays one stream per channel and profile.

## Starting point

- Track rules: `ChannelTracks.Audio`/`Subtitle` (live HLS, `Streaming/LiveTv/Runs/Plan/ChannelTracks.cs`, used by
  `ProgramCommand.Build` (line 84) and `ChannelRunSources.SourceAsync` (line 116, merged WebVTT of multi-part
  versions)) and `StitchRules.ChannelTracks`/`ChannelAudio` (client stitching, `Streaming/LiveTv/Stitch/StitchRules.cs`,
  used by `DecideFlow.WithChannelTracks`). Both implement the same audio tie-break twice. A track named in a stitch
  `decide` request already wins over the channel rule.
- `MediaStream` rows are deleted and recreated on every rescan of a file (`LibraryScanner`), so a stream `Id` is not
  a stable reference; `Index`, `Language`, `Title`, `Channels` are.
- Live HLS reads program rows and items when a program process starts (`LeadSeconds` before the program); stitching
  decides the next program as a preload `preloadLeadSeconds` before its start; shift streams read their sources when
  they start.
- Channel writes: `LiveTvChannelService` (`Streaming/LiveTv/Schedule/Api/`) with `Gate(viewer, row, edit: true)`
  (admin or owner, else 403 `channel.edit_forbidden`, invisible channel 404 `channel.not_found`), lock
  `channel:{id}` (`JobLockKeys.Channel`), events through `ChannelEvents.Updated` with `ChannelAudienceLoader`; the
  guide title is `FillerRules.DefaultTitle`.
- Item tables follow the purge/merge participant contract (`Data/LiveTv/LiveTvParticipants.cs`); user deletion lists
  every table reachable from `User` in `LiveTvUserDeletionStep.Tables`.
- The M6 wave freezes (LIVE_TV "Frozen" row, `Runs/CLAUDE.md` "Core is frozen for M6", `Schedule/CLAUDE.md` pitfall
  on Core contracts and `SnugshelfDbContext`) ended with the M6 acceptance (ROADMAP M6, 2026-12-04). This plan changes
  Core, `SnugshelfDbContext` and `ChannelEndpoints.cs` under D143 and rewrites those stale lines.

## Scope

1. **Model:** new table `ChannelAudioPin` (`ChannelId`, `ItemId`, `StreamIndex` int, `Language?` (max 35, stored
   normalized through `PlaybackLanguages.Normalize`), `Title?` (max 300, trimmed, empty -> null), `Channels?` int,
   `CreatedAt`, `UpdatedAt`), unique (`ChannelId`, `ItemId`), index `ItemId`, FKs `ChannelId` CASCADE, `ItemId`
   CASCADE; migration `AddChannelAudioPins` for both providers via `tools/add-migration.sh`. At most 1000 pins per
   channel (the list has no paging). Pins of items that left the schedule stay until removed (listed, removable;
   D143).
2. **Participants and deletion:** purge deletes the pins of purged items; merge first deletes source pins whose
   channel already pins the target, then repoints the rest (pattern of the clip tags), counter `livetv.audioPins`;
   a new helper `LiveTvRows.ChannelsPinningAsync` adds the channels that pin one of the items to `LockKeysAsync` of
   merge and purge (only to the locks; `ChannelsOfItemsAsync` stays unchanged, so a pin never triggers a rebuild).
   Channel deletion and user deletion remove pins by cascade; `ChannelAudioPin` joins `LiveTvUserDeletionStep.Tables`.
   The channel export (`ChannelExportParts`) includes the pins (item id, stream index, language, title, channels).
3. **Resolution rule (one pure function in Core, used by both modes):** candidates are the embedded audio streams
   (`ExternalPath` null) of the primary file of the version that plays (live HLS: the program's version, else the
   default; stitching: request, program, default as today):
   1. a track named in a stitch `decide` request wins (unchanged);
   2. else the pin of (channel, item): the stream with `Index == StreamIndex` when its language, title and channels
      equal the pin's (null equals null); else the one stream that equals the pin in language, title and channels,
      only when exactly one does; else the pin is ignored;
   3. else the channel rule (unchanged).
   The subtitle rule follows the chosen audio as today, at both live HLS call sites. `ChannelTracks.Audio` and
   `StitchRules.ChannelAudio` delegate to this function, so the tie-break exists once.
4. **API** (tag `livetv`, in `LiveTvChannelService`, every route through `Gate(edit: true)`: 403
   `channel.edit_forbidden`, 404 `channel.not_found`):
   - `GET /channels/{id}/audio-pins` -> `ChannelAudioPinList` with `items`: `itemId`, `title` (guide title rule;
     null when the caller cannot see the item or it is removed, then `hidden: true`), `streamIndex`, `language`,
     `title` of the track (`trackTitle`), `channels`, `matched` (the pin resolves on every non-removed playable
     version of the item; null for a hidden item). Reads through `VisibleItemsFor(viewer)`; no new direct item reader.
   - `GET /channels/{id}/audio-pins/{itemId}?mediaVersionId=` -> `ChannelAudioTracks`: item title, `versions` (`id`, `isDefault`, `width`, `height`,
     `runtimeTicks` of each playable version; the WebUI builds the label), the embedded audio tracks of the requested version (default when omitted):
     `index`, `language`, `title`, `channels`, `codec`, `isDefault`; `pinnedIndex?` (the pin resolved on that
     version), `ruleIndex?` (what the channel rule picks without a pin). An item the caller cannot see, removed, not
     playable or without media: 404 `item.not_found`. An item without audio: empty `tracks`.
   - `PUT /channels/{id}/audio-pins/{itemId}` body `{ streamIndex, mediaVersionId? }`: copies language, title,
     channels from that embedded audio stream of the given (default) version; item as for GET -> 404 `item.not_found`; missing body or no
     such stream -> 400 `request.invalid` field `streamIndex`; the 1001st pin -> 409 `channel.audio_pins_full`. Runs under
     `channel:{id}`, count and upsert in one transaction. 200 with the `ChannelAudioTracks` body on create and update;
     a second identical PUT leaves one row with unchanged values.
   - `DELETE /channels/{id}/audio-pins/{itemId}` -> 204 (also when there was none), under `channel:{id}`.
   - A PUT or DELETE that changed a row raises `ChannelEvents.Updated` (change `updated`, audience unchanged). Pin
     edits are single clicks, so the refetch on viewers is accepted (D143).
5. **Effect timing:** a pin applies to programs whose live HLS process or stitch preload starts after the save
   (live HLS: `LeadSeconds` before the program; stitching: `preloadLeadSeconds` before it, and every tune-in without
   `sessionId`). A running program keeps its audio, a stitch re-decide with `sessionId` keeps its track (D133). Shift
   streams use the pins at their start. No run restart. The UI says "applies from one of the next programs".
6. **WebUI, schedule editor** (`/livetv/channels/$id/schedule`): section "Audio tracks" (German "Audiospuren",
   term "Audiospur" as in `player.json`, added to `docs/sprache.md`) below the blocks: list of pins (item title or
   "hidden item", track label, a warning when `matched` is false, remove button), "Add" with one picker over movies
   and episodes (`useSourceSearch`) and clips (`useClips({ q })`), then a version select (only with more than one
   version) and a track select from `GET .../audio-pins/{itemId}` with the rule's track marked; "no audio track" and
   no save for an item without audio. Saves immediately per row (not part of the schedule PUT and its version freeze).
7. **WebUI, live player programs list:** only when `ChannelSummary.canEdit`, each program with an item gets an
   "Audio track" button (new optional `QueueEntry.action`, rendered after `meta`, never inside the pick target; the
   normal player passes none) opening a dialog with the same track picker (pinned and rule track marked, option
   "Channel rule" = DELETE); page view (card) and inside the stage in window and fullscreen view; focus returns to the
   button on close. Viewers without the edit right see no button.
8. **Docs:** LIVE_TV (data model row, API rows, track rules of both modes, unified player note, frozen row ended),
   DATA_MODEL row, ARCHITECTURE section 7 cascade list, decision D143 in OPEN_QUESTIONS (amends D141 (5)), TESTPLAN
   new section 12, openapi, unit CLAUDE.md files, ROADMAP Backlog item ticked.

## Out of scope

- A track choice for viewers in the live player (D141 (5) stays).
- Subtitle pins (the channel subtitle rule stays as is).
- Pins per show or season (one pin per item).
- Applying a pin to the running program (restart of a live HLS process or re-decide of a stitch program).
- Pins in the normal player or as an item default outside Live TV.
- Automatic cleanup of pins of items that left the schedule.
- Collections as a schedule source (they do not exist yet; pins are per item, so they need no change).

## Acceptance criteria

- [x] Core tests of the rule: pinned index with equal language, title, channels; index moved -> the one equal
      stream; two equal untitled same-language streams with a moved index -> pin ignored; no match -> channel rule;
      no rule -> default flag, else lowest index.
- [x] Streaming tests: a request-named track wins over a pin; a `Forced` subtitle follows the pinned track's
      language; the `ProgramCommand` filter graph takes `[0:<pinned index>]`; a multi-part version with forced
      embedded text subtitles in two languages and a pin on the second audio builds the merged WebVTT of the pinned
      language and `ProgramCommand.Build` does not throw.
- [x] Live HLS engine test (real FFmpeg, both providers): a two-track source (440 Hz and 1000 Hz) with a pin on the
      1000 Hz track plays that track (bandpass RMS of 1000 Hz at least 20 dB above 440 Hz in the decoded output).
- [x] Client stitching (both providers): a channel `decide` of a pinned movie returns the pinned `audioStreamId`, also
      when the movie comes through a playlist entry; a re-decide with `sessionId` after a new pin keeps the old track.
- [x] API (both providers): GET/PUT/DELETE with exact bodies, PUT twice idempotent, 403 for a non-editor, 404 for an
      invisible item, 400 for a missing index, 1000 pins ok and the 1001st 409, a hidden item listed without title and
      deletable, event `channel` `updated` after PUT and DELETE; `LiveTvApiTests` route table and
      `UserDeletionTableTests` green.
- [x] Participants (both providers): purge removes the item's pins; merge repoints a pin, drops the source pin on a
      target conflict and locks a channel that only pins the item; a purge of a pinned item locks that channel and
      does not rebuild it; channel deletion removes its pins; the channel
      export contains them.
- [x] Migration `AddChannelAudioPins` exists for both providers and the migrations check is green.
- [x] Vitest: schedule editor section (list, add with movie, episode and clip, version select, remove, unmatched and
      hidden rows, no-audio item, error texts) and programs list (button only with `canEdit`, dialog PUT and DELETE,
      dialog inside the stage overlay); the normal player queue renders unchanged.
- [x] E2E written (`livetv-web.spec.ts`, runs in CI only; its green run is a post-merge check): the admin pins the second track of `Two Audio Probe` on channel 7000 + offset and
      sees it after a reload; a non-admin viewer of a public channel 7001 + offset sees no "Audio track" button in the
      programs list.
- [x] Every new string in every locale; web contract fixture updated for `channel.audio_pins_full`.
- [x] Docs updated as in Scope 8, D143 written, stale freeze lines rewritten; `openapi.json` exported and
      `npm run api:check` green.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final tree; backlog item ticked.

## Post-merge checks

- The origin/main pipeline after the developer's push is green (incl. the live TV E2E specs, the engine tests,
  `LiveTvApiTests` and `UserDeletionTableTests`).
- By hand on `:edge` (TESTPLAN section 12): the movie with two German tracks plays the pinned comedy dub on a live HLS
  channel and on a client stitching channel from one of the next programs on.

## Open questions

None.
