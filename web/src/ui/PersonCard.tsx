import { Link } from '@tanstack/react-router';
import { useServices } from '../app/context';
import { imageUrl } from './items';
import './media.css';

export interface PersonCardProps {
  readonly id: string;
  readonly name: string;
  readonly photoUrl: string | null;
  /** Zweite Zeile, z. B. die Rolle oder die Zahl der Titel. */
  readonly detail?: string | null;
}

/**
 * Person als runde Karte mit Foto (D124), Link auf `/person/$id`. Das Foto kommt signiert über den Server (TMDB-
 * Durchreichung D120), ohne Foto die Initiale. Klasse `person-link`, damit die Pfeiltasten der Suche sie finden.
 */
export function PersonCard({ id, name, photoUrl, detail }: PersonCardProps) {
  const { baseUrl } = useServices();
  return (
    <Link to="/person/$id" params={{ id }} className="person-link">
      {photoUrl === null ? (
        <span className="person-photo person-photo-empty" aria-hidden="true">
          {name.slice(0, 1)}
        </span>
      ) : (
        <img className="person-photo" src={imageUrl(baseUrl, photoUrl)} alt="" loading="lazy" decoding="async" />
      )}
      <span className="person-name">{name}</span>
      {detail != null && detail !== '' && (
        <>
          {' '}
          <span className="person-detail">{detail}</span>
        </>
      )}
    </Link>
  );
}
