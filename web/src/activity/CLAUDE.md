# CLAUDE.md: Admin-Dashboard `web/src/activity/`

Aus `web/CLAUDE.md` verschoben (D118). Regeln und Bereiche stehen dort.

## Admin-Dashboard (D118)
- `pages/activity.tsx` › `AdminDashboardPage`: laufende Wiedergaben, `activity/ResourceCharts.tsx` (`GET /system/resources` alle 2 s per `refetchInterval`, 300 Plätze, Tabellenansicht in `<details>` erst aufgeklappt gerendert), Transcoding-Stand. Tests `activity/resourceCharts.test.tsx`, `player/panels.test.tsx` (mockt `/system/resources`).
- Diagramm `ui/charts.tsx` (`LineChart`): SVG mit `preserveAspectRatio="none"` und `vector-effect: non-scaling-stroke`, neueste Messung rechts, Legende mit Wert je Linie (neueste oder unter Zeiger/Pfeiltasten), Texte `charts.*` in `common.json`. Farben `--series-1..3` in `ui/charts.css` (blau, orange, türkis, mit dem dataviz-Validator gegen `--surface` beider Modi geprüft; hell unter 3:1, deshalb jeder Wert als Text). Einheiten `formatBytes`/`formatBitRate` in `ui/format.ts` mit SI-Zeichen (Intl schreibt englisch „Mb/s“).
- E2E öffnen Admin-Seiten über `openAdmin(page, '<Link>')` aus `e2e/helpers.ts` (Knopf „Admin“, dann Seitenleiste „Administration“), direkte URLs per `page.goto('admin/…')` gehen weiter.
