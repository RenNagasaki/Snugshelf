# CLAUDE.md: ETags on image lists and image signing

Moved verbatim from `src/Snugshelf.Server/Api/CLAUDE.md` (2026-12-13, size budget).

## Rule and table (D157 (6), (7))
Every JSON `GET` whose answer carries a signed image URL (item images, TMDB pass-through images, avatars, channel logos, preview frames; D17) answers through `Http/ImageEtag` (`OkOrNotModified`, or `Cached` when the handler can also answer a problem): `ETag` over the JSON, `Cache-Control: private, no-cache`, 304 on a match, OpenAPI `Produces(304)`. The URLs carry window, `kid` and a MAC over the `TokenGeneration`, so the `ETag` moves with them. Write answers (`POST`/`PUT`/`PATCH`) stay plain 200.

| Route (`GET`) | File | ETag |
|---|---|---|
| `/items`, `/items/{id}`, `/items/{id}/children` | `ItemEndpoints` | yes (`/items` and children with `Snugshelf-Sync-Point`) |
| `/items/{id}/extras`, `/items/{id}/match/candidates`, `/items/{id}/previews`, `/libraries/{id}/unmatched` | `ItemEndpoints` | yes |
| `/home` | `HomeEndpoints` | yes; random carousel matches only for the same `seed` |
| `/search` | `SearchEndpoints` | yes |
| `/people/{id}`, `/people/{id}/titles` | `PersonEndpoints` | yes |
| `/users/me/history` | `HistoryEndpoints` | yes |
| `/surprise` | `SurpriseEndpoints` | yes; matches only for the same `seed`, 204 stays 204 without `ETag` |
| `/libraries/{id}/collections`, `/libraries/{id}/people`, `/collections/{id}` | `CollectionEndpoints` | yes |
| `/playlists/{id}` | `PlaylistEndpoints` | yes |
| `/admin/content` | `AdminContentEndpoints` | yes |
| `/users/me`, `/users`, `/users/{id}` (`avatarUrl`) | `UserEndpoints` | yes |
| `/discover`, `/discover/{kind}/{tmdbId}`, `/discover/{kind}/{tmdbId}/details`, `/discover/watchlist` | `DiscoverEndpoints` | yes |
| `/requests`, `/requests/{id}` | `RequestEndpoints` | yes |
| `/items/{id}/reviews` | `ReviewEndpoints` | yes |
| `/recommendations/recipients`, `/recommendations` | `RecommendationEndpoints` | yes |
| `/channels`, `/channels/{id}` | `ChannelEndpoints` | yes |
| `/guide` | `GuideEndpoints` | yes |
| `/iptv/channels.m3u`, `/iptv/guide.xml` | `IptvEndpoints` | exception: not JSON (M3U, XMLTV), `private, no-store`, logo URLs carry the IPTV key, not an image token |

- `no-store` exception: no JSON `GET` with `no-store` carries an image URL today (`/livetv/users` is `private, no-store` and has none); a future one goes into the table as an exception with its reason.
- Checked and not in the table (no signed image URL): cleanup candidates, keeps and trash, notifications, `GET /playlists`, `/items/ids` (has an `ETag` anyway), `/appearance` (logo URL unsigned and versioned), YouTube (thumbnails are YouTube URLs), `/subtitles/{id}/info` (session token, no image).
- Test `IntegrationTests/Etags/ImageEtagCoverageTests` (both providers): per row 200 with `ETag`, the header and a signed URL, 304 with `If-None-Match`, 200 with another `ETag` after the fake clock crosses the window; a guard test computes from the runtime OpenAPI document every `GET` whose 200 schema reaches a signed-URL property (list `SignedImageProperties`) and demands exactly the rows. A new schema with a signed image URL: add its property there.
- `POST /images/sign` (`Metadata/Images/ImageService.SignAsync`): `SignedImage.expiresAt` = `ReadImageToken` of the token just signed (end of window N+1); more than `ImageService.MaxSignIds` (500) distinct ids answer 400 `request.invalid` in `ItemEndpoints` before any DB access (`ImageService.TooManyToSign`; `SignAsync` throws on such a list, no silent cut), the OpenAPI description names the limit and the expiry. Test `Metadata/ImageSignTests`.
