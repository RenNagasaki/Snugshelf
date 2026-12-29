import type { components } from '../api/schema.gen';

export type NotificationView = components['schemas']['NotificationView'];
export type NotificationPage = components['schemas']['NotificationPage'];
export type NotificationPrefs = components['schemas']['NotificationPrefsView'];

/** Client events of the own box and switches (server `ClientEventTypes.Notification`/`NotificationPrefs`, D155). */
export const notificationEvent = 'notification';
export const notificationPrefsEvent = 'notification-prefs';

export const notificationKinds = ['recommendation', 'request-available', 'episode-on-shelf', 'episode-aired', 'feed-entry'] as const;

/** Kind of the first-party addon `snugshelf.youtube`: its line and switch label come from the server like those of every addon kind. */
export const youTubeVideoKind = 'snugshelf.youtube:video';

export type NotificationKind = (typeof notificationKinds)[number];

export function isNotificationKind(kind: string): kind is NotificationKind {
  return (notificationKinds as readonly string[]).includes(kind);
}

/** Where an entry leads: a local item, a library, a Discover title, a YouTube video, or nowhere. */
export type NotificationLink =
  | { readonly to: 'item'; readonly id: string }
  | { readonly to: 'library'; readonly id: string }
  | { readonly to: 'discover'; readonly kind: 'movie' | 'show'; readonly catalogueId: string }
  | { readonly to: 'youtubeVideo'; readonly libraryId: string; readonly videoId: string }
  | null;

/**
 * One row of the panel: a single entry, or the episodes of one show on one day (`episode-on-shelf` by the local day of
 * arrival, `episode-aired` by the air date).
 */
export interface NotificationGroup {
  readonly key: string;
  readonly kind: string;
  readonly entries: readonly NotificationView[];
  readonly newest: NotificationView;
  readonly read: boolean;
  readonly link: NotificationLink;
}

/**
 * A kind of an addon (`<addonId>:<name>`) and `feed-entry` lead to their item or library target, but only into a
 * library this WebUI draws (`hidden` holds the others).
 */
function libraryTargetLink(view: NotificationView, hidden: ReadonlySet<string>): NotificationLink {
  const { itemId, libraryId } = view.target;
  if (libraryId !== null && hidden.has(libraryId)) return null;
  if (itemId !== null) return { to: 'item', id: itemId };
  return libraryId === null ? null : { to: 'library', id: libraryId };
}

function targetLink(view: NotificationView, hidden: ReadonlySet<string>): NotificationLink {
  if (view.kind === youTubeVideoKind && view.target.libraryId !== null && view.details.videoId) {
    return { to: 'youtubeVideo', libraryId: view.target.libraryId, videoId: view.details.videoId };
  }
  if (!isNotificationKind(view.kind) || view.kind === 'feed-entry') return libraryTargetLink(view, hidden);
  if (view.target.itemId !== null) return { to: 'item', id: view.target.itemId };
  if (view.target.kind !== null && view.target.catalogueId !== null) return { to: 'discover', kind: view.target.kind, catalogueId: view.target.catalogueId };
  return null;
}

function localDay(instant: string, timeZone: string | undefined): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(instant));
}

function groupKey(view: NotificationView, timeZone: string | undefined): string | null {
  if (view.kind === 'episode-on-shelf') {
    const show = view.details.showId;
    return show === undefined ? null : `shelf:${show}:${localDay(view.createdAt, timeZone)}`;
  }
  if (view.kind === 'episode-aired') {
    const show = view.target.catalogueId ?? view.details.showId;
    const day = view.details.airDate;
    return show === undefined || day === undefined ? null : `aired:${show}:${day}`;
  }
  return null;
}

function groupLink(kind: string, first: NotificationView, many: boolean, hidden: ReadonlySet<string>): NotificationLink {
  // Several episodes lead to the show, one leads to the episode itself.
  if (kind === 'episode-on-shelf' && many) {
    const show = first.details.showId;
    return show === undefined ? null : { to: 'item', id: show };
  }
  return targetLink(first, hidden);
}

/**
 * Groups the loaded entries in their order (newest first); a group sits where its newest entry is. `hidden`: libraries
 * this WebUI does not draw, an addon entry targeting one gets no link.
 */
export function groupNotifications(items: readonly NotificationView[], timeZone?: string, hidden: ReadonlySet<string> = new Set()): NotificationGroup[] {
  const groups: { key: string; kind: string; entries: NotificationView[] }[] = [];
  const byKey = new Map<string, { key: string; kind: string; entries: NotificationView[] }>();
  for (const item of items) {
    const key = groupKey(item, timeZone);
    const existing = key === null ? undefined : byKey.get(key);
    if (existing !== undefined) {
      existing.entries.push(item);
      continue;
    }
    const group = { key: key ?? item.id, kind: item.kind, entries: [item] };
    groups.push(group);
    if (key !== null) byKey.set(key, group);
  }
  return groups.map((g) => {
    const [newest] = g.entries as [NotificationView, ...NotificationView[]];
    return {
      key: g.key,
      kind: g.kind,
      entries: g.entries,
      newest,
      read: g.entries.every((e) => e.read),
      link: groupLink(g.kind, newest, g.entries.length > 1, hidden),
    };
  });
}

/** Badge text: nothing at 0, `99+` above 99. */
export function badgeText(unread: number): string | null {
  if (unread <= 0) return null;
  return unread > 99 ? '99+' : String(unread);
}

const units: readonly (readonly [Intl.RelativeTimeFormatUnit, number])[] = [
  ['minute', 60],
  ['hour', 3600],
  ['day', 86400],
  ['week', 604800],
];

/** Time since `instant` as "5 minutes ago"; from four weeks on the date. */
export function relativeTime(instant: string, now: Date, locale: string): string {
  const seconds = Math.max(0, (now.getTime() - new Date(instant).getTime()) / 1000);
  if (seconds >= 4 * 604800) return new Date(instant).toLocaleDateString(locale);
  const format = new Intl.RelativeTimeFormat(locale, { numeric: 'auto' });
  let chosen: readonly [Intl.RelativeTimeFormatUnit, number] | null = null;
  for (const unit of units) if (seconds >= unit[1]) chosen = unit;
  return chosen === null ? format.format(0, 'second') : format.format(-Math.floor(seconds / chosen[1]), chosen[0]);
}
