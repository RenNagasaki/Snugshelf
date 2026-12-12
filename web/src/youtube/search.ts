/**
 * Search of `/youtube/$libraryId` after the Google sign-in (D155 (i)): `import` = one-time id of the subscription list,
 * `importError` = error code when the sign-in or the list failed.
 */
export interface YouTubeLibrarySearch {
  readonly import?: string | undefined;
  readonly importError?: string | undefined;
}

const text = (value: unknown, max: number) => (typeof value === 'string' && value !== '' && value.length <= max ? value : undefined);

export function parseYouTubeLibrarySearch(search: Record<string, unknown>): YouTubeLibrarySearch {
  const importId = text(search['import'], 200);
  const importError = text(search['importError'], 100);
  return { ...(importId === undefined ? {} : { import: importId }), ...(importError === undefined ? {} : { importError }) };
}
