import { useEffect, useLayoutEffect, useRef, useSyncExternalStore } from 'react';
import type { Size } from './crop';

const reducedMotionQuery = '(prefers-reduced-motion: reduce)';

function subscribeMotion(listener: () => void): () => void {
  if (typeof window.matchMedia !== 'function') return () => undefined;
  const query = window.matchMedia(reducedMotionQuery);
  query.addEventListener('change', listener);
  return () => {
    query.removeEventListener('change', listener);
  };
}

function reducedMotion(): boolean {
  return typeof window.matchMedia === 'function' && window.matchMedia(reducedMotionQuery).matches;
}

export function useReducedMotion(): boolean {
  return useSyncExternalStore(subscribeMotion, reducedMotion, () => false);
}

/**
 * The first frame of an image on a canvas: an animated GIF or WebP stands still (crop preview, reduced motion).
 * `onLoad` reports the natural size, `onError` an image the browser cannot decode.
 */
export function StillImage({
  src,
  className,
  onLoad,
  onError,
}: {
  readonly src: string | Blob;
  readonly className?: string;
  readonly onLoad?: (size: Size) => void;
  readonly onError?: () => void;
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const callbacks = useRef({ onLoad, onError });
  useLayoutEffect(() => {
    callbacks.current = { onLoad, onError };
  });
  useEffect(() => {
    const url = typeof src === 'string' ? src : URL.createObjectURL(src);
    const image = new Image();
    let live = true;
    image.onload = () => {
      const target = canvas.current;
      if (!live || target === null) return;
      target.width = image.naturalWidth;
      target.height = image.naturalHeight;
      target.getContext('2d')?.drawImage(image, 0, 0);
      callbacks.current.onLoad?.({
        width: image.naturalWidth,
        height: image.naturalHeight,
      });
    };
    image.onerror = () => {
      if (live) callbacks.current.onError?.();
    };
    image.src = url;
    return () => {
      live = false;
      if (url !== src) URL.revokeObjectURL(url);
      image.onload = null;
      image.onerror = null;
    };
  }, [src]);
  return <canvas ref={canvas} className={className} aria-hidden="true" />;
}
