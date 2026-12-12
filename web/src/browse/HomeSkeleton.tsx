import { readCachedAppearance } from '../ui/appearance';
import { CarouselBones, PosterRowBones, Skeleton, TitleBones } from '../ui/Skeleton';
import { readHomeShape, type HomeShape } from './home';
import './browse.css';

const range = (count: number) => Array.from({ length: count }, (_, i) => i);

/** Skelett der Startseite in der zuletzt gesehenen Form (D128 Stufe 3), `welcome` mit Platz für die Begrüßung. */
export function HomeSkeleton({ shape, welcome = false }: { readonly shape: HomeShape; readonly welcome?: boolean }) {
  return (
    <Skeleton>
      {welcome && <TitleBones size="line" />}
      {shape.carousel && <CarouselBones />}
      {shape.continue && <div className="bone bone-continue" />}
      {shape.fresh > 0 && (
        <div className="bones-section">
          <TitleBones />
          {range(shape.fresh).map((i) => (
            <PosterRowBones key={i} />
          ))}
        </div>
      )}
      {range(shape.rows).map((i) => (
        <PosterRowBones key={i} />
      ))}
    </Skeleton>
  );
}

/**
 * Solange die Anmeldung prüft (`RequireAuth`): Form aus dem lokalen Speicher, Karussell laut letztem Erscheinungsbild.
 * The library Start tab passes `welcome={false}`: it has no greeting.
 */
export function HomeRouteSkeleton({ welcome = true }: { readonly welcome?: boolean }) {
  return <HomeSkeleton shape={readHomeShape(readCachedAppearance().homeHero)} welcome={welcome} />;
}
