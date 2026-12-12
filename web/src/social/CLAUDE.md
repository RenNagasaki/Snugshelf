# CLAUDE.md: area `social` (`web/src/social/`)

Cross-cutting rules: `web/CLAUDE.md`.

- **Social (Feedback I, D155 (f)(g)):** `src/social/`: `ItemReviews`, `RecommendButton`/`RecommendDialog` (hidden without a TMDB id and for seasons and episodes), `RecommendationsBlock` (For you) and `LibraryRecommendations` (Regal tab); limits in `model.ts` mirror the server. Server rules: `src/Snugshelf.Data/Social/CLAUDE.md`; E2E `e2e/social.spec.ts`.
