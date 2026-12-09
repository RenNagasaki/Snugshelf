import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { Icon, iconLabel, iconPaths } from '../ui/icons';
import { imageUrl } from '../ui/items';
import type { DiscoverImage } from './discover';

/**
 * Backdrops and posters of a Discover title (D149): a row that scrolls by CSS alone, a click opens the large view in a
 * modal dialog that steps with buttons and arrow keys; Escape closes it and the focus goes back to the thumb.
 */
export function Gallery({ images, title }: { readonly images: readonly DiscoverImage[]; readonly title: string }) {
  const { t } = useTranslation();
  const { baseUrl } = useServices();
  const headingId = useId();
  const [open, setOpen] = useState<{ readonly opener: number; readonly index: number } | null>(null);
  const thumbs = useRef<(HTMLButtonElement | null)[]>([]);
  if (images.length === 0) return null;
  const count = images.length;
  return (
    <section className="discover-gallery" aria-labelledby={headingId}>
      <h3 id={headingId}>{t('discover.detail.gallery')}</h3>
      <ul className="gallery-row">
        {images.map((image, i) => (
          <li key={image.url}>
            <button
              ref={(el) => {
                thumbs.current[i] = el;
              }}
              type="button"
              className={image.kind === 'poster' ? 'gallery-thumb gallery-thumb-poster' : 'gallery-thumb'}
              aria-haspopup="dialog"
              aria-label={t('discover.detail.openImage', { n: i + 1, total: count })}
              onClick={() => {
                setOpen({ opener: i, index: i });
              }}
            >
              <img src={imageUrl(baseUrl, image.thumbUrl)} alt="" loading="lazy" decoding="async" />
            </button>
          </li>
        ))}
      </ul>
      {open !== null && (
        <Lightbox
          images={images}
          index={open.index}
          title={title}
          onIndex={(index) => {
            setOpen({ ...open, index });
          }}
          onClose={() => {
            setOpen(null);
            thumbs.current[open.opener]?.focus();
          }}
        />
      )}
    </section>
  );
}

function Lightbox({
  images,
  index,
  title,
  onIndex,
  onClose,
}: {
  readonly images: readonly DiscoverImage[];
  readonly index: number;
  readonly title: string;
  readonly onIndex: (index: number) => void;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation();
  const { baseUrl } = useServices();
  const dialog = useRef<HTMLDialogElement>(null);
  const headingId = useId();
  useEffect(() => {
    const element = dialog.current;
    if (element === null) return;
    // jsdom has no showModal.
    if (typeof element.showModal === 'function') element.showModal();
    else element.setAttribute('open', '');
    return () => {
      if (element.open && typeof element.close === 'function') element.close();
    };
  }, []);
  const count = images.length;
  const step = (delta: number) => {
    onIndex((index + delta + count) % count);
  };
  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
      event.preventDefault();
      step(event.key === 'ArrowLeft' ? -1 : 1);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      onClose();
    }
  };
  const image = images[index];
  if (image === undefined) return null;
  const position = { n: index + 1, total: count };
  return (
    <dialog
      ref={dialog}
      className="discover-lightbox"
      aria-labelledby={headingId}
      onKeyDown={onKeyDown}
      onCancel={(event) => {
        event.preventDefault();
        onClose();
      }}
    >
      <div className="lightbox-head">
        <h3 id={headingId}>{t('discover.detail.galleryOf', { title })}</h3>
        <button type="button" onClick={onClose}>
          {t('discover.detail.close')}
        </button>
      </div>
      <img
        className={image.kind === 'poster' ? 'lightbox-image lightbox-image-poster' : 'lightbox-image'}
        src={imageUrl(baseUrl, image.url)}
        alt={t('discover.detail.imageOf', { ...position, title })}
      />
      <div className="lightbox-nav">
        <button
          type="button"
          className="icon-button"
          {...iconLabel(t('discover.detail.previousImage'))}
          disabled={count < 2}
          onClick={() => {
            step(-1);
          }}
        >
          <Icon d={iconPaths.previous} />
        </button>
        <p className="lightbox-count" role="status" aria-live="polite">
          {t('discover.detail.imageCount', position)}
        </p>
        <button
          type="button"
          className="icon-button"
          {...iconLabel(t('discover.detail.nextImage'))}
          disabled={count < 2}
          onClick={() => {
            step(1);
          }}
        >
          <Icon d={iconPaths.next} />
        </button>
      </div>
    </dialog>
  );
}
