import type { RouterHistory } from '@tanstack/react-router';

/**
 * Whether the history entry before the current one belongs to the app (D155 (9)). The router's browser history numbers
 * the entries it creates (`__TSR_index`, kept across reloads); a page opened from another site or in a new tab starts at
 * 0. Never `document.referrer`: it names the previous document, not the previous screen of this app.
 */
export function previousEntryInApp(history: RouterHistory): boolean {
  return history.canGoBack();
}
