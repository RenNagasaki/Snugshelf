import { useEffect, useRef, useState, useSyncExternalStore } from 'react';
import { useServices } from '../app/context';
import { imageUrl } from './items';
import { useThemeVolume } from './presentation';

/** Dauer des Ein- und Ausblendens in ms. */
export const themeFadeMs = 1200;

/** Lautstärke 0 bis 100 → 0 bis 1, außerhalb begrenzt. */
export function themeGain(volume: number): number {
  return Math.min(1, Math.max(0, volume / 100));
}

/**
 * Titelmelodie (D125): spielt `url` einmal leise ab, blendet ein und beim Wechsel oder Verlassen aus. Browser
 * erlauben Ton erst nach einer Bedienung der Seite; scheitert `play()`, bleibt es still. Ohne `url` nichts.
 */
export function ThemeMusic({ url, volume }: { readonly url: string | null; readonly volume: number }) {
  const { baseUrl } = useServices();
  const audio = useRef<HTMLAudioElement | null>(null);
  const src = url === null ? null : imageUrl(baseUrl, url);
  const gain = themeGain(volume);
  const gainRef = useRef(gain);

  useEffect(() => {
    gainRef.current = gain;
    if (audio.current !== null && !audio.current.paused) audio.current.volume = gain;
  }, [gain]);

  useEffect(() => {
    if (src === null) return;
    const element = new Audio(src);
    audio.current = element;
    element.volume = 0;
    let frame = 0;
    const fadeTo = (target: number, done?: () => void) => {
      cancelAnimationFrame(frame);
      const from = element.volume;
      const start = performance.now();
      const step = (now: number) => {
        const progress = Math.min(1, (now - start) / themeFadeMs);
        element.volume = from + (target - from) * progress;
        if (progress < 1) frame = requestAnimationFrame(step);
        else done?.();
      };
      frame = requestAnimationFrame(step);
    };
    element.play().then(
      () => {
        fadeTo(gainRef.current);
      },
      () => undefined,
    );
    return () => {
      fadeTo(0, () => {
        element.pause();
        element.removeAttribute('src');
        element.load();
      });
      audio.current = null;
    };
  }, [src]);

  return null;
}

/** So lange spielt die Melodie weiter, wenn keine Seite sie mehr wünscht (Ladepause beim Wechsel innerhalb eines Eintrags). */
export const themeLingerMs = 1500;

const requests: { readonly id: number; readonly url: string }[] = [];
const listeners = new Set<() => void>();
let nextRequest = 0;

function changed() {
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

function wantedTheme(): string | null {
  return requests.at(-1)?.url ?? null;
}

function requestTheme(url: string): () => void {
  const id = ++nextRequest;
  requests.push({ id, url });
  changed();
  return () => {
    const index = requests.findIndex((r) => r.id === id);
    if (index >= 0) requests.splice(index, 1);
    changed();
  };
}

/** URL without the token `st`; the remaining `v` names the selected variant (D162). */
function themeIdentity(url: string): string {
  const [path = '', query = ''] = url.split('?', 2);
  const params = new URLSearchParams(query);
  params.delete('st');
  params.sort();
  return `${path}?${params.toString()}`;
}

/** Dieselbe Datei, auch wenn das Token in der URL neu ist. */
function sameTheme(a: string, b: string): boolean {
  return themeIdentity(a) === themeIdentity(b);
}

/** Titelmelodie eines Items (D125): meldet sie beim `ThemeMusicHost` an, der sie abspielt. Ohne `url` nichts. */
export function ItemThemeMusic({ url }: { readonly url: string | null | undefined }) {
  return url == null ? null : <ThemeRequest url={url} />;
}

function ThemeRequest({ url }: { readonly url: string }) {
  useEffect(() => requestTheme(url), [url]);
  return null;
}

/**
 * Einziger Player der Titelmelodie, im Layout über allen Seiten: Wechselt die Seite innerhalb eines Eintrags (Serie,
 * Staffel, Episode), läuft dieselbe Datei weiter statt neu zu starten. Ohne Wunsch blendet sie nach `themeLingerMs` aus.
 */
export function ThemeMusicHost() {
  const wanted = useSyncExternalStore(subscribe, wantedTheme);
  const [playing, setPlaying] = useState(wanted);
  if (wanted !== null && wanted !== playing && (playing === null || !sameTheme(playing, wanted))) setPlaying(wanted);
  useEffect(() => {
    if (wanted !== null) return;
    const timer = setTimeout(() => {
      setPlaying(null);
    }, themeLingerMs);
    return () => {
      clearTimeout(timer);
    };
  }, [wanted]);
  return playing === null ? null : <AllowedThemeMusic url={playing} />;
}

/** Fragt Server und Konto erst, wenn es eine Melodie gibt. */
function AllowedThemeMusic({ url }: { readonly url: string }) {
  const volume = useThemeVolume();
  return volume === null ? null : <ThemeMusic url={url} volume={volume} />;
}
