import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap, type InvitationCreated, type ResetCodeCreated, type UserView } from '../api/client';
import type { components } from '../api/schema.gen';
import { codeLink } from '../auth/fragment';
import { useAuth, useServices } from '../app/context';
import { formatDate } from '../ui/format';
import { CopyField, ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { useLibraries } from '../ui/libraries';
import { PageHeader, Switch } from '../ui/blocks';
import { useUsers } from '../ui/users';
import { useServerSettings } from './settings';

type UserPatch = components['schemas']['UserPatchRequest'];

/** Stufen der Altersfreigabe (`AgeRatingStages` im Server, D66), leer = keine Grenze. */
const ageStages = [0, 6, 12, 16, 18] as const;

/** Auswahlwert ↔ `maxAge` der API (`''` = keine Grenze). */
function maxAgeValue(maxAge: UserView['maxAge']): string {
  return maxAge === null ? '' : String(maxAge);
}

/** Body für `PATCH /users/{id}` aus dem Auswahlwert: `clearMaxAge` statt `null`, weil `null` „unverändert“ heißt. */
function maxAgePatch(value: string): UserPatch {
  return value === '' ? { clearMaxAge: true } : { maxAge: Number(value) };
}

function AgeOptions() {
  const { t } = useTranslation();
  return (
    <>
      <option value="">{t('admin.users.maxAgeNone')}</option>
      {ageStages.map((age) => (
        <option key={age} value={String(age)}>
          {t('admin.users.maxAgeValue', { age })}
        </option>
      ))}
    </>
  );
}

/**
 * Altersfreigabe eines Users (Plan `m2-state`, `PATCH /users/{id}`): `maxAge` und `unratedPolicy`. Für Admins
 * ausgegraut mit Hinweis, die Grenze gilt für sie nicht (`VisibleItemsFor`).
 */
function UserRestrictions({
  user,
  adminsOnly,
  onChange,
}: {
  readonly user: UserView;
  readonly adminsOnly: boolean;
  readonly onChange: (body: UserPatch) => void;
}) {
  const { t } = useTranslation();
  const isAdmin = user.role === 'admin';
  const hintId = `restrictions-hint-${user.id}`;
  return (
    <div className="restrictions">
      <select
        aria-label={t('admin.users.maxAgeFor', { name: user.name })}
        aria-describedby={isAdmin ? hintId : undefined}
        disabled={isAdmin}
        value={maxAgeValue(user.maxAge)}
        onChange={(e) => {
          onChange(maxAgePatch(e.target.value));
        }}
      >
        <AgeOptions />
      </select>
      <select
        aria-label={t('admin.users.unratedFor', { name: user.name })}
        aria-describedby={isAdmin ? hintId : undefined}
        disabled={isAdmin}
        value={user.unratedPolicy}
        onChange={(e) => {
          onChange({ unratedPolicy: e.target.value });
        }}
      >
        <option value="show">{t('admin.users.unratedShow')}</option>
        <option value="hide">{t('admin.users.unratedHide')}</option>
      </select>
      {isAdmin && (
        <span id={hintId} className="hint">
          {t('admin.users.restrictionsAdmin')}
        </span>
      )}
      {isAdmin ? (
        <span className="hint">{t('admin.users.channels.adminAlways')}</span>
      ) : (
        <Switch
          label={t('admin.users.channels.mayCreate')}
          hint={adminsOnly ? t('admin.users.channels.adminsOnly') : undefined}
          checked={user.canCreateChannels}
          onChange={(canCreateChannels) => {
            onChange({ canCreateChannels });
          }}
        />
      )}
    </div>
  );
}

/** Feldwert eines Limits: `0` und `null` (unbegrenzt) als leeres Feld, `maxRemoteBitrate` in Mbit/s. */
export function limitValue(value: number | string | null | undefined, scale = 1): string {
  const n = value == null ? 0 : Number(value);
  return n > 0 ? String(n / scale) : '';
}

/**
 * Body für `PATCH /users/{id}` aus den Feldern (M-4): leer sendet `0` (unbegrenzt), nicht `null` (= unverändert),
 * `maxRemoteBitrate` kommt in Mbit/s und geht in bit/s. `null` bei einem negativen oder ungültigen Wert.
 */
export function limitsPatch(streams: string, transcodes: string, remoteMbit: string): UserPatch | null {
  const parse = parseLimit;
  const maxStreams = parse(streams);
  const maxTranscodes = parse(transcodes);
  const maxRemoteBitrate = parse(remoteMbit, megabit);
  if (maxStreams === null || maxTranscodes === null || maxRemoteBitrate === null) return null;
  return { maxStreams, maxTranscodes, maxRemoteBitrate };
}

/** Ein Limit aus einem Feld: leer = `0` (unbegrenzt), negativ oder ungültig = `null`. */
function parseLimit(value: string, scale = 1): number | null {
  const trimmed = value.trim();
  if (trimmed === '') return 0;
  const n = Number(trimmed.replace(',', '.'));
  return Number.isFinite(n) && n >= 0 ? Math.round(n * scale) : null;
}

/** Body für das Kontingent der Behalten-Markierungen (M4, D39): leer = `0` (unbegrenzt), `null` bei ungültigem Wert. */
export function keepQuotaPatch(value: string): UserPatch | null {
  const maxKeepMarks = parseLimit(value);
  return maxKeepMarks === null ? null : { maxKeepMarks };
}

const megabit = 1_000_000;

/** Wiedergabe-Limits eines Users (M3, `MaxStreams`, `MaxTranscodes`, `MaxRemoteBitrate`, D30), leer = unbegrenzt. */
function UserLimits({ user, onSave }: { readonly user: UserView; readonly onSave: (body: UserPatch) => void }) {
  const { t } = useTranslation();
  const [streams, setStreams] = useState(limitValue(user.maxStreams));
  const [transcodes, setTranscodes] = useState(limitValue(user.maxTranscodes));
  const [remote, setRemote] = useState(limitValue(user.maxRemoteBitrate, megabit));
  const [invalid, setInvalid] = useState(false);
  const save = (event: SyntheticEvent) => {
    event.preventDefault();
    const body = limitsPatch(streams, transcodes, remote);
    setInvalid(body === null);
    if (body !== null) onSave(body);
  };
  const input = (label: string, value: string, set: (v: string) => void, step = '1') => (
    <input
      type="number"
      min="0"
      step={step}
      inputMode="decimal"
      aria-label={t(label, { name: user.name })}
      placeholder={t('admin.users.limits.unlimited')}
      value={value}
      onChange={(e) => {
        set(e.target.value);
      }}
    />
  );
  return (
    <form className="limits" noValidate aria-label={t('admin.users.limits.formFor', { name: user.name })} onSubmit={save}>
      {input('admin.users.limits.streamsFor', streams, setStreams)}
      {input('admin.users.limits.transcodesFor', transcodes, setTranscodes)}
      {input('admin.users.limits.remoteFor', remote, setRemote, 'any')}
      <button type="submit" aria-label={t('admin.users.limits.saveFor', { name: user.name })}>
        {t('admin.users.limits.save')}
      </button>
      {invalid && (
        <p className="error" role="alert">
          {t('admin.users.limits.negative')}
        </p>
      )}
    </form>
  );
}

/** Kontingent der Behalten-Markierungen (`MaxKeepMarks`, DELETION_RULES §Ausnahmen): 0 = unbegrenzt, Behalten verbieten geht nicht. */
function KeepQuota({ user, onSave }: { readonly user: UserView; readonly onSave: (body: UserPatch) => void }) {
  const { t } = useTranslation();
  const [value, setValue] = useState(limitValue(user.maxKeepMarks));
  const [invalid, setInvalid] = useState(false);
  const save = (event: SyntheticEvent) => {
    event.preventDefault();
    const body = keepQuotaPatch(value);
    setInvalid(body === null);
    if (body !== null) onSave(body);
  };
  return (
    <form className="limits" noValidate aria-label={t('admin.users.keeps.formFor', { name: user.name })} onSubmit={save}>
      <input
        type="number"
        min="0"
        step="1"
        inputMode="numeric"
        aria-label={t('admin.users.keeps.maxFor', { name: user.name })}
        title={t('admin.users.keeps.hint')}
        placeholder={t('admin.users.limits.unlimited')}
        value={value}
        onChange={(e) => {
          setValue(e.target.value);
        }}
      />
      <button type="submit" aria-label={t('admin.users.keeps.saveFor', { name: user.name })}>
        {t('admin.users.limits.save')}
      </button>
      {invalid && (
        <p className="error" role="alert">
          {t('admin.users.limits.negative')}
        </p>
      )}
    </form>
  );
}

export type QuotaKind = 'movie' | 'show';

/** Like `RequestQuota` in Core: limit 1..1000, days 1..365. */
export const quotaBounds = { limit: { min: 1, max: 1000 }, days: { min: 1, max: 365 } } as const;

/** Field value of a request quota part, `''` without a quota. */
export function quotaValue(quota: UserView['movieQuota'], part: 'limit' | 'days'): string {
  return quota === null || quota === undefined ? '' : String(quota[part]);
}

/**
 * Body for `PATCH /users/{id}` from the quota fields of one kind: both empty clears the quota (`clearMovieQuota`), both
 * set within the bounds sets it, anything else is `null` (shown as `user.quota_invalid`).
 */
export function quotaPatch(kind: QuotaKind, limit: string, days: string): UserPatch | null {
  const l = limit.trim();
  const d = days.trim();
  if (l === '' && d === '') return kind === 'movie' ? { clearMovieQuota: true } : { clearShowQuota: true };
  const within = (text: string, bounds: { min: number; max: number }) => {
    const n = Number(text);
    return Number.isInteger(n) && n >= bounds.min && n <= bounds.max ? n : null;
  };
  const limitValue = within(l, quotaBounds.limit);
  const daysValue = within(d, quotaBounds.days);
  if (limitValue === null || daysValue === null) return null;
  const quota = { limit: limitValue, days: daysValue };
  return kind === 'movie' ? { movieQuota: quota } : { showQuota: quota };
}

/** Request quota of one kind: requests (movies) or seasons (shows) within a number of days; empty = unlimited. */
function RequestQuotaForm({ user, kind, onSave }: { readonly user: UserView; readonly kind: QuotaKind; readonly onSave: (body: UserPatch) => void }) {
  const { t } = useTranslation();
  const quota = kind === 'movie' ? user.movieQuota : user.showQuota;
  const [limit, setLimit] = useState(quotaValue(quota, 'limit'));
  const [days, setDays] = useState(quotaValue(quota, 'days'));
  const [invalid, setInvalid] = useState(false);
  const save = (event: SyntheticEvent) => {
    event.preventDefault();
    const body = quotaPatch(kind, limit, days);
    setInvalid(body === null);
    if (body !== null) onSave(body);
  };
  const input = (label: string, value: string, set: (v: string) => void, bounds: { min: number; max: number }) => (
    <input
      type="number"
      min={bounds.min}
      max={bounds.max}
      step="1"
      inputMode="numeric"
      aria-label={t(label, { name: user.name })}
      placeholder={t('admin.users.limits.unlimited')}
      value={value}
      onChange={(e) => {
        set(e.target.value);
      }}
    />
  );
  return (
    <form className="limits" noValidate aria-label={t(`admin.users.requests.${kind}QuotaFor`, { name: user.name })} onSubmit={save}>
      {input(`admin.users.requests.${kind}LimitFor`, limit, setLimit, quotaBounds.limit)}
      {input(`admin.users.requests.${kind}DaysFor`, days, setDays, quotaBounds.days)}
      <button type="submit" aria-label={t(`admin.users.requests.${kind}SaveFor`, { name: user.name })}>
        {t('admin.users.limits.save')}
      </button>
      {invalid && (
        <p className="error" role="alert">
          {t('errors.user.quota_invalid')}
        </p>
      )}
    </form>
  );
}

const requestRights = ['canRequest', 'canRequest4K', 'canRequestAdvanced', 'autoApprove', 'autoApprove4K'] as const;

/**
 * Request rights and quotas of a user (D146). Admins have every right and no quota, guests none and cannot get any:
 * both show a line instead of the controls.
 */
function UserRequestRights({ user, onChange }: { readonly user: UserView; readonly onChange: (body: UserPatch) => void }) {
  const { t } = useTranslation();
  if (user.role === 'admin') return <span className="hint">{t('admin.users.requests.adminAlways')}</span>;
  if (user.isGuest) return <span className="hint">{t('admin.users.requests.guestNever')}</span>;
  return (
    <div className="restrictions">
      {requestRights.map((right) => (
        <Switch
          key={right}
          label={t(`admin.users.requests.rights.${right}`)}
          checked={user[right]}
          onChange={(value) => {
            onChange({ [right]: value });
          }}
        />
      ))}
      <p className="hint">{t('admin.users.requests.quotaHint')}</p>
      <RequestQuotaForm
        key={`movie-${quotaValue(user.movieQuota, 'limit')}-${quotaValue(user.movieQuota, 'days')}`}
        user={user}
        kind="movie"
        onSave={onChange}
      />
      <RequestQuotaForm
        key={`show-${quotaValue(user.showQuota, 'limit')}-${quotaValue(user.showQuota, 'days')}`}
        user={user}
        kind="show"
        onSave={onChange}
      />
    </div>
  );
}

function useCodeLink(kind: 'invite' | 'reset', code: string): string {
  const { baseUrl } = useServices();
  return codeLink(window.location.origin, baseUrl, kind, code);
}

/** Code und Link einmalig zeigen (D42): gespeichert ist nur der Hash. */
function CodeResult({ kind, code, expiresAt }: { readonly kind: 'invite' | 'reset'; readonly code: string; readonly expiresAt: string }) {
  const { t, i18n } = useTranslation();
  const link = useCodeLink(kind, code);
  return (
    <div className="card result" role="region" aria-label={t(`admin.users.${kind}Result`)}>
      <p className="notice">{t('admin.users.onlyOnce', { date: formatDate(expiresAt, i18n.language) })}</p>
      <CopyField label={t('fields.code')} value={code} copyLabel={t('admin.users.copyCode')} />
      <CopyField label={t('admin.users.link')} value={link} copyLabel={t(`admin.users.copy${kind === 'invite' ? 'Invite' : 'Reset'}Link`)} />
    </div>
  );
}

export function AdminUsersPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const auth = useAuth();
  const queries = useQueryClient();
  const users = useUsers();
  const settings = useServerSettings();
  const adminsOnly = settings.data?.liveTvCreators === 'admins';
  const [role, setRole] = useState<'user' | 'admin'>('user');
  const [isGuest, setIsGuest] = useState(false);
  // Bibliotheksauswahl beim Einladen (ROADMAP M1): nur für die Rolle User, Admins sehen alles.
  const libraries = useLibraries();
  const [libraryIds, setLibraryIds] = useState<readonly string[]>([]);
  const [inviteMaxAge, setInviteMaxAge] = useState('');
  const toggleLibrary = (id: string, checked: boolean) => {
    setLibraryIds((ids) => (checked ? [...ids, id] : ids.filter((i) => i !== id)));
  };
  const [invitation, setInvitation] = useState<InvitationCreated | null>(null);
  const [reset, setReset] = useState<ResetCodeCreated | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [deleting, setDeleting] = useState<string | null>(null);
  const [purgeHistory, setPurgeHistory] = useState(false);

  const run = useMutation({
    mutationFn: (action: () => Promise<unknown>) => action(),
    onMutate: () => {
      setError(null);
    },
    onError: (e: unknown) => {
      setError(e);
    },
    onSettled: () => queries.invalidateQueries({ queryKey: ['users'] }),
  });

  const invite = (event: SyntheticEvent) => {
    event.preventDefault();
    setReset(null);
    run.mutate(async () => {
      const maxAge = role === 'user' && inviteMaxAge !== '' ? Number(inviteMaxAge) : null;
      const body = { role, isGuest, maxAge, libraryIds: role === 'user' ? [...libraryIds] : null };
      setInvitation(unwrap(await api.POST('/api/v1/users/invite', { body })));
      setLibraryIds([]);
      setInviteMaxAge('');
    });
  };
  const path = (user: UserView) => ({ params: { path: { id: user.id } } });
  const resetCode = (user: UserView) => {
    setInvitation(null);
    run.mutate(async () => {
      setReset(unwrap(await api.POST('/api/v1/users/{id}/reset-code', path(user))));
    });
  };
  const toggleDisabled = (user: UserView) => {
    run.mutate(async () =>
      unwrap(user.disabled ? await api.POST('/api/v1/users/{id}/enable', path(user)) : await api.POST('/api/v1/users/{id}/disable', path(user))),
    );
  };
  const toggleRole = (user: UserView) => {
    run.mutate(async () =>
      unwrap(await api.PATCH('/api/v1/users/{id}', { ...path(user), body: { role: user.role === 'admin' ? 'user' : 'admin' } })),
    );
  };
  const restrict = (user: UserView, body: UserPatch) => {
    run.mutate(async () => unwrap(await api.PATCH('/api/v1/users/{id}', { ...path(user), body })));
  };
  const remove = (user: UserView) => {
    run.mutate(async () => {
      const result = await api.DELETE('/api/v1/users/{id}', { params: { path: { id: user.id }, query: { purgeHistory } } });
      if (!result.response.ok) unwrap(result);
      setDeleting(null);
      setPurgeHistory(false);
    });
  };

  const self = auth.status === 'signedIn' ? auth.userId : '';
  return (
    <section>
      <PageHeader title={t('admin.users.title')} />
      <form className="card" onSubmit={invite}>
        <h3>{t('admin.users.invite')}</h3>
        <div className="field">
          <label htmlFor="invite-role">{t('account.role')}</label>
          <select id="invite-role" value={role} onChange={(e) => { setRole(e.target.value === 'admin' ? 'admin' : 'user'); }}>
            <option value="user">{t('roles.user')}</option>
            <option value="admin">{t('roles.admin')}</option>
          </select>
        </div>
        <label className="choice">
          <input type="checkbox" checked={isGuest} onChange={(e) => { setIsGuest(e.target.checked); }} />
          {t('admin.users.guest')}
        </label>
        {role === 'user' && (
          <fieldset>
            <legend>{t('admin.users.inviteLibraries')}</legend>
            {libraries.data?.filter((l) => l.deletingAt === null).map((l) => (
              <label key={l.id} className="choice">
                <input type="checkbox" checked={libraryIds.includes(l.id)} onChange={(e) => { toggleLibrary(l.id, e.target.checked); }} />
                {l.name}
              </label>
            ))}
            {libraries.data?.every((l) => l.deletingAt !== null) === true && <p className="hint">{t('admin.users.noLibraries')}</p>}
          </fieldset>
        )}
        {role === 'user' && (
          <div className="field">
            <label htmlFor="invite-max-age">{t('admin.users.maxAge')}</label>
            <select id="invite-max-age" value={inviteMaxAge} onChange={(e) => { setInviteMaxAge(e.target.value); }}>
              <AgeOptions />
            </select>
          </div>
        )}
        <button type="submit" disabled={run.isPending}>
          {t('admin.users.createInvite')}
        </button>
      </form>
      {invitation && <CodeResult kind="invite" code={invitation.code} expiresAt={invitation.expiresAt} />}
      {reset && <CodeResult kind="reset" code={reset.code} expiresAt={reset.expiresAt} />}
      <ErrorText error={error ?? users.error} />
      <table>
        <thead>
          <tr>
            <th scope="col">{t('fields.username')}</th>
            <th scope="col">{t('account.role')}</th>
            <th scope="col">{t('admin.users.status')}</th>
            <th scope="col">{t('admin.users.lastLogin')}</th>
            <th scope="col">{t('admin.users.maxAge')}</th>
            <th scope="col">{t('admin.users.limits.title')}</th>
            <th scope="col">{t('admin.users.requests.title')}</th>
            <th scope="col">{t('admin.users.actions')}</th>
          </tr>
        </thead>
        <tbody>
          {users.data?.map((user) => (
            <tr key={user.id}>
              <td>
                {user.name}
                {user.id === self && ` (${t('admin.users.you')})`}
              </td>
              <td>{t(`roles.${user.role}`)}{user.isGuest && `, ${t('admin.users.guest')}`}</td>
              <td>{user.disabled ? t('admin.users.disabled') : t('admin.users.active')}</td>
              <td>{formatDate(user.lastLoginAt, i18n.language)}</td>
              <td>
                <UserRestrictions user={user} adminsOnly={adminsOnly} onChange={(body) => { restrict(user, body); }} />
              </td>
              <td>
                <UserLimits
                  key={`${String(user.maxStreams)}-${String(user.maxTranscodes)}-${String(user.maxRemoteBitrate)}`}
                  user={user}
                  onSave={(body) => { restrict(user, body); }}
                />
                <KeepQuota key={String(user.maxKeepMarks)} user={user} onSave={(body) => { restrict(user, body); }} />
              </td>
              <td>
                <UserRequestRights user={user} onChange={(body) => { restrict(user, body); }} />
              </td>
              <td className="actions">
                <button type="button" onClick={() => { resetCode(user); }} aria-label={t('admin.users.resetCodeFor', { name: user.name })}>
                  {t('admin.users.resetCode')}
                </button>
                {user.id !== self && (
                  <>
                    <button type="button" className={user.disabled ? undefined : 'danger'} onClick={() => { toggleDisabled(user); }}>
                      {user.disabled ? t('admin.users.enable') : t('admin.users.disable')}
                    </button>
                    <button type="button" onClick={() => { toggleRole(user); }}>
                      {user.role === 'admin' ? t('admin.users.makeUser') : t('admin.users.makeAdmin')}
                    </button>
                    {deleting === user.id ? (
                      <span className="confirm">
                        <label className="choice">
                          <input type="checkbox" checked={purgeHistory} onChange={(e) => { setPurgeHistory(e.target.checked); }} />
                          {t('admin.users.purgeHistory')}
                        </label>
                        <button type="button" className="danger" onClick={() => { remove(user); }}>
                          {t('admin.users.confirmDelete', { name: user.name })}
                        </button>
                        <button type="button" onClick={() => { setDeleting(null); }}>
                          {t('actions.cancel')}
                        </button>
                      </span>
                    ) : (
                      <IconButton icon="trash" tone="danger" tipAlign="end" label={t('admin.users.delete')} onClick={() => { setDeleting(user.id); }} />
                    )}
                  </>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}
