# Appearance in the host `Appearance/` (D116)

Moved verbatim from `src/Snugshelf.Server/CLAUDE.md` "Building blocks of the host" (2026-12-12, size budget). Host rules and the other building blocks: `src/Snugshelf.Server/CLAUDE.md`.

- **Appearance (D116):** `Appearance/AppearanceService` (singleton, own DB factory) reads and replaces the single row `Appearance` (fixed ID `Core/Entities/Appearance.SingletonId`, created by migration, never insert anew), vocabulary only from `Core/Appearance/AppearanceValues` (add new keys, never rename, same in `web/src/ui/appearance.ts`). `GET /appearance` anonymous, `PUT` policy `admin`, concurrency conflict -> up to two retries (the last one wins). Tests `IntegrationTests/Appearance/AppearanceTests` (both providers).
