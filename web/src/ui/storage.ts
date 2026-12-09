/** `localStorage` of the browser, `null` outside one (tests, server rendering). */
export function browserStorage(): Storage | null {
  return typeof localStorage === 'undefined' ? null : localStorage;
}
