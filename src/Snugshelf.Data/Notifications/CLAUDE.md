# Notification box (Feedback I T9, D155)

Server side of the notification box. Contracts in `src/Snugshelf.Core/Notifications/NotificationContracts.cs`, client
events `notification` and `notification-prefs` in `src/Snugshelf.Core/Events/NotificationEvents.cs`. Web: `web/src/notifications/CLAUDE.md`.

- **Publish:** `NotificationPublisher` (`INotificationPublisher`) inserts one `UserNotification` per (user, kind, dedupe key); a
  duplicate, a tombstone (`DeletedAt`) or a kind the user switched off (`User.NotificationPrefs`, `NotificationPrefsJson`)
  gives `false` and no event. Parallel publishes of the same key end in one row (unique index). After the commit SSE
  `notification` with `created`.
- **Box API** (`Server/Api/NotificationEndpoints.cs`, user policy): `GET /notifications?before=&limit=` (opaque cursor
  `nextBefore`, unread count), `POST /notifications/{id}/read`, `POST /notifications/read-all`, `DELETE /notifications/{id}`
  (sets the tombstone, a re-publish stays deleted, second delete 404 `notification.not_found`), `GET`/`PUT
  /users/me/notification-prefs` (whole `off` list, unknown kinds 400). Every change sends `notification` or
  `notification-prefs` to the own user only.
- **Visibility:** targets have no FK. `NotificationService` hides rows whose item target the viewer cannot see
  (`VisibleItemsFor`) and Discover targets above the viewer's age rating or hidden by `UnratedPolicy`; hidden rows do not
  count as unread.
- **Details per kind:** `INotificationDetailSource` (`NotificationDetails.cs`) resolves title, image and link per kind
  (request-available, episode-on-shelf, episode-aired here; recommendation from T10, youtube-video from T12: resolved live at read time since D164, `YouTubeVideoDetails`; a video YouTube no longer knows is hidden, a transient failure gives title null and the generic text `labels.text.youtube_video_generic`). A kind
  without a source is listed with its payload strings; a row its source leaves out is hidden but still counted, so the
  owner of a kind deletes the notifications of targets that are gone.
- **Retention:** `NotificationRetentionStep` (housekeeping, order 66): per user the newest 500, nothing older than 90 days.
- **Producers** live in `src/Snugshelf.Metadata/Notifications/`: `NotificationSubscriber` (domain events `ItemsCreated`,
  `RequestBecameAvailable`), `RequestAvailableNotifier` (guests and users without the request right get nothing,
  `RequestRights.MayRequest`; 4K requests dedupe with `:4k`), `EpisodeOnShelfNotifier` (watchers who see the episode
  and had the show on the watchlist before it arrived), job `episode-air-check` (`EpisodeAirCheckJob`, rules in
  `EpisodeAirRules`: window from `ServerSettings.EpisodeAirCheckedThrough` to today in the server time zone, first run
  only records the date, specials skipped, TMDB down fails the job with `metadata.provider_unavailable` and keeps the
  window, without a TMDB key only the date moves) and `EpisodeAirCheckScheduler` (hourly `Task.Delay`, enqueues when the
  date is behind and no job is queued or running). `RequestSync` publishes `RequestBecameAvailable` on `Sent -> Available`
  after its commit.
- **Tests:** `Data.Tests/Notifications/NotificationRulesTests`, `Metadata.Tests/Notifications/EpisodeAirRulesTests`,
  `IntegrationTests/Notifications/` (`NotificationTests`, `EpisodeOnShelfTests`, `RequestAvailableTests`,
  `EpisodeAirCheckTests`), E2E `web/e2e/notifications.spec.ts`.
