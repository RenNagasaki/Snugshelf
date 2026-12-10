import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useAuth, useServices } from '../app/context';
import { useCursorList } from '../cleanup/paging';
import { deviceKeys, useApiKeys, useMyDevices, type AdminDeviceView, type ApiKeyCreated, type DeviceView } from '../devices/api';
import { useIptvUrls } from '../devices/iptvUrls';
import { ConfirmButton } from '../ui/ConfirmButton';
import { Card, PageHeader, Tag } from '../ui/blocks';
import { formatDate } from '../ui/format';
import { CopyField, ErrorText, Field, Notice } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { useUsers } from '../ui/users';
import './devices.css';

/** Status cell of a device: revoked with its date, otherwise active; marks for this device and API key devices. */
function DeviceTags({ device, current }: { readonly device: Pick<DeviceView, 'revokedAt' | 'apiKeyId'>; readonly current: boolean }) {
  const { t, i18n } = useTranslation();
  return (
    <span className="device-tags">
      {device.revokedAt === null ? (
        <Tag tone="ok">{t('devices.active')}</Tag>
      ) : (
        <Tag tone="danger">{t('devices.revokedAt', { date: formatDate(device.revokedAt, i18n.language) })}</Tag>
      )}
      {current && <Tag tone="info">{t('devices.current')}</Tag>}
      {device.apiKeyId !== null && <Tag>{t('devices.apiKeyDevice')}</Tag>}
    </span>
  );
}

function platformText(platform: string, appVersion: string | null): string {
  return appVersion === null || appVersion === '' ? platform : `${platform} ${appVersion}`;
}

/**
 * Revoking the calling device ends this sign-in on the server; the WebUI then signs out like the logout of the
 * profile menu (D138 decision 6).
 */
function useRevokeDevice(path: '/api/v1/users/me/devices/{id}' | '/api/v1/devices/{id}') {
  const { api, session } = useServices();
  const auth = useAuth();
  const queries = useQueryClient();
  const navigate = useNavigate();
  return useMutation({
    mutationFn: async (id: string) => {
      unwrap(await api.DELETE(path, { params: { path: { id } } }));
      return id;
    },
    onSuccess: async (id) => {
      if (auth.status === 'signedIn' && auth.deviceId === id) {
        await session.logout();
        await navigate({ to: '/login' });
        return;
      }
      await queries.invalidateQueries({ queryKey: deviceKeys.all });
    },
  });
}

/** Own devices and API keys (`/devices`, D138). */
export function DevicesPage() {
  const { t } = useTranslation();
  return (
    <section className="devices-page">
      <PageHeader title={t('devices.title')} lead={t('devices.lead')} />
      <MyDevices />
      <ApiKeys />
    </section>
  );
}

function MyDevices() {
  const { t, i18n } = useTranslation();
  const devices = useMyDevices();
  const revoke = useRevokeDevice('/api/v1/users/me/devices/{id}');
  return (
    <Card title={t('devices.listTitle')}>
      <ErrorText error={devices.error ?? revoke.error} />
      {devices.data?.length === 0 && <p className="hint">{t('devices.empty')}</p>}
      {devices.data !== undefined && devices.data.length > 0 && (
        <table className="devices-table">
          <thead>
            <tr>
              <th scope="col">{t('devices.name')}</th>
              <th scope="col">{t('devices.platform')}</th>
              <th scope="col">{t('devices.lastSeen')}</th>
              <th scope="col">{t('devices.created')}</th>
              <th scope="col">{t('devices.status')}</th>
              <th scope="col">{t('devices.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {devices.data.map((device) => (
              <tr key={device.id}>
                <td>{device.name}</td>
                <td>{platformText(device.platform, device.appVersion)}</td>
                <td>{formatDate(device.lastSeenAt, i18n.language)}</td>
                <td>{formatDate(device.createdAt, i18n.language)}</td>
                <td>
                  <DeviceTags device={device} current={device.current} />
                </td>
                <td className="actions">
                  {device.revokedAt === null && (
                    <ConfirmButton
                      text={t('devices.revoke')}
                      label={t('devices.revokeFor', { name: device.name })}
                      confirmLabel={device.current ? t('devices.confirmRevokeCurrent') : t('devices.confirmRevoke', { name: device.name })}
                      busy={revoke.isPending}
                      onConfirm={() => { revoke.mutate(device.id); }}
                    />
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Card>
  );
}

/** M3U and XMLTV URLs of a new key for IPTV apps; they carry the key, so they are shown only with it. */
function IptvFields({ apiKey }: { readonly apiKey: string }) {
  const { t } = useTranslation();
  const urls = useIptvUrls(apiKey);
  return (
    <>
      <p className="hint">{t('apiKeys.iptvHint')}</p>
      <CopyField label={t('apiKeys.iptvPlaylist')} value={urls.playlist} copyLabel={t('apiKeys.copyPlaylist')} />
      <CopyField label={t('apiKeys.iptvGuide')} value={urls.guide} copyLabel={t('apiKeys.copyGuide')} />
    </>
  );
}

function ApiKeys() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const keys = useApiKeys();
  const [name, setName] = useState('');
  // The plaintext key lives only here until "Done": the server never returns it again (D138 decision 2).
  const [created, setCreated] = useState<ApiKeyCreated | null>(null);
  const create = useMutation({
    mutationFn: async (keyName: string) => unwrap(await api.POST('/api/v1/users/me/api-keys', { body: { name: keyName } })),
    onSuccess: async (key) => {
      setCreated(key);
      setName('');
      await queries.invalidateQueries({ queryKey: deviceKeys.all });
    },
  });
  const remove = useMutation({
    mutationFn: async (id: string) => {
      unwrap(await api.DELETE('/api/v1/users/me/api-keys/{id}', { params: { path: { id } } }));
    },
    onSuccess: async () => {
      await queries.invalidateQueries({ queryKey: deviceKeys.all });
    },
  });
  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    setCreated(null);
    create.mutate(name.trim());
  };
  return (
    <Card title={t('apiKeys.title')}>
      <p className="hint">{t('apiKeys.lead')}</p>
      <form className="api-key-form" onSubmit={onSubmit}>
        <Field label={t('apiKeys.name')} autoComplete="off" required maxLength={64} value={name} onChange={(e) => { setName(e.target.value); }} />
        <button type="submit" disabled={create.isPending || name.trim() === ''}>
          {t('apiKeys.create')}
        </button>
      </form>
      <ErrorText error={create.error} />
      {created !== null && (
        <div className="api-key-created" role="region" aria-label={t('apiKeys.createdTitle')}>
          <Notice>{t('apiKeys.createdOnce', { name: created.name })}</Notice>
          <CopyField label={t('apiKeys.key')} value={created.key} copyLabel={t('apiKeys.copy')} />
          <IptvFields apiKey={created.key} />
          <button type="button" onClick={() => { setCreated(null); }}>
            {t('apiKeys.done')}
          </button>
        </div>
      )}
      <ErrorText error={keys.error ?? remove.error} />
      {keys.data?.length === 0 && <p className="hint">{t('apiKeys.empty')}</p>}
      {keys.data !== undefined && keys.data.length > 0 && (
        <table className="devices-table">
          <thead>
            <tr>
              <th scope="col">{t('apiKeys.name')}</th>
              <th scope="col">{t('devices.created')}</th>
              <th scope="col">{t('apiKeys.lastUsed')}</th>
              <th scope="col">{t('devices.status')}</th>
              <th scope="col">{t('devices.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {keys.data.map((key) => (
              <tr key={key.id}>
                <td>{key.name}</td>
                <td>{formatDate(key.createdAt, i18n.language)}</td>
                <td>{formatDate(key.lastUsedAt, i18n.language)}</td>
                <td>{key.valid ? <Tag tone="ok">{t('apiKeys.valid')}</Tag> : <Tag tone="warn">{t('apiKeys.invalid')}</Tag>}</td>
                <td className="actions">
                  <ConfirmButton
                    icon="trash"
                    tipAlign="end"
                    text={t('apiKeys.delete')}
                    label={t('apiKeys.deleteFor', { name: key.name })}
                    confirmLabel={t('apiKeys.confirmDelete', { name: key.name })}
                    busy={remove.isPending}
                    onConfirm={() => { remove.mutate(key.id); }}
                  />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Card>
  );
}

type LinkOutcome = 'approved' | 'denied';

/** Approve or deny a device code (`/link?code=`, D138 decision 7). A code from the link is looked up right away. */
export function LinkDevicePage({ code }: { readonly code?: string }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const [typed, setTyped] = useState(code ?? '');
  const [submitted, setSubmitted] = useState(code?.trim() ?? '');
  const [outcome, setOutcome] = useState<LinkOutcome | null>(null);
  const lookup = useQuery({
    queryKey: ['devices', 'link', submitted],
    queryFn: async () => unwrap(await api.POST('/api/v1/auth/device-code/lookup', { body: { userCode: submitted } })),
    enabled: submitted !== '' && outcome === null,
    retry: false,
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
  });
  const decide = useMutation({
    mutationFn: async (approve: boolean): Promise<LinkOutcome> => {
      const body = { userCode: submitted };
      unwrap(await (approve ? api.POST('/api/v1/auth/device-code/approve', { body }) : api.POST('/api/v1/auth/device-code/deny', { body })));
      return approve ? 'approved' : 'denied';
    },
    onSuccess: (result) => {
      setOutcome(result);
    },
  });
  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    const next = typed.trim();
    decide.reset();
    if (next === submitted) void lookup.refetch();
    else setSubmitted(next);
  };
  const device = lookup.data;
  return (
    <section className="link-page">
      <PageHeader title={t('link.title')} lead={t('link.lead')} />
      {outcome === null ? (
        <Card>
          <form className="link-form" onSubmit={onSubmit}>
            <Field label={t('link.code')} autoComplete="off" autoCapitalize="characters" spellCheck={false} required value={typed} onChange={(e) => { setTyped(e.target.value); }} />
            <button type="submit" disabled={lookup.isFetching}>
              {t('link.lookup')}
            </button>
          </form>
          {lookup.isFetching && <p role="status">{t('link.loading')}</p>}
          <ErrorText error={lookup.error ?? decide.error} />
          {device !== undefined && !lookup.isFetching && lookup.error === null && (
            <div className="link-device" role="region" aria-label={t('link.deviceTitle')}>
              <dl>
                <dt>{t('link.deviceName')}</dt>
                <dd>{device.deviceName}</dd>
                <dt>{t('devices.platform')}</dt>
                <dd>{device.platform}</dd>
                <dt>{t('link.appVersion')}</dt>
                <dd>{device.appVersion ?? '–'}</dd>
                <dt>{t('link.ip')}</dt>
                <dd>{device.ip}</dd>
                <dt>{t('link.expiresAt')}</dt>
                <dd>{formatDate(device.expiresAt, i18n.language)}</dd>
              </dl>
              <p className="warning" role="note">
                {t('link.warning')}
              </p>
              <div className="actions">
                <button type="button" disabled={decide.isPending} onClick={() => { decide.mutate(true); }}>
                  {t('link.approve')}
                </button>
                <button type="button" className="danger" disabled={decide.isPending} onClick={() => { decide.mutate(false); }}>
                  {t('link.deny')}
                </button>
              </div>
            </div>
          )}
        </Card>
      ) : (
        <Card>
          <Notice>{outcome === 'approved' ? t('link.approved') : t('link.denied')}</Notice>
        </Card>
      )}
    </section>
  );
}

/** All devices of all users (`/admin/devices`, D138): user filter, revoked ones on request, more by cursor. */
export function AdminDevicesPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const auth = useAuth();
  const users = useUsers();
  const [userId, setUserId] = useState('');
  const [includeRevoked, setIncludeRevoked] = useState(false);
  const { query, items } = useCursorList<AdminDeviceView>(deviceKeys.admin(userId, includeRevoked), async (cursor, signal) =>
    unwrap(
      await api.GET('/api/v1/devices', {
        params: {
          query: {
            ...(userId === '' ? {} : { userId }),
            ...(includeRevoked ? { includeRevoked: true } : {}),
            ...(cursor === null ? {} : { cursor }),
          },
        },
        signal,
      }),
    ),
  );
  const revoke = useRevokeDevice('/api/v1/devices/{id}');
  const currentDevice = auth.status === 'signedIn' ? auth.deviceId : null;
  return (
    <section className="devices-page">
      <PageHeader title={t('adminDevices.title')} lead={t('adminDevices.lead')} />
      <div className="devices-filter">
        <div className="field">
          <label htmlFor="admin-devices-user">{t('adminDevices.user')}</label>
          <select id="admin-devices-user" value={userId} onChange={(e) => { setUserId(e.target.value); }}>
            <option value="">{t('adminDevices.allUsers')}</option>
            {users.data?.map((u) => (
              <option key={u.id} value={u.id}>
                {u.name}
              </option>
            ))}
          </select>
        </div>
        <label className="choice">
          <input type="checkbox" checked={includeRevoked} onChange={(e) => { setIncludeRevoked(e.target.checked); }} />
          {t('adminDevices.includeRevoked')}
        </label>
      </div>
      <ErrorText error={query.error ?? revoke.error} />
      {query.isSuccess && items.length === 0 && <p className="hint">{t('adminDevices.empty')}</p>}
      {items.length > 0 && (
        <table className="devices-table">
          <thead>
            <tr>
              <th scope="col">{t('adminDevices.user')}</th>
              <th scope="col">{t('devices.name')}</th>
              <th scope="col">{t('devices.platform')}</th>
              <th scope="col">{t('devices.lastSeen')}</th>
              <th scope="col">{t('devices.created')}</th>
              <th scope="col">{t('devices.status')}</th>
              <th scope="col">{t('devices.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {items.map((device) => (
              <tr key={device.id}>
                <td>{device.userName}</td>
                <td>{device.name}</td>
                <td>{platformText(device.platform, device.appVersion)}</td>
                <td>{formatDate(device.lastSeenAt, i18n.language)}</td>
                <td>{formatDate(device.createdAt, i18n.language)}</td>
                <td>
                  <DeviceTags device={device} current={device.id === currentDevice} />
                  {device.apiKeyDeleted && <Tag tone="warn">{t('adminDevices.apiKeyDeleted')}</Tag>}
                </td>
                <td className="actions">
                  {device.revokedAt === null && (
                    <ConfirmButton
                      text={t('devices.revoke')}
                      label={t('adminDevices.revokeFor', { name: device.name, user: device.userName })}
                      confirmLabel={
                        device.id === currentDevice ? t('devices.confirmRevokeCurrent') : t('devices.confirmRevoke', { name: device.name })
                      }
                      busy={revoke.isPending}
                      onConfirm={() => { revoke.mutate(device.id); }}
                    />
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {query.hasNextPage && (
        <IconButton icon="chevronDown" tipAlign="start" label={t('adminDevices.more')} disabled={query.isFetchingNextPage} onClick={() => { void query.fetchNextPage(); }} />
      )}
    </section>
  );
}
