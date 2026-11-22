import type { TFunction } from 'i18next';
import type { ItemDetail, ItemImage } from '../../ui/items';

/** Laufzeit in Minuten bzw. Stunden und Minuten, `null` ohne Wert. */
export function formatRuntime(t: TFunction, seconds: number | string | null | undefined): string | null {
  if (seconds === null || seconds === undefined) return null;
  const minutes = Math.round(Number(seconds) / 60);
  if (!Number.isFinite(minutes) || minutes <= 0) return null;
  if (minutes < 60) return t('item.minutes', { count: minutes });
  return t('item.hoursMinutes', { hours: Math.floor(minutes / 60), minutes: minutes % 60 });
}

/** Auflösung einer Version als `1920×1080`, `null` ohne Angabe. */
export function formatResolution(width: number | string | null, height: number | string | null): string | null {
  return width === null || height === null ? null : `${String(width)}×${String(height)}`;
}

/** Erstes Bild der Art (Poster, Hintergrund), `null` ohne. Das DTO kann in Tests unvollständig sein. */
export function imageOf(images: readonly ItemImage[] | undefined, kind: ItemImage['kind']): ItemImage | null {
  return images?.find((i) => i.kind === kind) ?? null;
}

/** Liste aus dem DTO, leer statt fehlend. */
export function listOf<T>(list: readonly T[] | null | undefined): readonly T[] {
  return list ?? [];
}

/** Episodennummer wie auf Karten (`S01E02`), ohne Nummern `null`. */
export function episodeCode(item: Pick<ItemDetail, 'parentIndexNumber' | 'indexNumber'>): string | null {
  const n = (x: number | string | null) => (x === null ? null : String(x).padStart(2, '0'));
  const season = n(item.parentIndexNumber);
  const episode = n(item.indexNumber);
  return season !== null && episode !== null ? `S${season}E${episode}` : null;
}
