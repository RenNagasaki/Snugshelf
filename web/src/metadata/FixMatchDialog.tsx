import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { ApiError } from '../api/problem';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { ErrorText, Field } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { imageUrl, itemKeys } from '../ui/items';
import { useLibraries, useLibraryTypes } from '../ui/libraries';
import { ListBones, Skeleton } from '../ui/Skeleton';
import { adminContentKeys } from './adminContentKeys';
import { useModalDialog } from '../ui/useModalDialog';
import { libraryProviders, manualMatchKeys, providersForKind, searchChoice, useMetadataProviders, type MetadataProviderView } from './providers';

type MatchCandidate = components['schemas']['MatchCandidate'];

/** Answers of the search after which only the ID entry is left (provider down, no active searching provider). */
const searchUnavailable: readonly string[] = ['metadata.provider_unavailable', 'metadata.no_provider'];

/** What the dialog needs of a movie or show: a content row or the item of the detail page. */
export interface FixMatchTarget {
  readonly id: string;
  readonly libraryId: string;
  readonly kind: string;
  readonly title: string;
  readonly year: number | string | null;
}

/** The metadata providers of the item's library that serve its kind (`[]` while loading). */
function useServingProviders(item: FixMatchTarget): MetadataProviderView[] {
  const libraries = useLibraries();
  const types = useLibraryTypes();
  const providers = useMetadataProviders();
  const library = libraries.data?.find((l) => l.id === item.libraryId);
  return providersForKind(libraryProviders(library, types.data?.get(library?.type ?? ''), providers.data), item.kind);
}

export interface Matched {
  readonly title: string;
  readonly jobId: string;
}

export function titleOf(item: { readonly title: string; readonly year: number | string | null }): string {
  return item.year === null ? item.title : `${item.title} (${String(item.year)})`;
}

/** Poster of a candidate (D120), served by Snugshelf from its provider. Without a poster or on an error a placeholder. */
export function CandidatePoster({ candidate }: { readonly candidate: MatchCandidate }) {
  const { t } = useTranslation();
  const { baseUrl } = useServices();
  const [failed, setFailed] = useState(false);
  const url = candidate.posterUrl ?? null;
  if (url === null || failed) {
    return <div className="candidate-poster placeholder" role="img" aria-label={t('admin.unmatched.noPoster')} />;
  }
  return (
    <img
      className="candidate-poster"
      src={imageUrl(baseUrl, url)}
      alt={t('admin.unmatched.posterOf', { title: candidate.title })}
      loading="lazy"
      onError={() => { setFailed(true); }}
    />
  );
}

/**
 * Fix match (D64, decision 7) as a modal `<dialog>` (background inert, Escape closes): search through
 * `GET /items/{id}/match/candidates` with a choice of the searching providers of the library when there is more than one,
 * taken over by `POST /items/{id}/match`. Without an active searching provider (409 `metadata.no_provider`) or on an
 * outage (503 `metadata.provider_unavailable`) the ID entry stays, its keys are the identity keys of the library's
 * providers. After a match the item and content queries reload.
 */
export function FixMatchDialog({ item, onMatched, onClose }: { readonly item: FixMatchTarget; readonly onMatched: (m: Matched) => void; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const { ref: dialog } = useModalDialog();
  const titleId = useId();
  const providerId = useId();
  const searchProviderId = useId();
  const serving = useServingProviders(item);
  const choice = searchChoice(serving);
  const keys = manualMatchKeys(serving);
  const [query, setQuery] = useState(item.title);
  const [year, setYear] = useState(item.year === null ? '' : String(item.year));
  const [search, setSearch] = useState<{ query: string; year: string }>({ query: '', year: '' });
  const [manual, setManual] = useState(false);
  // null: the API's default (the first active searching provider), so the first search needs no loaded provider list.
  const [searchProvider, setSearchProvider] = useState<string | null>(null);
  const [manualKey, setManualKey] = useState('');
  const [value, setValue] = useState('');
  const path = { id: item.id };
  const shownProvider = searchProvider ?? choice.preselected;
  const shownLabel = serving.find((p) => p.id === shownProvider)?.label;
  const key = manualKey === '' ? (keys[0] ?? '') : manualKey;
  const candidates = useQuery({
    queryKey: ['items', item.id, 'match-candidates', search, searchProvider],
    retry: false,
    queryFn: async () => {
      const yearNumber = Number(search.year);
      const params = {
        ...(search.query.trim() === '' ? {} : { query: search.query.trim() }),
        ...(search.year.trim() === '' || !Number.isInteger(yearNumber) ? {} : { year: yearNumber }),
        ...(searchProvider === null ? {} : { provider: searchProvider }),
      };
      return unwrap(await api.GET('/api/v1/items/{id}/match/candidates', { params: { path, query: params } }));
    },
  });
  const unavailable = candidates.error instanceof ApiError && searchUnavailable.includes(candidates.error.problem.code);
  const providerLabel = (id: string) => serving.find((p) => p.id === id)?.label ?? id;
  const match = useMutation({
    mutationFn: async (body: { provider: string; value: string }) =>
      unwrap(await api.POST('/api/v1/items/{id}/match', { params: { path }, body })),
    onSuccess: (accepted) => {
      void queries.invalidateQueries({ queryKey: adminContentKeys.all });
      void queries.invalidateQueries({ queryKey: itemKeys.detail(item.id) });
      onMatched({ title: titleOf(item), jobId: accepted.jobId });
    },
  });
  const submitSearch = (event: SyntheticEvent) => {
    event.preventDefault();
    setSearch({ query, year });
  };
  const submitManual = (event: SyntheticEvent) => {
    event.preventDefault();
    match.mutate({ provider: key, value: value.trim() });
  };
  const label = t('admin.unmatched.fixTitle', { title: titleOf(item) });
  return (
    <dialog
      ref={dialog}
      className="fix-match-dialog"
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault();
        onClose();
      }}
    >
      <div className="card-head">
        <h2 id={titleId}>{label}</h2>
        <IconButton icon="cross" label={t('actions.cancel')} tip="below" tipAlign="end" onClick={onClose} />
      </div>
      <form className="toolbar" onSubmit={submitSearch}>
        {choice.providers.length > 1 && (
          <div className="field">
            <label htmlFor={searchProviderId}>{t('admin.unmatched.searchProvider')}</label>
            <select id={searchProviderId} value={shownProvider ?? ''} onChange={(e) => { setSearchProvider(e.target.value); }}>
              {choice.providers.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.active ? p.label : t('admin.unmatched.providerInactive', { label: p.label })}
                </option>
              ))}
            </select>
          </div>
        )}
        <Field label={t('admin.unmatched.query')} value={query} onChange={(e) => { setQuery(e.target.value); }} />
        <Field label={t('admin.unmatched.year')} value={year} inputMode="numeric" onChange={(e) => { setYear(e.target.value); }} />
        <IconButton icon="search" label={shownLabel === undefined ? t('admin.unmatched.searchAny') : t('admin.unmatched.search', { provider: shownLabel })} submit />
      </form>
      {candidates.isPending && (
        <Skeleton>
          <ListBones rows={3} />
        </Skeleton>
      )}
      <ErrorText error={candidates.error} />
      {unavailable && <p className="hint">{t('admin.unmatched.noProviderHint')}</p>}
      {candidates.data?.length === 0 && <p>{t('admin.unmatched.noCandidates')}</p>}
      {candidates.data !== undefined && candidates.data.length > 0 && (
        <ul className="plain-list candidates" aria-label={t('admin.unmatched.candidates')}>
          {candidates.data.map((c) => (
            <li key={`${c.provider}:${c.id}`}>
              <CandidatePoster candidate={c} />
              <div>
                <p>
                  <strong>{titleOf(c)}</strong>
                  {c.originalTitle !== null && c.originalTitle !== c.title && <span className="hint"> · {c.originalTitle}</span>}
                  <span className="hint"> · {providerLabel(c.provider)} {c.id}</span>
                </p>
                {c.overview !== null && <p className="hint">{c.overview}</p>}
                <IconButton icon="check" label={t('admin.unmatched.chooseFor', { title: titleOf(c) })} disabled={match.isPending} onClick={() => { match.mutate({ provider: c.provider, value: c.id }); }} />
              </div>
            </li>
          ))}
        </ul>
      )}
      {unavailable || manual ? (
        <form onSubmit={submitManual} aria-label={t('admin.unmatched.byId')}>
          <h3>{t('admin.unmatched.byId')}</h3>
          <div className="toolbar">
            <div className="field">
              <label htmlFor={providerId}>{t('admin.unmatched.provider')}</label>
              <select id={providerId} value={key} onChange={(e) => { setManualKey(e.target.value); }}>
                {keys.map((k) => (
                  <option key={k} value={k}>
                    {t(`admin.unmatched.providers.${k}`, { defaultValue: providerLabel(k) })}
                  </option>
                ))}
              </select>
            </div>
            <Field label={t('admin.unmatched.externalId')} value={value} required onChange={(e) => { setValue(e.target.value); }} />
            <IconButton icon="check" label={t('admin.unmatched.applyId')} submit disabled={match.isPending || key === ''} />
          </div>
          <p className="hint">{t('admin.unmatched.idHint')}</p>
        </form>
      ) : (
        <button type="button" className="link" onClick={() => { setManual(true); }}>
          {t('admin.unmatched.enterId')}
        </button>
      )}
      <ErrorText error={match.error} />
    </dialog>
  );
}
