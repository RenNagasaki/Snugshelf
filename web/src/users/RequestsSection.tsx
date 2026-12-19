import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { UserView } from '../api/client';
import { Switch } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { usePatchUser } from './api';
import { quotaBounds, quotasPatch, quotaValue, type QuotaFields, type QuotaKind } from './patches';
import { IconButton } from '../ui/IconButton';

const requestRights = ['canRequest', 'canRequest4K', 'canRequestAdvanced', 'autoApprove', 'autoApprove4K'] as const;

/** Request rights (one `PATCH` per switch) and quotas of a user (D146). Guests cannot get any: one line instead. */
export function RequestsSection({ user }: { readonly user: UserView }) {
  const { t } = useTranslation();
  const rights = usePatchUser(user);
  return (
    <fieldset className="user-section">
      <legend>{t('admin.users.requests.title')}</legend>
      {user.isGuest ? (
        <p className="hint">{t('admin.users.requests.guestNever')}</p>
      ) : (
        <>
          {requestRights.map((right) => (
            <Switch
              key={right}
              label={t(`admin.users.requests.rights.${right}`)}
              checked={user[right]}
              onChange={(value) => {
                rights.patch({ [right]: value });
              }}
            />
          ))}
          <ErrorText error={rights.error} />
          <QuotasForm key={`${quotaKey(user, 'movie')}|${quotaKey(user, 'show')}`} user={user} />
        </>
      )}
    </fieldset>
  );
}

function storedQuota(user: UserView, kind: QuotaKind) {
  return kind === 'movie' ? user.movieQuota : user.showQuota;
}

function quotaKey(user: UserView, kind: QuotaKind) {
  const quota = storedQuota(user, kind);
  return `${quotaValue(quota, 'limit')}-${quotaValue(quota, 'days')}`;
}

/** Movie and season quota with one Save; only a changed kind goes into the body (`quotasPatch`). */
function QuotasForm({ user }: { readonly user: UserView }) {
  const { t } = useTranslation();
  const { patch, error, pending } = usePatchUser(user);
  const initial = (kind: QuotaKind): QuotaFields => {
    const quota = storedQuota(user, kind);
    return { limit: quotaValue(quota, 'limit'), days: quotaValue(quota, 'days') };
  };
  const [movie, setMovie] = useState(initial('movie'));
  const [show, setShow] = useState(initial('show'));
  const [invalid, setInvalid] = useState(false);
  const save = (event: SyntheticEvent) => {
    event.preventDefault();
    const body = quotasPatch(user, movie, show);
    setInvalid(body === null);
    if (body !== null && Object.keys(body).length > 0) patch(body);
  };
  return (
    <form noValidate onSubmit={save}>
      <p className="hint">{t('admin.users.requests.quotaHint')}</p>
      <QuotaRow kind="movie" value={movie} onChange={setMovie} />
      <QuotaRow kind="show" value={show} onChange={setShow} />
      <IconButton icon="save" label={t('admin.users.limits.save')} submit disabled={pending} />
      {invalid && (
        <p className="error" role="alert">
          {t('errors.user.quota_invalid')}
        </p>
      )}
      <ErrorText error={error} />
    </form>
  );
}

function QuotaRow({ kind, value, onChange }: { readonly kind: QuotaKind; readonly value: QuotaFields; readonly onChange: (value: QuotaFields) => void }) {
  const { t } = useTranslation();
  const id = useId();
  const input = (part: 'limit' | 'days', label: string) => (
    <div className="field">
      <label htmlFor={`${id}-${part}`}>{label}</label>
      <input
        id={`${id}-${part}`}
        type="number"
        min={quotaBounds[part].min}
        max={quotaBounds[part].max}
        step="1"
        inputMode="numeric"
        placeholder={t('admin.users.limits.unlimited')}
        value={value[part]}
        onChange={(e) => {
          onChange({ ...value, [part]: e.target.value });
        }}
      />
    </div>
  );
  return (
    <fieldset className="user-quota">
      <legend>{t(`admin.users.requests.${kind}Quota`)}</legend>
      <div className="user-fields">
        {input('limit', t(`admin.users.requests.${kind}Limit`))}
        {input('days', t(`admin.users.requests.${kind}Days`))}
      </div>
    </fieldset>
  );
}
