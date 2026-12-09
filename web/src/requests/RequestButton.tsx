import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useMe } from '../ui/me';
import type { ItemSlotProps } from '../item/slots';
import { canOfferRequest, isUhdVersion, userRequestRights, type Availability, type Quality, type RequestKind } from './model';
import { RequestDialog } from './RequestDialog';

/** Button plus dialog; the dialog mounts only while open, so the title detail (TMDB) loads on demand. */
function DialogButton({
  kind,
  tmdbId,
  title,
  preferred,
  text,
  label,
  className,
}: {
  readonly kind: RequestKind;
  readonly tmdbId: string;
  readonly title: string;
  readonly preferred?: Quality;
  readonly text: string;
  readonly label?: string;
  readonly className?: string;
}) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" className={className} aria-label={label} onClick={() => { setOpen(true); }}>
        {text}
      </button>
      {open && (
        <RequestDialog
          kind={kind}
          tmdbId={tmdbId}
          title={title}
          {...(preferred === undefined ? {} : { preferred })}
          onClose={() => {
            setOpen(false);
          }}
        />
      )}
    </>
  );
}

/** "Request" on a Discover card, only while some quality the user may request is still open. */
export function CardRequestButton({
  kind,
  tmdbId,
  title,
  availability,
}: {
  readonly kind: RequestKind;
  readonly tmdbId: string;
  readonly title: string;
  readonly availability: Availability | null | undefined;
}) {
  const { t } = useTranslation();
  const me = useMe();
  if (!canOfferRequest(userRequestRights(me.data), availability)) return null;
  return (
    <DialogButton
      kind={kind}
      tmdbId={tmdbId}
      title={title}
      className="request-card-button"
      text={t('requests.request')}
      label={t('requests.requestTitle', { title })}
    />
  );
}

/**
 * Item slot `actions` of a movie or show with a TMDB id: "Request in 4K" (movies without a local 4K version) and
 * "Request missing seasons" (shows), each only with the matching right.
 */
export function ItemRequestAction({ item }: ItemSlotProps) {
  const { t } = useTranslation();
  const me = useMe();
  const tmdbId = item.externalIds.tmdb;
  if (tmdbId === undefined || tmdbId === '' || (item.kind !== 'movie' && item.kind !== 'show')) return null;
  const rights = userRequestRights(me.data);
  const kind: RequestKind = item.kind;
  const offerUhd = rights.canRequest4K && (kind === 'show' || !item.versions.some((v) => isUhdVersion(v.width, v.height)));
  const offerSeasons = kind === 'show' && rights.canRequest;
  if (!offerUhd && !offerSeasons) return null;
  return (
    <>
      {offerSeasons && <DialogButton kind={kind} tmdbId={tmdbId} title={item.title} preferred="standard" text={t('requests.itemActions.requestSeasons')} />}
      {offerUhd && <DialogButton kind={kind} tmdbId={tmdbId} title={item.title} preferred="uhd" text={t('requests.itemActions.requestUhd')} />}
    </>
  );
}
