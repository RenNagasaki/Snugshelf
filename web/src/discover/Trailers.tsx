import { useEffect, useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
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

/**
 * Trailers of a Discover title (D149): a button over the title's own backdrop thumb (no YouTube thumbnail, so nothing
 * is fetched from Google before the click), the click puts the `youtube-nocookie` player in its place. With embedding
 * off or blocked by the CSP every trailer is a link to YouTube in a new tab.
 */
export function Trailers({ trailers, thumbUrl }: { readonly trailers: readonly DiscoverVideo[]; readonly thumbUrl: string | null }) {
  const { t } = useTranslation();
  const headingId = useId();
  const embed = useTrailerEmbedEnabled();
  const blocked = useFrameBlocked();
  const [playing, setPlaying] = useState<string | null>(null);
  if (trailers.length === 0) return null;
  const linkOnly = !embed || blocked;
  return (
    <section className="discover-trailers" aria-labelledby={headingId}>
      <h3 id={headingId}>{t('discover.detail.trailers')}</h3>
      <ul className="trailer-row">
        {trailers.map((video) => {
          const name = video.name ?? t('discover.detail.trailer');
          const type = t(`discover.detail.videoTypes.${video.type}`, { defaultValue: video.type });
          return (
            <li key={video.key}>
              {linkOnly ? (
                <a className="trailer-tile" href={youtubeWatchUrl(video.key)} target="_blank" rel="noopener noreferrer" aria-label={t('discover.detail.watchOnYouTube', { name, type })}>
                  <TrailerFace thumbUrl={thumbUrl} name={name} type={type} />
                </a>
              ) : playing === video.key ? (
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
                    setPlaying(video.key);
                  }}
                >
                  <TrailerFace thumbUrl={thumbUrl} name={name} type={type} />
                </button>
              )}
            </li>
          );
        })}
      </ul>
    </section>
  );
}

function TrailerFace({ thumbUrl, name, type }: { readonly thumbUrl: string | null; readonly name: string; readonly type: string }) {
  const { baseUrl } = useServices();
  return (
    <>
      <span className="trailer-thumb">
        {thumbUrl !== null && <img src={imageUrl(baseUrl, thumbUrl)} alt="" loading="lazy" decoding="async" />}
        <span className="trailer-play" aria-hidden="true">
          <Icon d={iconPaths.play} size={28} filled />
        </span>
      </span>
      <span className="trailer-name">{name}</span>
      <span className="trailer-type">{type}</span>
    </>
  );
}
