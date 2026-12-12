import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Modal } from '../cleanup/Dialogs';
import { ErrorText } from '../ui/forms';
import { AdvancedFields, effectiveAdvanced } from './AdvancedFields';
import { useRequestCommand, useRequestOptions } from './api';
import { requestAdvanced, toDecision, type AdvancedDraft, type RequestTargetOptions, type RequestView } from './model';
import { IconButton } from '../ui/IconButton';

/**
 * Approval with optional changes (admins): request target, profile, root folder, tags and fewer seasons. Only changed
 * values go into the body; `version` guards against a parallel decision (409 `item.conflict`).
 */
export function ApproveDialog({ request, onClose }: { readonly request: RequestView; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const command = useRequestCommand();
  const requested = request.seasons === null ? null : request.seasons.map(Number).sort((a, b) => a - b);
  const [seasons, setSeasons] = useState<number[] | null>(requested);
  const [advanced, setAdvanced] = useState<AdvancedDraft | null>(null);
  const options = useRequestOptions(request.kind, request.is4K, true);
  const untouched = (targets: readonly RequestTargetOptions[] | undefined) => requestAdvanced(request, targets);
  const noSeason = seasons !== null && seasons.length === 0;
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (noSeason) return;
    const effective = advanced === null ? null : effectiveAdvanced(advanced, options.data?.targets, untouched);
    const target = options.data?.targets.find((x) => x.targetId === effective?.targetId);
    command.mutate({ action: 'approve', request, body: toDecision(request, effective, target, seasons) }, { onSuccess: onClose });
  };
  return (
    <Modal title={t('requests.admin.approveTitle', { title: request.title })} onClose={onClose}>
      <form className="request-form" noValidate onSubmit={submit}>
        {request.targetFallback && <p className="notice">{t('requests.admin.fallback')}</p>}
        {requested !== null && seasons !== null && (
          <fieldset className="request-seasons">
            <legend>{t('requests.admin.seasonsToSend')}</legend>
            {requested.map((n) => (
              <label key={n} className="choice">
                <input
                  type="checkbox"
                  checked={seasons.includes(n)}
                  onChange={(e) => {
                    setSeasons(e.target.checked ? [...seasons, n].sort((a, b) => a - b) : seasons.filter((x) => x !== n));
                  }}
                />
                {n === 0 ? t('requests.specials') : t('requests.seasonLabel', { n })}
              </label>
            ))}
          </fieldset>
        )}
        <AdvancedFields kind={request.kind} is4K={request.is4K} draft={advanced} untouched={untouched} onChange={setAdvanced} />
        {noSeason && (
          <p className="error" role="alert">
            {t('errors.media_request.season_invalid')}
          </p>
        )}
        <ErrorText error={command.error} />
        <div className="actions">
          <IconButton icon="check" label={t('requests.admin.approveSubmit')} submit disabled={noSeason || command.isPending} />
          <IconButton icon="cross" label={t('requests.cancel')} onClick={onClose} />
        </div>
      </form>
    </Modal>
  );
}
