import { useQuery } from '@tanstack/react-query';
import { useCallback, useEffect, useState, useSyncExternalStore } from 'react';
import { useServices } from '../app/context';
import type { AuthState } from '../auth/session';
import { Image } from './Image';
import { imageUrl, type ItemImage } from './items';
import { meQuery } from './me';
import { ambientBackdropFor, presentationQuery } from './presentation';
import { browserStorage } from './storage';
import './media.css';

/** So lange blendet ein neues Hintergrundbild über das alte (wie `.page-backdrop-fade` in `media.css`). */
export const backdropCrossfadeMs = 800;

/**
 * Ohne Anmeldung bleibt das alte Bild so lange stehen: deckt das Laden der nächsten Seite ab (wie die Titelmelodie).
 * Then the remembered home image follows (app-wide backdrop, D151), or no image.
 */
export const backdropLingerMs = 1500;

/** `localStorage` key of the remembered home image (bound to the signed-in user id, D151). */
export const homeBackdropStorageKey = 'snugshelf-home-backdrop';

/** An item image, or a plain signed URL (TMDB pass-through of Discover) that is drawn without `srcset`. */
export type BackdropSource = ItemImage | string;

/** `home` = the visible slide of the home carousel (remembered for the app-wide backdrop), `page` = a detail page. */
export type BackdropKind = 'home' | 'page';

/** Identity of a source: the image id, for a URL the URL without its `st` signature (a new token is the same picture). */
export function backdropKey(source: BackdropSource): string {
  if (typeof source !== 'string') return source.id;
  const url = new URL(source, 'http://snugshelf.invalid/');
  url.searchParams.delete('st');
  return `url:${url.pathname}${url.search}`;
}

type Registration = { readonly image: BackdropSource; readonly kind: BackdropKind };
type Remembered = { readonly userId: string; readonly image: BackdropSource };

const registrations: Registration[] = [];
const listeners = new Set<() => void>();
/** Keys whose image failed to load in this session: never remembered again. */
const failedKeys = new Set<string>();
let current: BackdropSource | null = null;
let currentHome: BackdropSource | null = null;
/** `undefined` = not read from storage yet. */
let remembered: Remembered | null | undefined;

function notify(): void {
  for (const listener of listeners) listener();
}

function publish(): void {
  current = registrations.at(-1)?.image ?? null;
  currentHome = registrations.findLast((r) => r.kind === 'home')?.image ?? null;
  notify();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

function isItemImage(value: unknown): value is ItemImage {
  if (typeof value !== 'object' || value === null) return false;
  const image = value as Record<string, unknown>;
  return (
    typeof image.id === 'string' &&
    typeof image.url === 'string' &&
    typeof image.kind === 'string' &&
    (image.blurHash === null || typeof image.blurHash === 'string')
  );
}

function readStored(): Remembered | null {
  try {
    const raw = browserStorage()?.getItem(homeBackdropStorageKey) ?? null;
    if (raw === null) return null;
    const entry = JSON.parse(raw) as { userId?: unknown; image?: unknown };
    if (typeof entry.userId !== 'string') return null;
    if (typeof entry.image === 'string' || isItemImage(entry.image)) return { userId: entry.userId, image: entry.image };
    return null;
  } catch {
    return null;
  }
}

function writeStored(entry: Remembered | null): void {
  try {
    const storage = browserStorage();
    if (entry === null) storage?.removeItem(homeBackdropStorageKey);
    else storage?.setItem(homeBackdropStorageKey, JSON.stringify(entry));
  } catch {
    // Private mode or a full quota: the image is still remembered in memory.
  }
}

function getRemembered(): Remembered | null {
  remembered ??= readStored();
  return remembered;
}

function rememberHome(userId: string, image: BackdropSource): void {
  const known = getRemembered();
  if (failedKeys.has(backdropKey(image))) return;
  if (known?.userId === userId && known.image === image) return;
  remembered = { userId, image };
  writeStored(remembered);
  notify();
}

/**
 * Forgets the remembered home image in memory and in the browser: the home page without a carousel, the app-wide
 * backdrop switched off, sign-out or another user (D151).
 */
export function forgetHomeBackdrop(): void {
  const known = getRemembered();
  writeStored(null);
  if (known === null) return;
  remembered = null;
  notify();
}

/** Test reset of the module state (registrations, remembered image, failed images). */
export function resetPageBackdropForTests(): void {
  registrations.length = 0;
  failedKeys.clear();
  remembered = undefined;
  publish();
}

/**
 * Großes, unscharfes Bild hinter der ganzen Seite (D121): Seiten melden es nur an, gemalt wird es von genau einem
 * `PageBackdropHost` in `routes/root.tsx`. So überlebt das Bild den Seitenwechsel und blendet vom alten zum neuen
 * über; dasselbe Bild (gleicher `backdropKey`) bleibt ohne Animation stehen (D128 Stufe 4). Die zuletzt angemeldete
 * Seite gewinnt. The carousel slide registers as `home`; the host remembers it for the app-wide backdrop (D151).
 */
export function PageBackdrop({ image, kind = 'page' }: { readonly image: BackdropSource | null; readonly kind?: BackdropKind }) {
  useEffect(() => {
    if (image === null) return;
    const entry: Registration = { image, kind };
    registrations.push(entry);
    publish();
    return () => {
      const index = registrations.indexOf(entry);
      if (index >= 0) registrations.splice(index, 1);
      publish();
    };
  }, [image, kind]);
  return null;
}

type Layer = { readonly id: string; readonly image: BackdropSource; readonly fade: boolean; readonly ready: boolean };

/** Ebenen: die oberste ist das angemeldete Bild, darunter höchstens die alten, bis die neue eingeblendet ist. */
export function nextLayers(layers: readonly Layer[], image: BackdropSource): Layer[] {
  const id = backdropKey(image);
  const top = layers.at(-1);
  if (top?.id === id) return top.image === image ? [...layers] : [...layers.slice(0, -1), { ...top, image }];
  const below = layers.filter((l) => l.id !== id);
  return [...below, { id, image, fade: below.length > 0, ready: false }];
}

function sameImage(a: BackdropSource, b: BackdropSource): boolean {
  return backdropKey(a) === backdropKey(b);
}

/**
 * Paints the registered image; without one, after `backdropLingerMs`, the remembered home image while the app-wide
 * backdrop is on (D151), otherwise nothing. `suppressed` (player pages, signed out) paints nothing at once. While it
 * paints, `<html>` carries `data-backdrop` (translucent sidebar column in `styles.css`).
 */
export function PageBackdropHost({ auth, suppressed }: { readonly auth: AuthState; readonly suppressed: boolean }) {
  const { api } = useServices();
  const signedIn = auth.status === 'signedIn';
  const userId = signedIn ? auth.userId : null;
  const presentation = useQuery({ ...presentationQuery(api), enabled: signedIn });
  const me = useQuery({ ...meQuery(api), enabled: signedIn });
  const registered = useSyncExternalStore(subscribe, () => current);
  const home = useSyncExternalStore(subscribe, () => currentHome);
  const memory = useSyncExternalStore(subscribe, getRemembered);
  const ambient = signedIn ? ambientBackdropFor(presentation.data, me.data, userId) : undefined;
  const backdropOn = signedIn ? presentation.data?.backdropEnabled : undefined;
  const homeImage = ambient === true && memory !== null && memory.userId === userId ? memory.image : null;

  useEffect(() => {
    if (auth.status === 'signedOut') forgetHomeBackdrop();
    else if (userId !== null && memory !== null && memory.userId !== userId) forgetHomeBackdrop();
    else if (ambient === false) forgetHomeBackdrop();
    else if (ambient === true && userId !== null && home !== null) rememberHome(userId, home);
  }, [auth.status, userId, memory, ambient, home]);

  const [layers, setLayers] = useState<readonly Layer[]>([]);
  const [shown, setShown] = useState<BackdropSource | null>(null);
  const [released, setReleased] = useState(false);
  const [lastUser, setLastUser] = useState<string | null | undefined>(undefined);

  if (registered !== null && released) setReleased(false);
  useEffect(() => {
    if (registered !== null) return;
    const timer = setTimeout(() => {
      setReleased(true);
    }, backdropLingerMs);
    return () => {
      clearTimeout(timer);
    };
  }, [registered]);

  const userKey = auth.status === 'loading' ? undefined : userId;
  const userChanged = userKey !== undefined && userKey !== lastUser;
  if (userChanged) setLastUser(userKey);
  const clearAll = userChanged && lastUser !== undefined;
  const base = clearAll ? [] : layers;
  const before = clearAll ? null : shown;

  let target: BackdropSource | null;
  if (suppressed) target = null;
  else if (registered !== null) target = registered;
  else if (homeImage !== null && (released || before === null || sameImage(before, homeImage))) target = homeImage;
  else target = released ? null : before;

  if (target !== shown || clearAll) {
    setShown(target);
    if (target === null) setLayers([]);
    else setLayers(backdropOn === true ? nextLayers(base, target) : [{ id: backdropKey(target), image: target, fade: false, ready: false }]);
  }

  const top = layers.at(-1);
  const count = layers.length;
  useEffect(() => {
    if (top === undefined || !top.ready || count === 1) return;
    const timer = setTimeout(() => {
      setLayers((previous) => previous.slice(-1));
    }, backdropCrossfadeMs);
    return () => {
      clearTimeout(timer);
    };
  }, [top, count]);

  const ready = useCallback((id: string) => {
    setLayers((previous) => previous.map((l) => (l.id === id && !l.ready ? { ...l, ready: true } : l)));
  }, []);

  const failed = useCallback((id: string) => {
    failedKeys.add(id);
    setLayers((previous) => previous.filter((l) => l.id !== id));
    const known = getRemembered();
    if (known !== null && backdropKey(known.image) === id) forgetHomeBackdrop();
  }, []);

  const painted = layers.length > 0 && backdropOn === true && !suppressed;
  useEffect(() => {
    if (!painted) return;
    const root = document.documentElement;
    root.setAttribute('data-backdrop', '');
    return () => {
      root.removeAttribute('data-backdrop');
    };
  }, [painted]);

  if (!painted) return null;
  return (
    <div className="page-backdrop" aria-hidden="true">
      {layers.map((layer) => (
        <BackdropLayer key={layer.id} layer={layer} onReady={ready} onFailed={failed} />
      ))}
    </div>
  );
}

function BackdropLayer({ layer, onReady, onFailed }: {
  readonly layer: Layer;
  readonly onReady: (id: string) => void;
  readonly onFailed: (id: string) => void;
}) {
  const id = layer.id;
  const ready = useCallback(() => {
    onReady(id);
  }, [onReady, id]);
  const failed = useCallback(() => {
    onFailed(id);
  }, [onFailed, id]);
  const classes = ['page-backdrop-layer', layer.fade ? 'page-backdrop-fade' : null, layer.ready ? 'page-backdrop-ready' : null].filter(Boolean).join(' ');
  return (
    <div className={classes}>
      {typeof layer.image === 'string' ? (
        <UrlBackdrop url={layer.image} onReady={ready} onError={failed} />
      ) : (
        <Image image={layer.image} alt="" ratio="backdrop" sizes="50vw" className="page-backdrop-image" onReady={ready} onError={failed} />
      )}
    </div>
  );
}

/** A signed URL already names its size (Discover `w1280`): no `srcset`, no BlurHash. */
function UrlBackdrop({ url, onReady, onError }: { readonly url: string; readonly onReady: () => void; readonly onError: () => void }) {
  const { baseUrl } = useServices();
  const [loaded, setLoaded] = useState(false);
  return (
    <div className="media media-backdrop page-backdrop-image">
      <img
        className={loaded ? 'media-img media-loaded' : 'media-img'}
        src={imageUrl(baseUrl, url)}
        alt=""
        decoding="async"
        onLoad={() => {
          setLoaded(true);
          onReady();
        }}
        onError={onError}
      />
    </div>
  );
}
