/**
 * Für Navigationen, die auf derselben Seite bleiben und nur Suchparameter ändern (Filter, Sortierung, Reiter, Suche,
 * D128): Der Router scrollt sonst bei jeder Navigation nach oben (`resetScroll` ist standardmäßig an).
 */
export const keepScroll = { resetScroll: false } as const;
