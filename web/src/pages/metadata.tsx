import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { ApiError } from '../api/problem';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { ErrorText, Field, Notice } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { imageUrl } from '../ui/items';
import { JobStatus } from '../ui/jobStatus';
import { isBrowsableLibrary, useLibraries } from '../ui/libraries';
import { ListBones, Skeleton } from '../ui/Skeleton';
import { PageHeader } from '../ui/blocks';

type ItemView = components['schemas']['ItemView'];
type MatchCandidate = components['schemas']['MatchCandidate'];
type ItemPage = components['schemas']['ItemPage'];

/** Anbieter, die `POST /items/{id}/match` annimmt (`item.match_invalid` sonst). */
const providers = ['tmdb', 'imdb', 'tvdb'] as const;

interface Matched {
  readonly title: string;
  readonly jobId: string;
}

function titleOf(item: { readonly title: string; readonly year: number | string | null }): string {
  return item.year === null ? item.title : `${item.title} (${String(item.year)})`;
}

/** Poster eines Kandidaten (D120), Snugshelf reicht es von TMDB durch. Ohne Poster oder bei einem Fehler ein Platzhalter. */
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
 * Fix-Match (D64): TMDB-Suche über `GET /items/{id}/match/candidates`, Übernahme per `POST /items/{id}/match`. Ohne
 * TMDB-Key oder bei Ausfall (503 `metadata.provider_unavailable`) bleibt die Eingabe einer ID.
 */
function FixMatch({ item, onMatched, onClose }: { readonly item: ItemView; readonly onMatched: (m: Matched) => void; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const providerId = useId();
  const [query, setQuery] = useState(item.title);
  const [year, setYear] = useState(item.year === null ? '' : String(item.year));
  const [search, setSearch] = useState<{ query: string; year: string }>({ query: '', year: '' });
  const [manual, setManual] = useState(false);
  const [provider, setProvider] = useState<string>('tmdb');
  const [value, setValue] = useState('');
  const path = { id: item.id };
  const candidates = useQuery({
    queryKey: ['items', item.id, 'match-candidates', search],
    retry: false,
    queryFn: async () => {
      const yearNumber = Number(search.year);
      const params = {
        ...(search.query.trim() === '' ? {} : { query: search.query.trim() }),
        ...(search.year.trim() === '' || !Number.isInteger(yearNumber) ? {} : { year: yearNumber }),
      };
      return unwrap(await api.GET('/api/v1/items/{id}/match/candidates', { params: { path, query: params } }));
    },
  });
  const unavailable = candidates.error instanceof ApiError && candidates.error.problem.code === 'metadata.provider_unavailable';
  const match = useMutation({
    mutationFn: async (body: { provider: string; value: string }) =>
      unwrap(await api.POST('/api/v1/items/{id}/match', { params: { path }, body })),
    onSuccess: (accepted) => {
      void queries.invalidateQueries({ queryKey: ['libraries', item.libraryId, 'unmatched'] });
      onMatched({ title: titleOf(item), jobId: accepted.jobId });
    },
  });
  const submitSearch = (event: SyntheticEvent) => {
    event.preventDefault();
    setSearch({ query, year });
  };
  const submitManual = (event: SyntheticEvent) => {
    event.preventDefault();
    match.mutate({ provider, value: value.trim() });
  };
  const choose = (c: MatchCandidate) => {
    match.mutate({ provider: c.provider, value: c.id });
  };
  const label = t('admin.unmatched.fixTitle', { title: titleOf(item) });
  return (
    <div className="card wide-card" role="region" aria-label={label}>
      <h3>{label}</h3>
      <form className="toolbar" onSubmit={submitSearch}>
        <Field label={t('admin.unmatched.query')} value={query} onChange={(e) => { setQuery(e.target.value); }} />
        <Field label={t('admin.unmatched.year')} value={year} inputMode="numeric" onChange={(e) => { setYear(e.target.value); }} />
        <button type="submit">{t('admin.unmatched.search')}</button>
      </form>
      {candidates.isPending && (
        <Skeleton>
          <ListBones rows={3} />
        </Skeleton>
      )}
      {!unavailable && <ErrorText error={candidates.error} />}
      {unavailable && (
        <>
          <ErrorText error={candidates.error} />
          <p className="hint">{t('admin.unmatched.noProviderHint')}</p>
        </>
      )}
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
                  <span className="hint"> · {c.provider} {c.id}</span>
                </p>
                {c.overview !== null && <p className="hint">{c.overview}</p>}
                <button type="button" disabled={match.isPending} onClick={() => { choose(c); }} aria-label={t('admin.unmatched.chooseFor', { title: titleOf(c) })}>
                  {t('admin.unmatched.choose')}
                </button>
              </div>
            </li>
          ))}
        </ul>
      )}
      {unavailable || manual ? (
        <form onSubmit={submitManual} aria-label={t('admin.unmatched.byId')}>
          <h4>{t('admin.unmatched.byId')}</h4>
          <div className="toolbar">
            <div className="field">
              <label htmlFor={providerId}>{t('admin.unmatched.provider')}</label>
              <select id={providerId} value={provider} onChange={(e) => { setProvider(e.target.value); }}>
                {providers.map((p) => (
                  <option key={p} value={p}>
                    {t(`admin.unmatched.providers.${p}`)}
                  </option>
                ))}
              </select>
            </div>
            <Field label={t('admin.unmatched.externalId')} value={value} required onChange={(e) => { setValue(e.target.value); }} />
            <button type="submit" disabled={match.isPending}>
              {t('admin.unmatched.applyId')}
            </button>
          </div>
          <p className="hint">{t('admin.unmatched.idHint')}</p>
        </form>
      ) : (
        <button type="button" className="link" onClick={() => { setManual(true); }}>
          {t('admin.unmatched.enterId')}
        </button>
      )}
      <ErrorText error={match.error} />
      <div className="actions">
        <button type="button" onClick={onClose}>
          {t('actions.cancel')}
        </button>
      </div>
    </div>
  );
}

/** Ungematcht je Bibliothek (`GET /libraries/{id}/unmatched`, Seiten über `nextCursor`). */
export function AdminUnmatchedPage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const libraryId = useId();
  const libraries = useLibraries();
  const usable = libraries.data?.filter((l) => l.deletingAt === null && isBrowsableLibrary(l)) ?? [];
  const [chosen, setChosen] = useState('');
  const selected = usable.find((l) => l.id === chosen) ?? usable[0];
  const [open, setOpen] = useState<string | null>(null);
  const [matched, setMatched] = useState<Matched | null>(null);
  const items = useInfiniteQuery({
    queryKey: ['libraries', selected?.id ?? '', 'unmatched'],
    enabled: selected !== undefined,
    initialPageParam: null as string | null,
    getNextPageParam: (last: ItemPage) => last.nextCursor,
    queryFn: async ({ pageParam }): Promise<ItemPage> =>
      unwrap(
        await api.GET('/api/v1/libraries/{id}/unmatched', {
          params: { path: { id: selected?.id ?? '' }, query: pageParam === null ? {} : { cursor: pageParam } },
        }),
      ),
  });
  const list = items.data?.pages.flatMap((p) => p.items) ?? [];
  return (
    <section>
      <PageHeader title={t('admin.unmatched.title')} />
      <ErrorText error={libraries.error ?? items.error} />
      {libraries.data !== undefined && usable.length === 0 && <p>{t('admin.unmatched.noLibraries')}</p>}
      {selected !== undefined && (
        <div className="field">
          <label htmlFor={libraryId}>{t('admin.unmatched.library')}</label>
          <select
            id={libraryId}
            value={selected.id}
            onChange={(e) => {
              setChosen(e.target.value);
              setOpen(null);
            }}
          >
            {usable.map((l) => (
              <option key={l.id} value={l.id}>
                {l.name}
              </option>
            ))}
          </select>
        </div>
      )}
      {matched !== null && (
        <>
          <Notice>{t('admin.unmatched.matched', { title: matched.title })}</Notice>
          <JobStatus key={matched.jobId} id={matched.jobId} label={t('admin.unmatched.refreshJob')} />
        </>
      )}
      {items.isSuccess && list.length === 0 && <p>{t('admin.unmatched.none')}</p>}
      {list.length > 0 && (
        <table aria-label={t('admin.unmatched.title')}>
          <thead>
            <tr>
              <th scope="col">{t('admin.unmatched.itemTitle')}</th>
              <th scope="col">{t('admin.unmatched.kind')}</th>
              <th scope="col">{t('admin.unmatched.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {list.map((item) => (
              <tr key={item.id}>
                <th scope="row">{titleOf(item)}</th>
                <td>{t(`admin.unmatched.kinds.${item.kind}`)}</td>
                <td className="actions">
                  {open === item.id ? (
                    <FixMatch
                      item={item}
                      onClose={() => { setOpen(null); }}
                      onMatched={(m) => {
                        setOpen(null);
                        setMatched(m);
                      }}
                    />
                  ) : (
                    <button
                      type="button"
                      onClick={() => {
                        setMatched(null);
                        setOpen(item.id);
                      }}
                      aria-label={t('admin.unmatched.fixFor', { title: titleOf(item) })}
                    >
                      {t('admin.unmatched.fix')}
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {items.hasNextPage && (
        <IconButton icon="chevronDown" tipAlign="start" label={t('admin.unmatched.more')} disabled={items.isFetchingNextPage} onClick={() => void items.fetchNextPage()} />
      )}
    </section>
  );
}
