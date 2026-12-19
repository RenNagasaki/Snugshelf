import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import './skeleton.css';

/** Erst nach dieser Zeit wird ein Skelett sichtbar (D128 Stufe 3): Schnelles Laden blitzt sonst kurz grau auf. */
export const skeletonDelayMs = 150;

/** `true`, sobald `ms` seit dem Mount vergangen sind. */
export function useRevealAfter(ms: number): boolean {
  const [shown, setShown] = useState(ms <= 0);
  useEffect(() => {
    if (ms <= 0) return;
    const timer = setTimeout(() => {
      setShown(true);
    }, ms);
    return () => {
      clearTimeout(timer);
    };
  }, [ms]);
  return shown;
}

/**
 * Platzhalter in den Endmaßen der Seite statt „Lädt…“ (D128 Stufe 3). Er nimmt den Platz sofort ein (kein Sprung,
 * CLS), sichtbar wird er erst nach `skeletonDelayMs`. Für Screenreader steht dann „Lädt…“ darin.
 */
export function Skeleton({ children, className }: { readonly children: ReactNode; readonly className?: string }) {
  const { t } = useTranslation();
  const shown = useRevealAfter(skeletonDelayMs);
  const classes = ['skeleton', shown ? 'skeleton-shown' : null, className].filter(Boolean).join(' ');
  return (
    <div className={classes} aria-busy="true">
      <span className="sr-only">{t('app.loading')}</span>
      {children}
    </div>
  );
}

const range = (count: number) => Array.from({ length: count }, (_, i) => i);

/** Überschrift einer Seite oder Reihe. */
export function TitleBones({ size = 'page' }: { readonly size?: 'page' | 'row' | 'line' }) {
  return <div className={`bone bone-title bone-title-${size}`} />;
}

/** Reihe von Postern wie `HubRow` (10,5rem breit, 2:3, Titel und Untertitel). */
export function PosterRowBones({ count = 8, title = true }: { readonly count?: number; readonly title?: boolean }) {
  return (
    <div className="bones-section">
      {title && <TitleBones size="row" />}
      <div className="bones-poster-row">
        {range(count).map((i) => (
          <PosterBones key={i} />
        ))}
      </div>
    </div>
  );
}

function PosterBones() {
  return (
    <div className="bones-poster">
      <div className="bone media-poster" />
      <div className="bone bone-text" />
      <div className="bone bone-text bone-text-short" />
    </div>
  );
}

/** Raster von Postern wie `VirtualGrid` (Spalten ab 160 px, Abstand 16 px). */
export function PosterGridBones({ count = 12 }: { readonly count?: number }) {
  return (
    <div className="bones-poster-grid">
      {range(count).map((i) => (
        <PosterBones key={i} />
      ))}
    </div>
  );
}

/** Kacheln 16:9 mit Titel wie die Episodenliste. */
export function TileBones({ count = 4 }: { readonly count?: number }) {
  return (
    <div className="bones-tile-grid">
      {range(count).map((i) => (
        <div key={i} className="bones-poster">
          <div className="bone bone-text" />
          <div className="bone media-thumb" />
        </div>
      ))}
    </div>
  );
}

/** Bühne der Startseite (feste Höhe wie `.stage`). */
export function CarouselBones() {
  return <div className="bone bone-carousel" />;
}

/** Kopf der Detailseite wie `.item-head`: Poster 14rem, daneben Titel, Eckdaten, Knöpfe, Inhalt. */
export function DetailBones() {
  return (
    <div className="bones-detail">
      <div className="bones-detail-poster">
        <div className="bone media-poster" />
      </div>
      <div className="bones-detail-main">
        <TitleBones />
        <div className="bone bone-chips" />
        <div className="bone bone-actions" />
        {range(4).map((i) => (
          <div key={i} className="bone bone-text" />
        ))}
      </div>
    </div>
  );
}

/** Zeilen einer Liste oder Tabelle (Admin-Seiten, Playlists). */
export function ListBones({ rows = 5 }: { readonly rows?: number }) {
  return (
    <div className="bones-list">
      {range(rows).map((i) => (
        <div key={i} className="bone bone-list-row" />
      ))}
    </div>
  );
}

/** Allgemeines Skelett einer Seite: Überschrift und Liste (z. B. solange die Anmeldung noch prüft). */
export function PageSkeleton() {
  return (
    <Skeleton>
      <TitleBones />
      <ListBones />
    </Skeleton>
  );
}
