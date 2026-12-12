# CLAUDE.md: avatars and server logo (`web/src/avatars/`)

Cross-cutting rules: `web/CLAUDE.md`.

- **Avatars and logo (Feedback I, D155, building blocks without an area):** `src/avatars/`: `UserAvatar` (picture or initials, first frame under reduced motion), `ServerLogo` (brand mark replaced by the uploaded logo, also on the sign-in page), `AvatarUpload` + `CropDialog` (10 MiB and type checked before sending, crop 1:1 for users, 1:1 to 4:1 for the logo, shared by `account/AvatarSection` and the appearance page), `StillImage`. Server rules: `src/Snugshelf.Server/Avatars/CLAUDE.md`.
