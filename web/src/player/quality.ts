/** Wie `MaxQualities` im Server (keine API-Quelle, bei neuen Werten nachtragen), höchste zuerst. */
export const maxQualities = ['original', '2160p', '1080p', '720p', '480p'] as const;
export type MaxQuality = (typeof maxQualities)[number];

const isQuality = (value: string | null | undefined): value is MaxQuality => maxQualities.some((q) => q === value);

/**
 * Stufen der Qualitätswahl im Player: ab der Grenze aus den Einstellungen abwärts. Der Server nimmt die engere von
 * Präferenz und Geräteprofil (`PlaybackDecider`), eine höhere Stufe als die Präferenz hätte also keine Wirkung.
 */
export function playerQualities(preferred: string | null | undefined): readonly MaxQuality[] {
  return maxQualities.slice(isQuality(preferred) ? maxQualities.indexOf(preferred) : 0);
}
