# CLAUDE.md: WebUI, devices area

Area detail of `devices` (M5, plan `m5-devices`, D138 decisions 6, 7 and 9), moved out of `web/CLAUDE.md` (size budget). Cross-cutting rules there.

## Routes and texts
- `routes/devices.tsx`: `/devices` (own devices and API keys, settings sidebar 20, D150), `/link?code=` (approve or deny a device code, no nav entry: the device shows the link), `/admin/devices` (all devices with user filter and revoke, nav admin 25). Pages in `pages/devices.tsx` (+ `devices.css`, test `devices.test.tsx`).
- Texts `locales/<lang>/devices.json` with `errors.apikey.*` and `errors.device.*`; the `errors.auth.*` of the device codes are in `auth.json`. Terms per `docs/sprache.md` (`API-Schlüssel` / API key, `Gerät verbinden` / Link device, `widerrufen` / revoke).

## Building blocks (`src/devices/`)
- `api.ts`: schema types and query keys `deviceKeys`; every change invalidates the prefix `devices`, because keys and devices belong together (deleting a key revokes its device).
- Revoke and delete use the shared two-step `ui/ConfirmButton` (also the Live TV channel editor); labels come from `devices.json`.
- Revoking the calling device (`current`) signs out like the logout of the profile menu and goes to `/login`.
- A created key is shown once (the server answers it only on `POST`, `no-store`).
- `/link` looks up the user code first (name, platform, app version, IP), warns to approve only a sign-in started on one's own device (RFC 8628 5.4), then approve or deny.
- IPTV (`m6-iptv`): the created-key panel also shows "Channel list (M3U)" and "Guide (XMLTV)" `CopyField`s plus a hint (one key per simultaneous app, URLs as secret as the key). URLs from `iptvUrls.ts` (`iptvUrls(origin, baseUrl, key)`, hook `useIptvUrls(key)`): `window.location.origin` + `AppServices.baseUrl` + `/api/v1/iptv/channels.m3u|guide.xml?api_key=<encodeURIComponent(key)>`, built client-side (the server routes are not called here).

## Sign-in return target
- `RequireAuth` (`src/app/guards.tsx`) passes path and search of the page as `redirect` to `/login`; the login route and `LoginPage` follow it only through `returnTarget`: an in-app path that starts with `/` and not with `//` or `/\` (browsers read those as another host, open redirect), else home.
- `RequireAuth` builds `redirect` from `useMatch({ strict: false })`, not from `useLocation`: while the sign-in loads, the latest location is already `/login`, and taking it would nest `redirect` into itself on every render (endless redirect nesting).
- Tests: `app/guards.test.tsx`, `pages/auth.test.tsx`.
