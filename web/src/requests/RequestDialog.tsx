import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Modal } from '../cleanup/Dialogs';
import { Tag } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { AdvancedFields, effectiveAdvanced } from './AdvancedFields';
import { useCreateRequest, useDiscoverTitle, useRequestOptions } from './api';
import {
  allChecked,
  allSeasons,
  initialQuality,
  is4KOf,
  qualityChoices,
  quotaRemaining,
  seasonChoices,
  seasonList,
  toggleSeason,
  toRequestCreate,
  validateRequestDraft,
  type AdvancedDraft,
  type DiscoverTitleView,
  type Quality,
  type RequestKind,
  type RequestView,
  type SeasonChoice,
} from './model';
import './requests.css';

export interface RequestDialogProps {
  readonly kind: RequestKind;
  readonly tmdbId: string;
  readonly title: string;
  /** Quality to start with when it can be requested (item page: "Request in 4K"). */
  readonly preferred?: Quality;
  readonly onClose: () => void;
}

/**
 * Request dialog (D146): quality, seasons of a show, advanced choices with the right, the remaining quota and the
 * result (sent or waiting for approval). Used by the Discover card and the item page.
 */
export function RequestDialog({ kind, tmdbId, title, preferred, onClose }: RequestDialogProps) {
  const { t } = useTranslation();
  const detail = useDiscoverTitle(kind, tmdbId);
  return (
    <Modal title={t('requests.dialogTitle', { title })} onClose={onClose}>
      <div className="request-dialog">
        {detail.isPending && <p>{t('requests.loading')}</p>}
        <ErrorText error={detail.error} />
        {detail.data !== undefined && <RequestForm view={detail.data} preferred={preferred} onClose={onClose} />}
        {detail.data === undefined && (
          <div className="actions">
            <button type="button" onClick={onClose}>
              {t('requests.close')}
            </button>
          </div>
        )}
      </div>
    </Modal>
  );
}

function SeasonPicker({
  choices,
  selected,
  onChange,
}: {
  readonly choices: readonly SeasonChoice[];
  readonly selected: readonly number[];
  readonly onChange: (seasons: number[]) => void;
}) {
  const { t } = useTranslation();
  const all = allSeasons(choices);
  return (
    <fieldset className="request-seasons">
      <legend>{t('requests.seasons')}</legend>
      <label className="choice">
        <input
          type="checkbox"
          checked={allChecked(selected, choices)}
          disabled={all.length === 0}
          onChange={(e) => {
            onChange(e.target.checked ? [...new Set([...selected, ...all])].sort((a, b) => a - b) : selected.filter((n) => !all.includes(n)));
          }}
        />
        {t('requests.allSeasons')}
      </label>
      {choices.map((season) => (
        <label key={season.number} className="choice request-season">
          <input
            type="checkbox"
            checked={selected.includes(season.number)}
            disabled={season.blocked !== null}
            onChange={(e) => {
              onChange(toggleSeason(selected, choices, season.number, e.target.checked));
            }}
          />
          <span>{season.number === 0 ? t('requests.specials') : t('requests.seasonLabel', { n: season.number })}</span>
          <span className="hint">{t('requests.episodeCount', { count: season.episodeCount })}</span>
          {season.state !== 'none' && <Tag tone={season.state === 'available' ? 'ok' : 'info'}>{t(`requests.seasonStates.${season.state}`)}</Tag>}
        </label>
      ))}
    </fieldset>
  );
}

function RequestResult({ request, onClose }: { readonly request: RequestView; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const seasons = seasonList(request.seasons);
  return (
    <div className="request-result" role="status">
      <p>{t(`requests.result.${request.status}`)}</p>
      {seasons !== null && <p>{t('requests.result.seasons', { list: seasons })}</p>}
      {request.failureCode !== null && <p className="error">{t(`errors.${request.failureCode}`)}</p>}
      <div className="actions">
        <button type="button" onClick={onClose}>
          {t('requests.close')}
        </button>
      </div>
    </div>
  );
}

function RequestForm({ view, preferred, onClose }: { readonly view: DiscoverTitleView; readonly preferred: Quality | undefined; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const qualityName = useId();
  const choices = qualityChoices(view);
  const [quality, setQuality] = useState<Quality | null>(() => initialQuality(choices, preferred));
  const seasonsOf = (q: Quality | null) => (view.kind === 'show' && q !== null ? seasonChoices(view.seasons, q) : []);
  const [seasons, setSeasons] = useState<number[]>(() => allSeasons(seasonsOf(quality)));
  const [advancedOpen, setAdvancedOpen] = useState(false);
  const [advanced, setAdvanced] = useState<AdvancedDraft | null>(null);
  const create = useCreateRequest();
  const options = useRequestOptions(view.kind, quality === 'uhd', advancedOpen && quality !== null);
  if (create.data !== undefined) return <RequestResult request={create.data} onClose={onClose} />;

  const kind = view.kind;
  const effective = advancedOpen ? effectiveAdvanced(advanced, options.data?.targets) : null;
  const draft = { kind, tmdbId: view.tmdbId, quality, seasons, advanced: effective };
  const problems = choices.length === 0 ? ['media_request.forbidden'] : quality === null ? [] : validateRequestDraft(draft, view);
  const remaining = quotaRemaining(view.rights, kind);
  const autoApprove = quality === 'uhd' ? view.rights.autoApprove4K : view.rights.autoApprove;
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (quality === null || problems.length > 0) return;
    const target = options.data?.targets.find((x) => x.targetId === effective?.targetId);
    create.mutate(toRequestCreate(draft, target));
  };
  const pickQuality = (next: Quality) => {
    setQuality(next);
    setSeasons(allSeasons(seasonsOf(next)));
    setAdvanced(null);
  };
  return (
    <form className="request-form" noValidate onSubmit={submit}>
      {choices.length > 0 && (
        <fieldset className="request-quality">
          <legend>{t('requests.quality')}</legend>
          {choices.map((choice) => (
            <label key={choice.quality} className="choice">
              <input
                type="radio"
                name={qualityName}
                value={choice.quality}
                checked={quality === choice.quality}
                disabled={choice.blocked !== null}
                onChange={() => {
                  pickQuality(choice.quality);
                }}
              />
              {t(`requests.qualities.${choice.quality}`)}
              {choice.blocked !== null && <span className="hint">{t(`requests.qualityBlocked.${choice.blocked}`)}</span>}
            </label>
          ))}
        </fieldset>
      )}
      {quality === null && choices.length > 0 && <p>{t('requests.nothingLeft')}</p>}
      {quality !== null && kind === 'show' && <SeasonPicker choices={seasonsOf(quality)} selected={seasons} onChange={setSeasons} />}
      {quality !== null && view.rights.canRequestAdvanced && (
        <details
          className="request-more"
          open={advancedOpen}
          onToggle={(e) => {
            setAdvancedOpen(e.currentTarget.open);
          }}
        >
          <summary>{t('requests.advanced')}</summary>
          {advancedOpen && <AdvancedFields kind={kind} is4K={is4KOf(quality)} draft={advanced} onChange={setAdvanced} />}
        </details>
      )}
      {quality !== null && remaining !== null && (
        <p className="hint">{t(kind === 'movie' ? 'requests.quotaMovies' : 'requests.quotaSeasons', { count: remaining })}</p>
      )}
      {quality !== null && <p className="hint">{t(autoApprove ? 'requests.autoApprove' : 'requests.needsApproval')}</p>}
      {problems.map((code) => (
        <p key={code} className="error" role="alert">
          {t(`errors.${code}`)}
        </p>
      ))}
      <ErrorText error={create.error} />
      <div className="actions">
        {quality !== null && (
          <button type="submit" disabled={problems.length > 0 || create.isPending}>
            {create.isPending ? t('requests.sending') : t('requests.submit')}
          </button>
        )}
        <button type="button" onClick={onClose}>
          {t('requests.cancel')}
        </button>
      </div>
    </form>
  );
}
