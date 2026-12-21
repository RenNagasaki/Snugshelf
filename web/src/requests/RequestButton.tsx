import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { isFeatureUnavailable } from '../discover/catalogueLists';
import type { ItemSlotProps } from '../item/slots';
import { useDisclosure } from '../ui/disclosure';
import { useErrorText } from '../ui/forms';
import { Icon, iconPaths } from '../ui/icons';
import { useMe } from '../ui/me';
import { useDiscoverTitle, useSendRequest } from './api';
import {
  cardOffer,
  isDone,
  itemOffer,
  menuChoices,
  outcomeKey,
  qualities,
  userRequestRights,
  type Availability,
  type Quality,
  type QuickErrorReason,
  type QuickOutcome,
  type RequestKind,
} from './model';
import { RequestDialog } from './RequestDialog';
import './requests.css';

function useErrorMessage() {
  const { t } = useTranslation();
  const errorText = useErrorText();
  return (reason: QuickErrorReason): string => {
    switch (reason.kind) {
      case 'failed':
        return reason.code === null ? t('requests.quick.failed') : t(`errors.${reason.code}`, { defaultValue: t('requests.quick.failed') });
      case 'local':
        return t(`errors.${reason.code}`);
      case 'error':
        return errorText(reason.error);
    }
  };
}

function StateIcon({ outcome }: { readonly outcome: QuickOutcome | null }) {
  if (outcome === null) return null;
  return outcome.state === 'error' ? (
    <span className="request-state-error">
      <Icon d={iconPaths.cross} size={16} />
    </span>
  ) : (
    <span className="request-state-ok">
      <Icon d={iconPaths.check} size={16} />
    </span>
  );
}

/**
 * Request button with the menu "Standard", "4K", "Custom": the first two request at once, "Custom" opens the dialog.
 * The button shows the send state and keeps the outcome while it is mounted, also after the offer has closed. It is
 * left out once the title answers `requestable` other than true (D169 (5)) or 409 `feature.unavailable`; `eager`
 * loads the title at once and shows the button only then (single title pages), cards load it when the menu opens.
 */
function RequestButton({
  kind,
  catalogueId,
  title,
  offered,
  className,
  eager = false,
}: {
  readonly kind: RequestKind;
  readonly catalogueId: string;
  readonly title: string;
  readonly offered: readonly Quality[];
  readonly className?: string;
  readonly eager?: boolean;
}) {
  const { t } = useTranslation();
  const errorMessage = useErrorMessage();
  const { open, menuId, boxRef, toggleRef, onKeyDown, onToggle } = useDisclosure();
  const [dialogOpen, setDialogOpen] = useState(false);
  const { quick, submit, outcome, sending } = useSendRequest(kind, catalogueId);
  const detail = useDiscoverTitle(kind, catalogueId, eager || open || outcome !== null);
  const refused = isFeatureUnavailable(detail.error) || (detail.data !== undefined && detail.data.requestable !== true);
  if (outcome === null && (offered.length === 0 || refused || (eager && detail.isPending))) return null;

  const shown = qualities.filter((q) => offered.includes(q) || outcome?.quality === q);
  const choices = menuChoices(shown, detail.data);
  const done = isDone(outcome);
  const exhausted = done && detail.data !== undefined && choices.every((c) => c.blocked !== null);
  const inert = sending || exhausted;
  const firstOpen = choices.find((c) => c.blocked === null)?.quality;
  const stateText = outcome !== null && outcome.state !== 'error' ? t(outcomeKey(outcome)) : null;
  const closeMenu = () => {
    onToggle();
    toggleRef.current?.focus();
  };
  return (
    <div className="request-button-box" ref={boxRef} onKeyDown={onKeyDown}>
      <button
        ref={toggleRef}
        type="button"
        className={className === undefined ? 'request-button' : `request-button ${className}`}
        aria-expanded={open}
        aria-controls={menuId}
        aria-busy={sending}
        aria-disabled={inert ? true : undefined}
        onClick={() => {
          if (!inert) onToggle();
        }}
      >
        {sending ? <span className="request-spinner" aria-hidden="true" /> : <StateIcon outcome={outcome} />}
        {stateText ?? t('requests.request')}{' '}
        <span className="sr-only">{title}</span>
      </button>
      <span className="sr-only" role="status">
        {sending ? t('requests.sending') : (stateText ?? '')}
      </span>
      <div id={menuId} className="request-menu" hidden={!open}>
        {choices.map((choice) => (
          <button
            key={choice.quality}
            type="button"
            disabled={choice.blocked !== null}
            onClick={() => {
              closeMenu();
              void quick(choice.quality);
            }}
          >
            {t(`requests.menu.${choice.quality}`)}
            {choice.blocked !== null && (
              <>
                {' '}
                <span className="hint">{t(`requests.qualityBlocked.${choice.blocked}`)}</span>
              </>
            )}
          </button>
        ))}
        <button
          type="button"
          aria-haspopup="dialog"
          onClick={() => {
            closeMenu();
            setDialogOpen(true);
          }}
        >
          {t('requests.menu.custom')}
        </button>
      </div>
      {outcome?.state === 'error' && (
        <p className="request-error" role="alert">
          {errorMessage(outcome.reason)}
        </p>
      )}
      {dialogOpen && (
        <RequestDialog
          kind={kind}
          catalogueId={catalogueId}
          title={title}
          {...(firstOpen === undefined ? {} : { preferred: firstOpen })}
          onSubmit={(body, quality) => {
            void submit(body, quality);
          }}
          onClose={() => {
            setDialogOpen(false);
            toggleRef.current?.focus();
          }}
        />
      )}
    </div>
  );
}

/**
 * Request button of a Discover title: the qualities the user may request that are not there or requested yet. `detail`
 * is the Discover detail page, sized like the item page buttons.
 */
export function CardRequestButton({
  kind,
  catalogueId,
  title,
  availability,
  variant = 'card',
}: {
  readonly kind: RequestKind;
  readonly catalogueId: string;
  readonly title: string;
  readonly availability: Availability | null | undefined;
  readonly variant?: 'card' | 'detail';
}) {
  const me = useMe();
  const rights = userRequestRights(me.data);
  if (!rights.canRequest && !rights.canRequest4K) return null;
  const offered = cardOffer(rights, availability);
  return variant === 'card' ? (
    <RequestButton kind={kind} catalogueId={catalogueId} title={title} offered={offered} className="request-card-button" />
  ) : (
    <RequestButton kind={kind} catalogueId={catalogueId} title={title} offered={offered} eager />
  );
}

/** Item slot `actions` of a movie or show with a catalogue id: the same button, offering what the shelf lacks. */
export function ItemRequestAction({ item, title }: ItemSlotProps) {
  const me = useMe();
  if (item === undefined) {
    if (title.catalogueId === undefined || title.catalogueId === '' || (title.kind !== 'movie' && title.kind !== 'show')) return null;
    return <CardRequestButton kind={title.kind} catalogueId={title.catalogueId} title={title.name ?? ''} availability={title.availability} variant="detail" />;
  }
  const catalogueId = item.catalogueId;
  if (catalogueId === null || (item.kind !== 'movie' && item.kind !== 'show')) return null;
  const rights = userRequestRights(me.data);
  if (!rights.canRequest && !rights.canRequest4K) return null;
  return <RequestButton kind={item.kind} catalogueId={catalogueId} title={item.title} offered={itemOffer(rights, item.kind, item.versions)} eager />;
}
