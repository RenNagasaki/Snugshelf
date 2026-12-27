import type { components } from '../api/schema.gen';
import type { TagTone } from '../ui/blocks';

export type AddonView = components['schemas']['AddonView'];
export type AddonListView = components['schemas']['AddonListView'];
export type AddonStatus = components['schemas']['AddonStatus'];
export type AddonTrust = components['schemas']['AddonTrust'];

export const addonsKey = ['addons'] as const;

/** Job kinds of the addon area; a finished one changes the list (update found, data and row deleted). */
export const addonJobKinds: ReadonlySet<string> = new Set(['addon-update-check', 'addon-delete-data']);

const tones: Record<AddonStatus, TagTone | undefined> = {
  loaded: 'ok',
  failed: 'danger',
  disabled: undefined,
  missing: 'warn',
  installed: 'info',
  awaitingConfirmation: 'warn',
};

export const addonStatuses = Object.keys(tones) as readonly AddonStatus[];

export function statusTone(status: AddonStatus): TagTone | undefined {
  return tones[status];
}

/** The name in the UI language, else its base language, else English, else the id. */
export function addonName(addon: Pick<AddonView, 'id' | 'names'>, language: string): string {
  const base = language.split('-')[0] ?? language;
  return addon.names[language] ?? addon.names[base] ?? addon.names.en ?? addon.id;
}

/**
 * The installed version (status `awaitingConfirmation`) or the pending version waits for `POST /addons/{id}/confirm`;
 * a first-party addon is never confirmed.
 */
export function canConfirm(addon: AddonView): boolean {
  return !addon.firstParty && (addon.status === 'awaitingConfirmation' || addon.pendingAwaitingConfirmation);
}

/** Remove and undo removal: a present third-party addon; a first-party addon can only be disabled. */
export function canRemove(addon: AddonView): boolean {
  return !addon.firstParty && addon.status !== 'missing';
}

/**
 * Data deletion needs a removed addon (status `missing`); the server also checks that its folder is gone. A first-party
 * addon is `missing` only once the image no longer ships it (retired), the one case where its data may go.
 */
export function canDeleteData(addon: AddonView): boolean {
  return addon.status === 'missing' && !addon.removePending;
}

/** Contribution keys with at least one value, sorted by key. */
export function contributionEntries(contributes: AddonView['contributes']): [string, string[]][] {
  return Object.entries(contributes)
    .filter(([, values]) => values.length > 0)
    .sort(([a], [b]) => a.localeCompare(b));
}

/** A source URL is shown as a link only for http(s). */
export function sourceHref(source: string | null): string | null {
  if (source === null) return null;
  try {
    const url = new URL(source);
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.href : null;
  } catch {
    return null;
  }
}
