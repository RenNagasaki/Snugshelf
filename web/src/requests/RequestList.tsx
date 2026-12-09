import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ProgressBar, Tag, type TagTone } from '../ui/blocks';
import { formatDate } from '../ui/format';
import { ErrorText } from '../ui/forms';
import { PosterFallback } from '../ui/Image';
import { imageUrl } from '../ui/items';
import { useRequestCommand, useRequestList, type RequestScope } from './api';
import { ApproveDialog } from './ApproveDialog';
import { displayStatus, progressPercent, queueActions, seasonList, type RequestStatus, type RequestView } from './model';
import './requests.css';

/** Page size of `GET /requests`. */
export const requestPageSize = 50;

const statusTones: Record<ReturnType<typeof displayStatus>, TagTone | undefined> = {
  pending: 'warn',
  approved: 'info',
  sent: 'info',
  downloading: 'live',
  available: 'ok',
  declined: undefined,
  failed: 'danger',
};

function StatusTag({ status }: { readonly status: ReturnType<typeof displayStatus> }) {
  const { t } = useTranslation();
  const tone = statusTones[status];
  const text = t(`requests.status.${status}`);
  return tone === undefined ? <Tag>{text}</Tag> : <Tag tone={tone}>{text}</Tag>;
}

function DeclineForm({ request, busy, onDecline }: { readonly request: RequestView; readonly busy: boolean; readonly onDecline: (reason: string) => void }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState('');
  const id = useId();
  if (!open) {
    return (
      <button type="button" className="danger" aria-label={t('requests.admin.declineFor', { title: request.title })} onClick={() => { setOpen(true); }}>
        {t('requests.admin.decline')}
      </button>
    );
  }
  return (
    <span className="confirm request-decline">
      <label htmlFor={id}>{t('requests.admin.reason')}</label>
      <input id={id} maxLength={500} value={reason} onChange={(e) => { setReason(e.target.value); }} />
      <button
        type="button"
        className="danger"
        disabled={busy}
        onClick={() => {
          setOpen(false);
          onDecline(reason);
        }}
      >
        {t('requests.admin.confirmDecline')}
      </button>
      <button type="button" onClick={() => { setOpen(false); }}>
        {t('requests.cancel')}
      </button>
    </span>
  );
}

function RequestRow({ request, admin, viewerId }: { readonly request: RequestView; readonly admin: boolean; readonly viewerId: string }) {
  const { t, i18n } = useTranslation();
  const { baseUrl } = useServices();
  const command = useRequestCommand();
  const [approving, setApproving] = useState(false);
  const titleId = useId();
  const status = displayStatus(request);
  const percent = progressPercent(request);
  const seasons = seasonList(request.seasons);
  const actions = queueActions(request.status, { isAdmin: admin, isOwner: request.userId === viewerId });
  const meta = [
    request.year === null ? null : String(request.year),
    t(`requests.kinds.${request.kind}`),
    t(`requests.qualities.${request.is4K ? 'uhd' : 'standard'}`),
    seasons === null ? null : t('requests.list.seasons', { list: seasons }),
  ].filter((x) => x !== null).join(' · ');
  return (
    <li>
      <article className="request-row" aria-labelledby={titleId}>
        {request.posterUrl === null ? (
          <PosterFallback title={request.title} className="request-poster" />
        ) : (
          <img className="request-poster" src={imageUrl(baseUrl, request.posterUrl)} alt="" loading="lazy" />
        )}
        <div className="request-body">
          <h3 id={titleId}>{request.title}</h3>
          <p className="request-meta">{meta}</p>
          <p className="request-meta">
            {admin && t('requests.list.requestedBy', { name: request.userName ?? t('requests.list.deletedUser') })}
            {admin && ' · '}
            {t('requests.list.created', { date: formatDate(request.createdAt, i18n.language) })}
          </p>
          <p className="request-status">
            <StatusTag status={status} />
            {percent !== null && <span>{t('requests.list.percent', { percent })}</span>}
          </p>
          {percent !== null && <ProgressBar percent={percent} label={t('requests.list.progress', { title: request.title })} />}
          {admin && request.targetName !== null && <p className="request-meta">{t('requests.list.target', { name: request.targetName })}</p>}
          {admin && request.targetFallback && <p className="notice">{t('requests.admin.fallback')}</p>}
          {request.failureCode !== null && <p className="error">{t(`errors.${request.failureCode}`)}</p>}
          {request.declineReason !== null && <p>{t('requests.list.declineReason', { reason: request.declineReason })}</p>}
          {request.status === 'available' && !request.visibleToYou && <p className="hint">{t('requests.list.notVisible')}</p>}
          <ErrorText error={command.error} />
          {actions.length > 0 && (
            <div className="actions">
              {actions.includes('approve') && (
                <button type="button" aria-label={t('requests.admin.approveFor', { title: request.title })} onClick={() => { setApproving(true); }}>
                  {t('requests.admin.approve')}
                </button>
              )}
              {actions.includes('retry') && (
                <button
                  type="button"
                  disabled={command.isPending}
                  aria-label={t('requests.admin.retryFor', { title: request.title })}
                  onClick={() => { command.mutate({ action: 'retry', request }); }}
                >
                  {t('requests.admin.retry')}
                </button>
              )}
              {actions.includes('decline') && (
                <DeclineForm request={request} busy={command.isPending} onDecline={(reason) => { command.mutate({ action: 'decline', request, reason }); }} />
              )}
              {actions.includes('cancel') && (
                <ConfirmButton
                  text={t(admin ? 'requests.admin.delete' : 'requests.mine.cancel')}
                  label={t(admin ? 'requests.admin.deleteFor' : 'requests.mine.cancelFor', { title: request.title })}
                  confirmLabel={t(admin ? 'requests.admin.confirmDelete' : 'requests.mine.confirmCancel')}
                  busy={command.isPending}
                  onConfirm={() => { command.mutate({ action: 'cancel', request }); }}
                />
              )}
            </div>
          )}
        </div>
      </article>
      {approving && <ApproveDialog request={request} onClose={() => { setApproving(false); }} />}
    </li>
  );
}

/** One page of requests with paging; `admin` adds the requester, the request target and the queue actions. */
export function RequestList({
  scope,
  status,
  admin,
  viewerId,
  empty,
}: {
  readonly scope: RequestScope;
  readonly status: RequestStatus | null;
  readonly admin: boolean;
  readonly viewerId: string;
  readonly empty: string;
}) {
  const { t } = useTranslation();
  const [page, setPage] = useState(1);
  const [shownFor, setShownFor] = useState(status);
  if (shownFor !== status) {
    setShownFor(status);
    setPage(1);
  }
  const list = useRequestList(scope, status, page);
  const total = Number(list.data?.total ?? 0);
  const pages = Math.max(1, Math.ceil(total / requestPageSize));
  return (
    <>
      <ErrorText error={list.error} />
      {list.isPending && <p>{t('requests.loading')}</p>}
      {list.isSuccess && list.data.items.length === 0 && <p>{empty}</p>}
      {list.data !== undefined && list.data.items.length > 0 && (
        <ul className="request-list" aria-label={t('requests.list.label')}>
          {list.data.items.map((request) => (
            <RequestRow key={request.id} request={request} admin={admin} viewerId={viewerId} />
          ))}
        </ul>
      )}
      {pages > 1 && (
        <nav className="request-pager" aria-label={t('requests.list.pages')}>
          <button type="button" disabled={page <= 1} onClick={() => { setPage(page - 1); }}>
            {t('requests.list.previous')}
          </button>
          <span>{t('requests.list.page', { page, pages })}</span>
          <button type="button" disabled={page >= pages} onClick={() => { setPage(page + 1); }}>
            {t('requests.list.next')}
          </button>
        </nav>
      )}
    </>
  );
}
