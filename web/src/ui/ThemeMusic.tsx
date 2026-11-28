import { useEffect, useRef } from 'react';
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

/** Titelmelodie eines Items, wenn Server und User sie erlauben (D125). */
export function ItemThemeMusic({ url }: { readonly url: string | null | undefined }) {
  return url == null ? null : <AllowedThemeMusic url={url} />;
}

/** Fragt Server und Konto erst, wenn es eine Melodie gibt. */
function AllowedThemeMusic({ url }: { readonly url: string }) {
  const volume = useThemeVolume();
  return volume === null ? null : <ThemeMusic url={url} volume={volume} />;
}
