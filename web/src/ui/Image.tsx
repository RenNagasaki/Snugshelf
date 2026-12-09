import { decode } from 'blurhash';
import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { useServices } from '../app/context';
import { imageUrl, imageWidths, type ItemImage } from './items';
import './media.css';

const blurSize = 32;

/**
 * Bilder, die in dieser Sitzung schon geladen wurden (URL wie im DTO). Sie liegen im Browser-Cache und erscheinen
 * beim nächsten Mount ohne BlurHash und ohne Einblenden (D128 Stufe 4); `img.complete` hilft bei `loading="lazy"` nicht,
 * solange der Browser das Laden noch aufschiebt.
 */
const loadedImages = new Set<string>();

/** Malt den BlurHash in ein kleines Canvas. Ohne Canvas (jsdom) oder mit ungültigem Hash bleibt es leer. */
function paintBlurHash(canvas: HTMLCanvasElement, hash: string): void {
  try {
    const context = canvas.getContext('2d');
    if (context === null) return;
    const pixels = decode(hash, blurSize, blurSize);
    const data = context.createImageData(blurSize, blurSize);
    data.data.set(pixels);
    context.putImageData(data, 0, 0);
  } catch {
    // Platzhalter ist Kür: ein kaputter Hash darf das Bild nicht verhindern.
  }
}

export interface ImageProps {
  /**
   * Bild aus dem DTO (fertige, signierte URL), `null` = kein Bild: dann eine Fläche mit `aria-hidden` (axe
   * `role-img-alt` bei `alt=""`), der Name des Items steht ohnehin daneben.
   */
  readonly image: ItemImage | null;
  readonly alt: string;
  /** `sizes` des `<img>`, Standard für Poster im Raster. */
  readonly sizes?: string;
  /** Seitenverhältnis der Fläche (Klasse `media-<ratio>` in `media.css`). */
  readonly ratio?: 'poster' | 'backdrop' | 'thumb';
  readonly className?: string;
  /** Sobald das Bild steht (auch sofort aus dem Cache), z. B. für das Überblenden des Hintergrunds. */
  readonly onReady?: () => void;
  /** The image failed to load (the backdrop host drops the layer, D151). */
  readonly onError?: () => void;
  /** Ohne Bild: Titel auf einer Farbfläche (Poster-Kachel der Vorlage), sonst nur die leere Fläche. */
  readonly fallbackTitle?: string;
}

const posterTones = 8;

/** Farbe der Fläche ohne Bild, fest je Titel, damit sie beim Neuladen nicht wechselt. */
export function posterTone(title: string): number {
  let sum = 0;
  for (const char of title) sum = (sum * 31 + (char.codePointAt(0) ?? 0)) % 9973;
  return (sum % posterTones) + 1;
}

/** Fläche ohne Bild mit dem Titel darauf (Poster-Kachel der Vorlage), für Screenreader verborgen. */
export function PosterFallback({ title, className }: { readonly title: string; readonly className: string }) {
  return (
    <div className={`${className} media-fallback poster-tone-${String(posterTone(title))}`} aria-hidden="true">
      <span>{title}</span>
    </div>
  );
}

/**
 * Bild eines Items (ROADMAP M2 „0c WebUI“): `srcset` aus den festen Breiten des Servers (ARCHITECTURE §5), darunter
 * der BlurHash als Platzhalter, bis das Bild geladen ist. Keine Inline-Styles (CSP): Größe und Lage über Klassen.
 */
export function Image({ image, alt, sizes = '(min-width: 60rem) 12rem, 33vw', ratio = 'poster', className, onReady, onError, fallbackTitle }: ImageProps) {
  const { baseUrl } = useServices();
  const canvas = useRef<HTMLCanvasElement>(null);
  const img = useRef<HTMLImageElement>(null);
  const url = image?.url ?? null;
  const [cached] = useState(() => url !== null && loadedImages.has(url));
  const [loaded, setLoaded] = useState(cached);
  const [instant, setInstant] = useState(cached);
  const hash = image?.blurHash ?? null;

  useLayoutEffect(() => {
    const el = img.current;
    if (el !== null && el.complete && el.naturalWidth > 0) {
      setInstant(true);
      setLoaded(true);
    }
  }, []);

  useEffect(() => {
    if (canvas.current !== null && hash !== null) paintBlurHash(canvas.current, hash);
  }, [hash]);

  useEffect(() => {
    if (loaded) onReady?.();
  }, [loaded, onReady]);

  const classes = ['media', `media-${ratio}`, className].filter(Boolean).join(' ');
  if (image === null)
    return fallbackTitle === undefined ? (
      <div className={`${classes} media-empty`} aria-hidden="true">
        <span>{alt.slice(0, 1)}</span>
      </div>
    ) : (
      <PosterFallback title={fallbackTitle} className={classes} />
    );
  const imgClasses = ['media-img', loaded ? 'media-loaded' : null, instant ? 'media-instant' : null].filter(Boolean).join(' ');
  return (
    <div className={classes}>
      {hash !== null && !loaded && <canvas ref={canvas} className="media-blur" width={blurSize} height={blurSize} aria-hidden="true" />}
      <img
        ref={img}
        className={imgClasses}
        src={imageUrl(baseUrl, image.url, 320)}
        srcSet={imageWidths.map((w) => `${imageUrl(baseUrl, image.url, w)} ${String(w)}w`).join(', ')}
        sizes={sizes}
        alt={alt}
        loading="lazy"
        decoding="async"
        onLoad={() => {
          loadedImages.add(image.url);
          setLoaded(true);
        }}
        onError={onError}
      />
    </div>
  );
}
