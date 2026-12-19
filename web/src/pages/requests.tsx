import { useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import { useRequestEvents } from '../requests/api';
import { requestStatuses, type RequestStatus } from '../requests/model';
import { RequestList } from '../requests/RequestList';
import { PageHeader } from '../ui/blocks';
import { keepScroll } from '../ui/scroll';

export type AdminRequestsSearch = { status?: RequestStatus | 'all' };

/** `validateSearch` of `/admin/requests`: known statuses or `all`; the default `pending` is dropped. */
export function parseAdminRequestsSearch(search: Record<string, unknown>): AdminRequestsSearch {
  if (search.status === 'all') return { status: 'all' };
  const status = requestStatuses.find((s) => s === search.status);
  return status === undefined || status === 'pending' ? {} : { status };
}

function useViewerId(): string {
  const auth = useAuth();
  return auth.status === 'signedIn' ? auth.userId : '';
}

/** `/requests` ("My requests"): own requests with status, progress, cancel while pending or failed. */
export function MyRequestsPage() {
  const { t } = useTranslation();
  const viewerId = useViewerId();
  useRequestEvents();
  return (
    <section className="requests-page" aria-labelledby="requests-title">
      <PageHeader id="requests-title" title={t('requests.mine.title')} lead={t('requests.mine.lead')} />
      <RequestList scope="mine" status={null} admin={false} viewerId={viewerId} empty={t('requests.mine.empty')} />
    </section>
  );
}

/** `/admin/requests`: the queue (pending first), filter by status, approve, decline, retry, delete. */
export function AdminRequestsPage({ search }: { readonly search: AdminRequestsSearch }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const viewerId = useViewerId();
  useRequestEvents();
  const selected = search.status ?? 'pending';
  const filters: readonly (RequestStatus | 'all')[] = [...requestStatuses, 'all'];
  return (
    <section className="requests-page" aria-labelledby="admin-requests-title">
      <PageHeader id="admin-requests-title" title={t('requests.admin.title')} lead={t('requests.admin.lead')} />
      <div className="segmented" role="group" aria-label={t('requests.admin.filter')}>
        {filters.map((s) => (
          <button
            key={s}
            type="button"
            aria-pressed={s === selected}
            onClick={() => {
              void navigate({ to: '/admin/requests', search: parseAdminRequestsSearch({ status: s }), ...keepScroll });
            }}
          >
            {s === 'all' ? t('requests.admin.all') : t(`requests.status.${s}`)}
          </button>
        ))}
      </div>
      <RequestList scope="all" status={selected === 'all' ? null : selected} admin viewerId={viewerId} empty={t('requests.admin.empty')} />
    </section>
  );
}
