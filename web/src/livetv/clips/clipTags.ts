import type { components } from '../../api/schema.gen';

export type ClipTagView = components['schemas']['ClipTagView'];

/** `ClipTags.MaxLength` (Core): a tag after normalizing. */
export const maxTagLength = 100;

/** `ClipTagService.MaxManualTags`: manual tags of one clip in one `PUT /clips/{itemId}/tags`. */
export const maxManualTags = 100;

/** `ClipTagService.MaxQueryLength`: the title filter `q` of `GET /clips`. */
export const maxQueryLength = 100;

/** Pause after the last key press before the title filter goes to the URL (like the search page). */
export const titleFilterDelayMs = 250;

const whitespace = /\s+/gu;

/**
 * Normal form of `ClipTags.Normalize` (Core): Unicode NFC, trimmed, whitespace runs as one space, lower case; null when
 * empty or longer than {@link maxTagLength} afterwards.
 */
export function normalizeTag(raw: string): string | null {
  const tag = raw.normalize('NFC').replace(whitespace, ' ').trim().toLowerCase();
  return tag.length === 0 || tag.length > maxTagLength ? null : tag;
}

/** The manual tags of a clip in their order (the body of `PUT /clips/{itemId}/tags` keeps the folder tags out). */
export function manualTags(tags: readonly ClipTagView[]): string[] {
  return tags.filter((t) => t.source === 'manual').map((t) => t.tag);
}

export type TagRefusal = 'empty' | 'tooLong' | 'tooMany';

export type AddTagResult =
  | { readonly kind: 'add'; readonly manual: readonly string[] }
  | { readonly kind: 'present'; readonly tag: string }
  | { readonly kind: 'refused'; readonly reason: TagRefusal };

/**
 * Adding `raw` to a clip with `tags`: the new manual list, `present` when the normalized tag is already there (manual
 * or folder, nothing to send), or why it is refused before any request.
 */
export function withTag(tags: readonly ClipTagView[], raw: string): AddTagResult {
  const tag = normalizeTag(raw);
  if (tag === null) return { kind: 'refused', reason: raw.trim() === '' ? 'empty' : 'tooLong' };
  if (tags.some((t) => t.tag === tag)) return { kind: 'present', tag };
  const manual = manualTags(tags);
  if (manual.length >= maxManualTags) return { kind: 'refused', reason: 'tooMany' };
  return { kind: 'add', manual: [...manual, tag] };
}

/** The manual tags without `tag`; folder tags cannot be removed here. */
export function withoutTag(tags: readonly ClipTagView[], tag: string): string[] {
  return manualTags(tags).filter((t) => t !== tag);
}

/** Runtime of a clip as `m:ss` (`h:mm:ss` from one hour), null without one. */
export function formatClipRuntime(runtimeMs: number | string | null): string | null {
  if (runtimeMs === null) return null;
  const total = Math.round(Number(runtimeMs) / 1000);
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const seconds = String(total % 60).padStart(2, '0');
  return hours > 0 ? `${String(hours)}:${String(minutes).padStart(2, '0')}:${seconds}` : `${String(minutes)}:${seconds}`;
}
