# Notification bell (Feedback I T9, D155)

Server side: `src/Snugshelf.Data/Notifications/CLAUDE.md`.

- `NotificationBell.tsx` sits next to the profile menu (mounted by `routes/root.tsx`): bell `IconButton` with the unread
  badge (`99+` above 99, `model.ts`), panel as a dialog-like disclosure with focus trap; Escape and close return focus to
  the bell, a vanished row moves focus back into the panel. Rows grouped by `model.ts` (episodes of one show per local day,
  aired episodes per air date), mark read (text button), mark all read, delete through the two-step `ConfirmButton` with
  the trash icon (D153). SSE `notification` refetches list and count (`api.ts`, query keys there).
- `account/NotificationPrefsSection.tsx` on `/account`: one switch per kind, `PUT` of the whole `off` list, SSE
  `notification-prefs` updates other devices live.
- Addon kinds (m8-ext): the line is the server `text` (fallback the title), the link goes to the item, else the library, and only when that library is drawable (`model.ts` `libraryTargetLink`, never grouped); preferences list every kind of `kinds` with the `switches` label.
- YouTube videos (`youTubeVideoKind` = `snugshelf.youtube:video`, first-party addon): line and switch label come from the server like every addon kind; the WebUI adds only the `play` icon and the link to `/youtube/$libraryId/watch/$videoId` from `details.videoId` and the target library. Without a `videoId` the entry leads to the library, without a title and text it reads "A title".
- Core kind `feed-entry` (m8-ext-import-feeds): line `notifications.text.feedEntry` with `details.sourceTitle` (without it the title), link like an addon kind (`libraryTargetLink`: the follow's library only when drawable, a feed library is not), never grouped, default bell icon.
- Texts `locales/<lang>/notifications.json` (keys under `notifications`, plus `errors.notification.not_found`).
- Tests `notifications/*.test.ts(x)`, `account/NotificationPrefsSection.test.tsx`, E2E `e2e/notifications.spec.ts` (base
  projects next to onboarding; relies on two seasons arriving on the same local day, so it can fail exactly at midnight).
- Test fakes of `Services.events` need `subscribe` (root and account subscribe once the bell and the section render).
- Recommendation rows carry report and block (`social/ContentActions`, VIEWS.md 8.2); the panel stays open on them (only links close it).
