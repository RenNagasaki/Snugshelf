# CLAUDE.md: WebUI, Benutzerstatus

Wörtlich aus `web/CLAUDE.md` verschoben (2026-11-23, Größenbudget). Querschnitt dort.

## Benutzerstatus (M2 Welle 1, Plan `m2-state`)
- Bereich `item-state` nur über Slots (`routes/item-state.tsx`: `actions` order 10 mit `ItemStateActions`, `cardActions` order 10 mit `CardStateActions`), Bausteine in `src/item-state/`. `useSetItemState` (`state.ts`): vermuteter Stand per `applyUserState` sofort, Antwort des Servers übernommen, bei Fehler zurück. Serie/Staffel gelten als gesehen bei `unwatchedCount === 0`. Sterne ↔ `rating` in 20er-Schritten (`starsToRating`/`ratingToStars`).
- Admin-Seite „Users“: Spalte Altersfreigabe (`maxAge` per `PATCH /users/{id}`, keine Grenze = `clearMaxAge: true`, weil `null` „unverändert“ heißt; `unratedPolicy` `show`/`hide`), für Admins ausgegraut mit Hinweis, `maxAge` auch beim Einladen (nur Rolle User).
- E2E `e2e/item-state.spec.ts` braucht Bibliothek und `bob` aus `admin.spec.ts` und läuft nur in Projekten `<lauf>-items` (Abhängigkeit `<lauf>-admin`), sonst überspringt sie sich. Die API-Abfragen des Tests nehmen das Bearer-Token aus einem Request der WebUI.
