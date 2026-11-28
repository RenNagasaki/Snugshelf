import { Image } from './Image';
import type { ItemImage } from './items';
import { useBackdropEnabled } from './presentation';
import './media.css';

/**
 * Großes, unscharfes Bild hinter der ganzen Seite (D121): fest am Fenster, hinter dem Inhalt, ohne Bedeutung für
 * Screenreader. Ein neues Bild blendet über `key` neu ein. Abschaltbar in den Server-Einstellungen (D125).
 */
export function PageBackdrop({ image }: { readonly image: ItemImage | null }) {
  return image === null ? null : <EnabledBackdrop image={image} />;
}

/** Fragt die Einstellung erst, wenn es ein Bild gibt. */
function EnabledBackdrop({ image }: { readonly image: ItemImage }) {
  const enabled = useBackdropEnabled();
  if (!enabled) return null;
  return (
    <div className="page-backdrop" aria-hidden="true" key={image.id}>
      <Image image={image} alt="" ratio="backdrop" sizes="50vw" className="page-backdrop-image" />
    </div>
  );
}
