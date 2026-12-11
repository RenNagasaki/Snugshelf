import { useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { IconButton } from '../ui/IconButton';
import { Icon, iconPaths } from '../ui/icons';
import { imageUrl } from '../ui/items';
import { useTrailerEmbedEnabled } from '../ui/presentation';
import type { DiscoverVideo } from './discover';

export const youtubeEmbedUrl = (videoKey: string) => `https://www.youtube-nocookie.com/embed/${encodeURIComponent(videoKey)}?autoplay=1&rel=0`;
export const youtubeWatchUrl = (videoKey: string) => `https://www.youtube.com/watch?v=${encodeURIComponent(videoKey)}`;

/** True once the CSP refused a frame on this page (embedding switched off after the page loaded, or a proxy CSP). */
function useFrameBlocked(): boolean {
  const [blocked, setBlocked] = useState(false);
  useEffect(() => {
    const onViolation = (event: SecurityPolicyViolationEvent) => {
      if (event.effectiveDirective === 'frame-src') setBlocked(true);
    };
    document.addEventListener('securitypolicyviolation', onViolation);
    return () => {
      document.removeEventListener('securitypolicyviolation', onViolation);
    };
  }, []);
  return blocked;
}

/** Index of the slide shown by a snap track of full-width slides at `scrollLeft`. */
export function trailerIndexAt(scrollLeft: number, slideWidth: number, count: number): number {
  if (slideWidth <= 0 || count <= 0) return 0;
  return Math.min(count - 1, Math.max(0, Math.round(scrollLeft / slideWidth)));
}

function prefersReducedMotion(): boolean {
  return typeof window.matchMedia === 'function' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
}

/**
 * Trailers of a Discover title (D149): one trailer at a time in a manual carousel (scroll snap, so swipe and keyboard
 * scroll it; previous/next and the position only with two or more trailers, no timer). Each slide is a button over
 * the title's own backdrop thumb (no YouTube thumbnail, so nothing is fetched from Google before the click), the
 * click puts the `youtube-nocookie` player in its place; a slide that stops being current drops its player. With
 * embedding off or blocked by the CSP every trailer is a link to YouTube in a new tab.
 */
export function Trailers({ trailers, thumbUrl }: { readonly trailers: readonly DiscoverVideo[]; readonly thumbUrl: string | null }) {
  const { t } = useTranslation();
  const headingId = useId();
  const trackId = useId();
  const embed = useTrailerEmbedEnabled();
  const blocked = useFrameBlocked();
  const track = useRef<HTMLDivElement>(null);
  const target = useRef<number | null>(null);
  const [current, setCurrent] = useState(0);
  const [playing, setPlaying] = useState<number | null>(null);
  const count = trailers.length;
  const index = Math.min(current, Math.max(0, count - 1));

  useEffect(() => {
    const element = track.current;
    if (element === null) return;
    const settle = () => {
      const at = trailerIndexAt(element.scrollLeft, element.clientWidth, count);
      // A button scroll passes the slides in between: only its target moves the position until it ends.
      if (target.current !== null && at !== target.current) return;
      target.current = null;
      setCurrent(at);
      setPlaying((p) => (p === at ? p : null));
    };
    const end = () => {
      target.current = null;
      settle();
    };
    element.addEventListener('scroll', settle, { passive: true });
    element.addEventListener('scrollend', end);
    return () => {
      element.removeEventListener('scroll', settle);
      element.removeEventListener('scrollend', end);
    };
  }, [count]);

  if (count === 0) return null;
  const linkOnly = !embed || blocked;
  const carousel = count > 1;
  const go = (next: number) => {
    target.current = next;
    setCurrent(next);
    setPlaying((p) => (p === next ? p : null));
    const element = track.current;
    element?.scrollTo({ left: next * element.clientWidth, behavior: prefersReducedMotion() ? 'auto' : 'smooth' });
  };
  return (
    <section className="discover-trailers" aria-labelledby={headingId} aria-roledescription={carousel ? t('discover.detail.trailerCarousel') : undefined}>
      <div className="trailer-head">
        <h3 id={headingId}>{t('discover.detail.trailers')}</h3>
        {carousel && (
          <div className="trailer-controls">
            <p className="trailer-position" aria-live="polite">
              {t('discover.detail.trailerPosition', { n: index + 1, count })}
            </p>
            <IconButton
              icon="previous"
              className="trailer-step"
              size={20}
              label={t('discover.detail.previousTrailer')}
              tipAlign="end"
              aria-controls={trackId}
              disabled={index === 0}
              onClick={() => {
                go(index - 1);
              }}
            />
            <IconButton
              icon="next"
              className="trailer-step"
              size={20}
              label={t('discover.detail.nextTrailer')}
              tipAlign="end"
              aria-controls={trackId}
              disabled={index === count - 1}
              onClick={() => {
                go(index + 1);
              }}
            />
          </div>
        )}
      </div>
      <div ref={track} id={trackId} className="trailer-track">
        {trailers.map((video, i) => {
          const name = video.name ?? t('discover.detail.trailer');
          const type = t(`discover.detail.videoTypes.${video.type}`, { defaultValue: video.type });
          return (
            <div
              key={video.key}
              className={i === index ? 'trailer-slide is-current' : 'trailer-slide'}
              role={carousel ? 'group' : undefined}
              aria-roledescription={carousel ? t('discover.detail.trailerSlide') : undefined}
              aria-label={carousel ? t('discover.detail.trailerPosition', { n: i + 1, count }) : undefined}
            >
              {linkOnly ? (
                <a className="trailer-tile" href={youtubeWatchUrl(video.key)} target="_blank" rel="noopener noreferrer" aria-label={t('discover.detail.watchOnYouTube', { name, type })}>
                  <TrailerFace thumbUrl={thumbUrl} />
                </a>
              ) : playing === i && i === index ? (
                <div className="trailer-frame">
                  <iframe
                    src={youtubeEmbedUrl(video.key)}
                    title={t('discover.detail.trailerFrame', { name })}
                    referrerPolicy="strict-origin-when-cross-origin"
                    allow="autoplay; encrypted-media; picture-in-picture; fullscreen"
                    allowFullScreen
                  />
                </div>
              ) : (
                <button
                  type="button"
                  className="trailer-tile"
                  aria-label={t('discover.detail.playTrailer', { name, type })}
                  onClick={() => {
                    if (i !== index) go(i);
                    setPlaying(i);
                  }}
                >
                  <TrailerFace thumbUrl={thumbUrl} />
                </button>
              )}
              <p className="trailer-caption">
                <span className="trailer-name">{name}</span> <span className="trailer-type">{type}</span>
              </p>
            </div>
          );
        })}
      </div>
    </section>
  );
}

function TrailerFace({ thumbUrl }: { readonly thumbUrl: string | null }) {
  const { baseUrl } = useServices();
  return (
    <span className="trailer-thumb">
      {thumbUrl !== null && <img src={imageUrl(baseUrl, thumbUrl)} alt="" loading="lazy" decoding="async" />}
      <span className="trailer-play" aria-hidden="true">
        <Icon d={iconPaths.play} size={40} filled />
      </span>
    </span>
  );
}
