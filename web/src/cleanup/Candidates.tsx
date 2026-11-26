import { useInfiniteQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { formatDay, formatGigabytes } from '../ui/format';
import { itemKeys } from '../ui/items';
import { useLibraries } from '../ui/libraries';
import { Confirm } from './Dialogs';
import { cleanupKeys } from './keys';
import { candidateStates, toNumber, unwrapCleanup, type CleanupCandidateView } from './model';
import { useRules } from './RuleList';

export interface CandidateFilter {
  readonly state: string;
  readonly libraryId: string;
  readonly ruleId: string;
}

const pageSize = 100;

/** Kandidaten mit Filtern und Cursor (`nextCursor`), Schlüssel unter `['cleanup','candidates', filter]`. */
export function useCandidates(filter: CandidateFilter) {
  const { api } = useServices();
  return useInfiniteQuery({
    queryKey: cleanupKeys.candidates(filter),
    initialPageParam: null as string | null,
    queryFn: async ({ pageParam, signal }) => {
      const query: Record<string, string | number> = { limit: pageSize };
      if (filter.state !== '') query.state = filter.state;
      if (filter.libraryId !== '') query.libraryId = filter.libraryId;
      if (filter.ruleId !== '') query.ruleId = filter.ruleId;
      if (pageParam !== null) query.cursor = pageParam;
      return unwrapCleanup(await api.GET('/api/v1/cleanup/candidates', { params: { query }, signal }));
    },
    getNextPageParam: (page) => page.nextCursor,
  });
}

/** `/admin/cleanup/candidates`. */
export function CandidatesPage() {
  const { t } = useTranslation();
  const libraries = useLibraries();
  const rules = useRules();
  const [filter, setFilter] = useState<CandidateFilter>({ state: '', libraryId: '', ruleId: '' });
  const candidates = useCandidates(filter);
  const stateId = useId();
  const libraryId = useId();
  const ruleId = useId();
  const items = (candidates.data?.pages ?? []).flatMap((p) => p.items);
  const ruleName = (id: string) => rules.data?.find((r) => r.id === id)?.name ?? id;
  const libraryName = (id: string) => libraries.data?.find((l) => l.id === id)?.name ?? id;
  return (
    <section aria-labelledby="cleanup-candidates-title">
      <h2 id="cleanup-candidates-title">{t('admin.cleanup.candidates.title')}</h2>
      <div className="toolbar">
        <div className="field">
          <label htmlFor={stateId}>{t('admin.cleanup.candidates.state')}</label>
          <select id={stateId} value={filter.state} onChange={(e) => { setFilter({ ...filter, state: e.target.value }); }}>
            <option value="">{t('admin.cleanup.candidates.allStates')}</option>
            {candidateStates.map((s) => (
              <option key={s} value={s}>
                {t(`admin.cleanup.candidates.states.${s}`)}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor={libraryId}>{t('admin.cleanup.candidates.library')}</label>
          <select id={libraryId} value={filter.libraryId} onChange={(e) => { setFilter({ ...filter, libraryId: e.target.value }); }}>
            <option value="">{t('admin.cleanup.candidates.allLibraries')}</option>
            {(libraries.data ?? []).map((l) => (
              <option key={l.id} value={l.id}>
                {l.name}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor={ruleId}>{t('admin.cleanup.candidates.rule')}</label>
          <select id={ruleId} value={filter.ruleId} onChange={(e) => { setFilter({ ...filter, ruleId: e.target.value }); }}>
            <option value="">{t('admin.cleanup.candidates.allRules')}</option>
            {(rules.data ?? []).map((r) => (
              <option key={r.id} value={r.id}>
                {r.name}
              </option>
            ))}
          </select>
        </div>
      </div>
      <ErrorText error={candidates.error} />
      {candidates.isSuccess && items.length === 0 && <p>{t('admin.cleanup.candidates.empty')}</p>}
      {items.length > 0 && (
        <table>
          <caption>{t('admin.cleanup.candidates.title')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('admin.cleanup.candidates.item')}</th>
              <th scope="col">{t('admin.cleanup.candidates.library')}</th>
              <th scope="col">{t('admin.cleanup.candidates.rules')}</th>
              <th scope="col">{t('admin.cleanup.candidates.state')}</th>
              <th scope="col">{t('admin.cleanup.candidates.deleteAt')}</th>
              <th scope="col">{t('admin.cleanup.editor.action')}</th>
              <th scope="col">{t('admin.cleanup.runs.bytes')}</th>
              <th scope="col">{t('admin.cleanup.candidates.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {items.map((candidate) => (
              <CandidateRow key={candidate.id} candidate={candidate} library={libraryName(candidate.libraryId)} rules={candidate.ruleIds.map(ruleName).join(', ')} />
            ))}
          </tbody>
        </table>
      )}
      {candidates.hasNextPage && (
        <button type="button" disabled={candidates.isFetchingNextPage} onClick={() => { void candidates.fetchNextPage(); }}>
          {t('admin.cleanup.candidates.more')}
        </button>
      )}
    </section>
  );
}

function CandidateState({ candidate }: { readonly candidate: CleanupCandidateView }) {
  const { t } = useTranslation();
  const parts = [t(`admin.cleanup.candidates.states.${candidate.state}`)];
  if (candidate.state === 'executing') parts.push(t(`admin.cleanup.steps.${candidate.step}`));
  if (candidate.state === 'failed') {
    if (candidate.lastError !== null) parts.push(t(`errors.${candidate.lastError}`, { defaultValue: candidate.lastError }));
    parts.push(t('admin.cleanup.candidates.attempts', { count: toNumber(candidate.attempts) }));
  }
  if (candidate.state === 'released' && candidate.releasedReason !== null)
    parts.push(t(`admin.cleanup.candidates.released.${candidate.releasedReason}`, { defaultValue: candidate.releasedReason }));
  return <>{parts.join(' · ')}</>;
}

/** Zeile mit Admin-Schutz: gilt dem ganzen Item mit allen Versionen (N-11), der Kandidat wird `kept`. */
function CandidateRow({ candidate, library, rules }: { readonly candidate: CleanupCandidateView; readonly library: string; readonly rules: string }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const client = useQueryClient();
  const [asking, setAsking] = useState(false);
  const title = candidate.title ?? candidate.itemId;
  const protect = useMutation({
    mutationFn: async () => unwrapCleanup(await api.POST('/api/v1/items/{id}/keep', { params: { path: { id: candidate.itemId } }, body: { locked: true } })),
    onSuccess: () => {
      setAsking(false);
      void client.invalidateQueries({ queryKey: cleanupKeys.candidatesPrefix });
      void client.invalidateQueries({ queryKey: itemKeys.detail(candidate.itemId) });
      void client.invalidateQueries({ queryKey: ['cleanup', 'keeps'] });
    },
  });
  const active = candidate.state === 'pending' || candidate.state === 'failed';
  return (
    <tr>
      <th scope="row">
        <Link to="/item/$id" params={{ id: candidate.itemId }}>
          {title}
        </Link>
        {candidate.mediaVersionId !== null && ` (${t('admin.cleanup.candidates.version')})`}
      </th>
      <td>{library}</td>
      <td>{rules}</td>
      <td>
        <CandidateState candidate={candidate} />
      </td>
      <td>{formatDay(candidate.deleteAt, i18n.language)}</td>
      <td>{t(`admin.cleanup.actions.${candidate.action ?? 'notifyOnly'}`)}</td>
      <td>{formatGigabytes(candidate.bytes, i18n.language)}</td>
      <td>
        {active &&
          (asking ? (
            <Confirm confirmLabel={t('admin.cleanup.candidates.protect')} busy={protect.isPending} onConfirm={() => { protect.mutate(); }} onCancel={() => { setAsking(false); }}>
              {t('admin.cleanup.candidates.protectQuestion', { title })}
            </Confirm>
          ) : (
            <button type="button" onClick={() => { setAsking(true); }}>
              {t('admin.cleanup.candidates.protectOf', { title })}
            </button>
          ))}
        <ErrorText error={protect.error} />
      </td>
    </tr>
  );
}
