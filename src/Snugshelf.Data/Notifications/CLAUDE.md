# Notification box (Feedback I T9, D155)

Server side of the notification box. Contracts in `src/Snugshelf.Core/Notifications/NotificationContracts.cs`, client
events `notification` and `notification-prefs` in `src/Snugshelf.Core/Events/NotificationEvents.cs`. Web: `web/src/notifications/CLAUDE.md`.

- **Kinds (D168):** `INotificationKinds` (Core) is the registry: `NotificationKinds.Core` (recommendation, request-available,
  episode-on-shelf, episode-aired, feed-entry, youtube-video) then `<addonId>:<name>` of the addons `IAddonAvailability` counts for
  `notificationKinds`, by addon id and registration order (`Server/Addons/Registries/AddonNotificationKinds`, asked per
  call, so a disabled addon's kinds drop out and come back without a restart). `CoreNotificationKinds` is the `TryAdd`
  default; `AddAddonNotificationKinds()` replaces it. `UserNotification.Kind` up to 200 characters (migration `WiderAddonKeys`).
- **Publish:** `NotificationPublisher` (`INotificationPublisher`) refuses a kind outside the registry
  (`InvalidOperationException`) and inserts one `UserNotification` per (user, kind, dedupe key); a duplicate, a tombstone
  (`DeletedAt`) or a kind the user switched off (`User.NotificationPrefs`, `NotificationPrefsJson`) gives `false` and no
  event. Addons publish through `IAddonNotifications` (`Server/Addons/Hosting/AddonNotifications`, kind prefixed with the addon id). Parallel publishes of the same key end in one row (unique index). After the commit SSE
  `notification` with `created`.
- **Box API** (`Server/Api/NotificationEndpoints.cs`, user policy): `GET /notifications?before=&limit=` (opaque cursor
  `nextBefore`, unread count, per entry `text` = the line in the request language from `INotificationLines`), `POST /notifications/{id}/read`, `POST /notifications/read-all`, `DELETE /notifications/{id}`
  (sets the tombstone, a re-publish stays deleted, second delete 404 `notification.not_found`), `GET`/`PUT
  /users/me/notification-prefs` (whole `off` list of registered kinds, other kinds 400; `switches` = kind, label, on). Every change sends `notification` or
  `notification-prefs` to the own user only.
- **Unregistered kinds (D168 (9)):** rows of a kind outside the registry are neither listed nor counted; their stored
  switches stay (`NotificationPrefsJson.Stored` keeps every stored kind, `SetPrefsAsync` merges them back), so both
  reappear when the addon is back. The export writes every stored kind.
- **Visibility:** targets have no FK. `NotificationService` hides rows whose item target the viewer cannot see
  (`VisibleItemsFor`) and Discover targets above the viewer's age rating or hidden by `UnratedPolicy`; hidden rows do not
  count as unread.
- **Details per kind:** `INotificationDetailSource` (`NotificationDetails.cs`) resolves title, image and link per kind
  (request-available, episode-on-shelf, episode-aired here; recommendation from T10, youtube-video from T12: resolved live at read time since D164, `YouTubeVideoDetails`; a video YouTube no longer knows is hidden, a transient failure gives title null and the generic text `labels.text.youtube_video_generic`; feed-entry from `Integrations/Feeds/Fetch/FeedEntryDetails`: title = entry title, details `entryId`, `sourceTitle`, `thumbUrl` when set, a gone or unavailable entry hidden). A kind
  without a source is listed with its payload strings; addon kinds go through `INotificationKindDetails` with the request
  language (the addon's `IAddonNotificationDetails` inside `AddonFailureGuard`; a failure lists the rows without details); a row its source leaves out is hidden but still counted, so the
  owner of a kind deletes the notifications of targets that are gone.
- **Retention:** `NotificationRetentionStep` (housekeeping, order 66): per user the newest 500, nothing older than 90 days.
  `feed-retention` (order 63) deletes `feed-entry` rows whose entry is gone (they would count as unread while hidden).
- **Producers** live in `src/Snugshelf.Metadata/Notifications/`: `NotificationSubscriber` (domain events `ItemsCreated`,
  `RequestBecameAvailable`), `RequestAvailableNotifier` (guests and users without the request right get nothing,
  `RequestRights.MayRequest`; 4K requests dedupe with `:4k`), `EpisodeOnShelfNotifier` (watchers who see the episode
  and had the show on the watchlist before it arrived), job `episode-air-check` (`EpisodeAirCheckJob`, rules in
  `EpisodeAirRules`: window from `ServerSettings.EpisodeAirCheckedThrough` to today in the server time zone, first run
  only records the date, specials skipped; D169 (11): watchers per catalogue id of every registered catalogue provider,
  aired entries from `ICatalogueProvider.GetAiredEpisodesAsync`, dedupe `aired:<key>:<s>x<e>` with payload `tmdbId` for
  TMDB titles and `aired:<provider>:<key>:<s>x<e>` with `catalogueId` for others; a provider outage fails the job with
  `metadata.provider_unavailable` and keeps the window, without any active catalogue provider only the date moves,
  counter `catalogue-missing`) and `EpisodeAirCheckScheduler` (hourly `Task.Delay`, enqueues when the
  date is behind and no job is queued or running). Job `feed-fetch` (`Integrations/Feeds/Fetch/FeedFetchJob`, plan
  `m8-ext-import-feeds` decision 8): one `feed-entry` per (user, new entry), dedupe `feed-entry:<entryId>`, payload
  `entryId`, target the earliest qualifying follow's library, for enabled followers whose non-admin view
  (`GetViewerAsync(allowAdmin: false)`) has that library, published after the follow and within 7 days (`FeedFetchRules`). `RequestSync` publishes `RequestBecameAvailable` on `Sent -> Available`
  after its commit.
- **Texts:** `Server/Localization/NotificationTexts` (`INotificationTexts`: `Label` for the switches, `Line` for `text`;
  core kinds from the server texts, addon kinds from the addon's `notificationKinds.<name>` (else the kind) and its own line).
- **Tests:** `Data.Tests/Notifications/NotificationRulesTests`, `Metadata.Tests/Notifications/EpisodeAirRulesTests`,
  `Server.Tests/Localization/NotificationTextsTests`, `IntegrationTests/Notifications/` (`NotificationTests`,
  `EpisodeOnShelfTests`, `RequestAvailableTests`, `EpisodeAirCheckTests`), `IntegrationTests/Feeds/FeedFetchTests`, `IntegrationTests/Addons/AddonNotificationTests`,
  `IntegrationTests/Database/WiderAddonKeysTests`, E2E `web/e2e/notifications.spec.ts`.

## Notification kind registry (Core)

Moved verbatim from `src/Snugshelf.Core/CLAUDE.md` (2026-12-21, size budget).

- **Notification kind registry (D168 (9)):** `Notifications/NotificationContracts.cs` `INotificationKinds` is the list of valid kinds: `NotificationKinds.Core` first, then `<addonId>:<name>` of available addons (host `AddonNotificationKinds`, asked per call). `NotificationKinds.Core` is read only by the registries (`ArchitectureTests/RegistrySourceScans`); a kind outside the registry is refused by the publisher, hidden from list and unread count, kept in stored prefs (`NotificationPrefsJson.Stored`). Client event `addons-changed` (`Events/IClientEvent.cs`, every signed-in user) after `setAddonEnabled`.
