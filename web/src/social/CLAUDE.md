# CLAUDE.md: area `social` (`web/src/social/`)

Cross-cutting rules: `web/CLAUDE.md`.

- **Social (Feedback I, D155 (f)(g)):** `src/social/`: `ItemReviews`, `RecommendButton`/`RecommendDialog` (hidden without a TMDB id and for seasons and episodes), `RecommendationsBlock` (For you) and `LibraryRecommendations` (Regal tab); limits in `model.ts` mirror the server. Server rules: `src/Snugshelf.Data/Social/CLAUDE.md`; E2E `e2e/social.spec.ts`.
- **Report and block (VIEWS.md 8.2, M8 T4):** `ContentActions` (two `ConfirmButton`s "Melden" and "Person blockieren") on foreign reviews, recommendation cards and recommendation rows of the bell; hooks `useReport`, `useBlockUser`, `useUnblockUser`, `useBlockedUsers` in `api.ts`, every block change and the SSE `user-blocks` (`useUserBlockEvents`) reload blocks, reviews, recommendations and notifications. Blocked list and contact line on `/account`: `account/BlockedUsersSection.tsx`, `account/ContactLine.tsx`; admin contact field in `pages/settings.tsx`.
