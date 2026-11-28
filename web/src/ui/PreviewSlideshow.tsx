import { useQuery } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { imageUrl } from './items';
import './media.css';

/** Erst nach so langem Verweilen laden, damit schnelles Überfahren nichts abfragt. */
export const previewDelayMs = 400;

/** Takt der Slideshow. */
export const previewStepMs = 900;

function prefersReducedMotion(): boolean {
  return typeof window.matchMedia === 'function' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
}

/**
 * Zustand der Vorschau einer Kachel (D126): `hover` setzt die Kachel, nach {@link previewDelayMs} lädt die Abfrage
 * `GET /items/{id}/previews` (einmal je Item, im Cache), danach wechselt das Bild alle {@link previewStepMs}. Mit
 * „Bewegung reduzieren“ bleibt es aus.
 */
export function usePreview(itemId: string) {
  const [hovered, setHovered] = useState(false);
  const [armed, setArmed] = useState(false);
  const [frame, setFrame] = useState(0);
  const { api } = useServices();
  const previews = useQuery({
    queryKey: ['items', 'previews', itemId],
    enabled: armed,
    staleTime: 10 * 60_000,
    retry: false,
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}/previews', { params: { path: { id: itemId } } })).urls,
  });
  useEffect(() => {
    if (!hovered || prefersReducedMotion()) return;
    const timer = setTimeout(() => {
      setArmed(true);
    }, previewDelayMs);
    return () => {
      clearTimeout(timer);
    };
  }, [hovered]);
  const urls = hovered && armed ? (previews.data ?? []) : [];
  useEffect(() => {
    if (urls.length === 0) return;
    const timer = setInterval(() => {
      setFrame((f) => (f + 1) % urls.length);
    }, previewStepMs);
    return () => {
      clearInterval(timer);
    };
  }, [urls.length]);
  return {
    urls,
    frame: urls.length === 0 ? 0 : frame % urls.length,
    handlers: {
      onMouseEnter: () => {
        setHovered(true);
      },
      onMouseLeave: () => {
        setHovered(false);
        setFrame(0);
      },
    },
  };
}

/**
 * Alle Vorschaubilder gestapelt über dem Bild der Kachel (vorgeladen, kein Flackern), sichtbar nur das aktuelle. Ohne
 * Bedeutung für Screenreader.
 */
export function PreviewFrames({ urls, frame }: { readonly urls: readonly string[]; readonly frame: number }) {
  const { baseUrl } = useServices();
  if (urls.length === 0) return null;
  return (
    <span className="trickplay-frames" aria-hidden="true">
      {urls.map((url, i) => (
        <img key={url} className={i === frame ? 'trickplay-frame trickplay-frame-active' : 'trickplay-frame'} src={imageUrl(baseUrl, url)} alt="" />
      ))}
    </span>
  );
}
