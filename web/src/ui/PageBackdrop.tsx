import { useCallback, useEffect, useState, useSyncExternalStore } from 'react';
import { useServices } from '../app/context';
import { Image } from './Image';
import { imageUrl, type ItemImage } from './items';
import { useBackdropEnabled } from './presentation';
import './media.css';

/** So lange blendet ein neues Hintergrundbild über das alte (wie `.page-backdrop-fade` in `media.css`). */
export const backdropCrossfadeMs = 800;

/** Ohne Anmeldung bleibt das alte Bild so lange stehen: deckt das Laden der nächsten Seite ab (wie die Titelmelodie). */
export const backdropLingerMs = 1500;

/** An item image, or a plain signed URL (TMDB pass-through of Discover) that is drawn without `srcset`. */
export type BackdropSource = ItemImage | string;

/** Identity of a source: the image id, for a URL the URL without its `st` signature (a new token is the same picture). */
export function backdropKey(source: BackdropSource): string {
  if (typeof source !== 'string') return source.id;
  const url = new URL(source, 'http://snugshelf.invalid/');
  url.searchParams.delete('st');
  return `url:${url.pathname}${url.search}`;
}

type Registration = { readonly image: BackdropSource };

const registrations: Registration[] = [];
const listeners = new Set<() => void>();
let current: BackdropSource | null = null;

function publish(): void {
  current = registrations.at(-1)?.image ?? null;
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/**
 * Großes, unscharfes Bild hinter der ganzen Seite (D121): Seiten melden es nur an, gemalt wird es von genau einem
 * `PageBackdropHost` in `routes/root.tsx`. So überlebt das Bild den Seitenwechsel und blendet vom alten zum neuen
 * über; dasselbe Bild (gleicher `backdropKey`) bleibt ohne Animation stehen (D128 Stufe 4). Die zuletzt angemeldete
 * Seite gewinnt.
 */
export function PageBackdrop({ image }: { readonly image: BackdropSource | null }) {
  useEffect(() => {
    if (image === null) return;
    const entry: Registration = { image };
    registrations.push(entry);
    publish();
    return () => {
      const index = registrations.indexOf(entry);
      if (index >= 0) registrations.splice(index, 1);
      publish();
    };
  }, [image]);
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

export function PageBackdropHost() {
  const image = useSyncExternalStore(subscribe, () => current);
  const [layers, setLayers] = useState<readonly Layer[]>([]);
  const [shown, setShown] = useState<BackdropSource | null>(null);
  if (image !== null && image !== shown) {
    setShown(image);
    setLayers(nextLayers(layers, image));
  }

  useEffect(() => {
    if (image !== null) return;
    const timer = setTimeout(() => {
      setLayers([]);
    }, backdropLingerMs);
    return () => {
      clearTimeout(timer);
    };
  }, [image]);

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

  return layers.length === 0 ? null : <EnabledBackdrop layers={layers} onReady={ready} />;
}

/** Fragt die Einstellung erst, wenn es ein Bild gibt (D125). */
function EnabledBackdrop({ layers, onReady }: { readonly layers: readonly Layer[]; readonly onReady: (id: string) => void }) {
  const enabled = useBackdropEnabled();
  if (!enabled) return null;
  return (
    <div className="page-backdrop" aria-hidden="true">
      {layers.map((layer) => (
        <BackdropLayer key={layer.id} layer={layer} onReady={onReady} />
      ))}
    </div>
  );
}

function BackdropLayer({ layer, onReady }: { readonly layer: Layer; readonly onReady: (id: string) => void }) {
  const id = layer.id;
  const ready = useCallback(() => {
    onReady(id);
  }, [onReady, id]);
  const classes = ['page-backdrop-layer', layer.fade ? 'page-backdrop-fade' : null, layer.ready ? 'page-backdrop-ready' : null].filter(Boolean).join(' ');
  return (
    <div className={classes}>
      {typeof layer.image === 'string' ? (
        <UrlBackdrop url={layer.image} onReady={ready} />
      ) : (
        <Image image={layer.image} alt="" ratio="backdrop" sizes="50vw" className="page-backdrop-image" onReady={ready} />
      )}
    </div>
  );
}

/** A signed URL already names its size (Discover `w1280`): no `srcset`, no BlurHash. */
function UrlBackdrop({ url, onReady }: { readonly url: string; readonly onReady: () => void }) {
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
      />
    </div>
  );
}
