# CLAUDE.md: Admin dashboard `web/src/activity/`

Moved from `web/CLAUDE.md` (D118). Rules and areas are there.

## Admin dashboard (D118)
- `pages/activity.tsx` > `AdminDashboardPage`: running playbacks, `activity/ResourceCharts.tsx` (`GET /system/resources` every 2 s via `refetchInterval`, 300 slots, table view in `<details>` rendered only once expanded), transcoding state. Tests `activity/resourceCharts.test.tsx`, `player/panels.test.tsx` (mocks `/system/resources`).
- Chart `ui/charts.tsx` (`LineChart`): SVG with `preserveAspectRatio="none"` and `vector-effect: non-scaling-stroke`, newest measurement on the right, legend with the value per line (newest or under pointer/arrow keys), texts `charts.*` in `common.json`. Colors `--series-1..3` in `ui/charts.css` (blue, orange, turquoise, checked with the dataviz validator against `--surface` of both modes; light below 3:1, therefore every value as text). Units `formatBytes`/`formatBitRate` in `ui/format.ts` with SI symbols (Intl writes English "Mb/s").
- E2E open admin pages through `openAdmin(page, '<Link>')` from `e2e/helpers.ts` (button "Admin", then sidebar "Administration"), direct URLs via `page.goto('admin/…')` keep working.
