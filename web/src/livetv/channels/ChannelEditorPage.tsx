import { useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth, useServices } from '../../app/context';
import { PageHeader, Tag } from '../../ui/blocks';
import { ConfirmButton } from '../../ui/ConfirmButton';
import { ErrorText, Notice } from '../../ui/forms';
import { IconButton } from '../../ui/IconButton';
import { imageUrl } from '../../ui/items';
import { ListBones, Skeleton } from '../../ui/Skeleton';
import {
  liveTvKeys,
  useChannel,
  useCreateChannel,
  useDeleteChannel,
  useDeleteLogo,
  useLiveTvOptions,
  useLiveTvUsers,
  usePatchChannel,
  usePutLogo,
  useResetChannel,
} from '../api';
import { useChannelEvents } from '../events';
import '../livetv.css';
import { toInt, type ChannelView, type LiveTvOptionsView } from '../model';
import { ChannelFields, type Directory } from './ChannelFields';
import { fromView, hasChanges, newChannelForm, toCreate, toPatch, validateChannel, type ChannelForm, type FormError } from './channelForm';
import './channels.css';
import { ChangedNotice, codeOf, gateScreen, useBaseline, useFieldMessages } from './editorParts';

/** Logo limits of `PUT /channels/{id}/logo`, checked before the request. */
export const logoTypes: readonly string[] = ['image/png', 'image/webp'];
export const maxLogoBytes = 1_048_576;

const numberCodes = { 'channel.number_taken': 'number' };

function signedInUser(auth: ReturnType<typeof useAuth>) {
  return auth.status === 'signedIn' ? { userId: auth.userId, isAdmin: auth.role === 'admin' } : { userId: '', isAdmin: false };
}

/** Channel form `/livetv/channels/new` (no `id`) and channel settings `/livetv/channels/$id`. */
export function ChannelEditorPage({ id }: { readonly id?: string }) {
  const { t } = useTranslation();
  useChannelEvents();
  return (
    <section className="livetv" data-page={id === undefined ? 'livetv-channel-new' : 'livetv-channel'}>
      <PageHeader
        title={id === undefined ? t('livetv.pages.channelNew') : t('livetv.pages.channel')}
        actions={
          <Link to="/livetv/channels" className="button">
            {t('livetv.channel.backToList')}
          </Link>
        }
      />
      {id === undefined ? <CreateChannel /> : <EditChannel id={id} />}
    </section>
  );
}

function useDirectory(enabled: boolean): Directory {
  const users = useLiveTvUsers(enabled);
  return { users: users.data, error: users.error };
}

function CreateChannel() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { userId, isAdmin } = signedInUser(useAuth());
  const options = useLiveTvOptions();
  const create = useCreateChannel();
  const [form, setForm] = useState<ChannelForm | null>(null);
  const [clientError, setClientError] = useState<FormError | null>(null);
  if (form === null && options.data !== undefined) setForm(newChannelForm(options.data, userId));
  const directory = useDirectory(form?.visibility === 'selected');
  const messages = useFieldMessages(clientError, create.error, numberCodes);
  if (options.isError) return <ErrorText error={options.error} />;
  if (form === null || options.data === undefined) {
    return (
      <Skeleton>
        <ListBones />
      </Skeleton>
    );
  }
  const submit = (e: SyntheticEvent) => {
    e.preventDefault();
    const invalid = validateChannel(form, 'create');
    setClientError(invalid);
    if (invalid !== null) return;
    create.mutate(toCreate(form), {
      onSuccess: (view) => {
        void navigate({ to: '/livetv/channels/$id/schedule', params: { id: view.id } });
      },
    });
  };
  return (
    <form className="livetv-form" onSubmit={submit} aria-label={t('livetv.pages.channelNew')} noValidate>
      <ChannelFields
        mode="create"
        form={form}
        change={(patch) => { setForm({ ...form, ...patch }); }}
        options={options.data}
        ownerId={userId}
        isAdmin={isAdmin}
        directory={directory}
        messageAt={messages.at}
      />
      <ErrorText error={messages.unplaced} />
      <div className="actions">
        <button type="submit" disabled={create.isPending}>
          {t('livetv.channel.create')}
        </button>
      </div>
    </form>
  );
}

function EditChannel({ id }: { readonly id: string }) {
  const channel = useChannel(id);
  const options = useLiveTvOptions();
  const screen = gateScreen(channel.error, channel.data?.canEdit, channel.data !== undefined);
  if (screen !== null) return screen;
  if (options.isError) return <ErrorText error={options.error} />;
  if (channel.data === undefined || options.data === undefined) {
    return (
      <Skeleton>
        <ListBones />
      </Skeleton>
    );
  }
  return <EditForm id={id} live={channel.data} options={options.data} refetch={channel.refetch} />;
}

function EditForm({
  id,
  live,
  options,
  refetch,
}: {
  readonly id: string;
  readonly live: ChannelView;
  readonly options: LiveTvOptionsView;
  readonly refetch: () => Promise<{ readonly data?: ChannelView | undefined }>;
}) {
  const { t } = useTranslation();
  const { isAdmin } = signedInUser(useAuth());
  const patch = usePatchChannel();
  const editor = useBaseline(live, fromView, patch.isPending);
  const [clientError, setClientError] = useState<FormError | null>(null);
  const [savedNotice, setSavedNotice] = useState(false);
  const directory = useDirectory(editor.form?.visibility === 'selected' || isAdmin);
  const messages = useFieldMessages(clientError, codeOf(patch.error) === 'channel.version_conflict' ? null : patch.error, numberCodes);
  const { baseline, form } = editor;
  if (baseline === null || form === null) return null;
  const known = directory.users === undefined ? null : new Set(directory.users.map((u) => u.id));
  const body = toPatch(baseline, form, known);
  const reload = async () => {
    const fresh = await refetch();
    if (fresh.data !== undefined) editor.reset(fresh.data);
    patch.reset();
    setClientError(null);
  };
  const submit = (e: SyntheticEvent) => {
    e.preventDefault();
    const invalid = validateChannel(form, 'edit');
    setClientError(invalid);
    setSavedNotice(false);
    if (invalid !== null) return;
    patch.mutate(
      { id, body },
      {
        onSuccess: (view) => {
          editor.saved(view);
          setSavedNotice(true);
        },
      },
    );
  };
  return (
    <>
      {(editor.changed || codeOf(patch.error) === 'channel.version_conflict') && (
        <ChangedNotice
          text={t('livetv.channel.changed')}
          error={codeOf(patch.error) === 'channel.version_conflict' ? patch.error : undefined}
          onReload={() => void reload()}
        />
      )}
      <Rating channel={live} />
      <form className="livetv-form" onSubmit={submit} aria-label={t('livetv.pages.channel')} noValidate>
        <ChannelFields
          mode="edit"
          form={form}
          change={(change) => {
            setSavedNotice(false);
            editor.setForm((current) => ({ ...current, ...change }));
          }}
          options={options}
          stored={{
            timeZone: baseline.timeZone,
            profileKey: baseline.profileKey,
            lowProfileKey: baseline.lowProfileKey ?? '',
            ownerUserId: baseline.ownerUserId,
            memberIds: baseline.memberIds,
          }}
          ownerId={baseline.ownerUserId}
          isAdmin={isAdmin}
          directory={directory}
          messageAt={messages.at}
        />
        <ErrorText error={messages.unplaced} />
        {savedNotice && <Notice>{t('livetv.channel.saved')}</Notice>}
        <div className="actions">
          <button type="submit" disabled={patch.isPending || (!hasChanges(body) && validateChannel(form, 'edit') === null)}>
            {t('livetv.channel.save')}
          </button>
        </div>
      </form>
      <Logo channel={live} />
      <Danger id={id} />
    </>
  );
}

/** Read-only rating of the live query (rating writes do not raise `version`). */
function Rating({ channel }: { readonly channel: ChannelView }) {
  const { t } = useTranslation();
  const age = toInt(channel.ageRating);
  return (
    <div className="livetv-rating" aria-label={t('livetv.channel.rating')} role="group">
      <p>
        {t('livetv.channel.rating')}: {age === null ? <span>{t('livetv.channel.notRated')}</span> : <Tag>{t('livetv.age', { age })}</Tag>}
      </p>
      {channel.hasUnrated && <p className="hint">{t('livetv.channel.hasUnrated')}</p>}
      {channel.ratingStale && <p className="hint">{t('livetv.channel.ratingStale')}</p>}
    </div>
  );
}

/** Logo upload and delete; PNG or WebP up to 1 MiB, refused before the request otherwise. */
function Logo({ channel }: { readonly channel: ChannelView }) {
  const { t } = useTranslation();
  const { baseUrl } = useServices();
  const client = useQueryClient();
  const put = usePutLogo();
  const remove = useDeleteLogo();
  const [refused, setRefused] = useState<string | null>(null);
  const setLogo = (logoUrl: string | null) => {
    client.setQueryData<ChannelView>(liveTvKeys.channel(channel.id), (old) => (old === undefined ? old : { ...old, logoUrl }));
  };
  const upload = (file: File | undefined) => {
    remove.reset();
    if (file === undefined) return;
    if (!logoTypes.includes(file.type)) {
      setRefused('errors.logo.unsupported');
      put.reset();
      return;
    }
    if (file.size > maxLogoBytes) {
      setRefused('errors.logo.too_large');
      put.reset();
      return;
    }
    setRefused(null);
    put.mutate({ id: channel.id, file }, { onSuccess: (result) => { setLogo(result.logoUrl); } });
  };
  return (
    <fieldset className="field livetv-logo-field">
      <legend>{t('livetv.channel.logo')}</legend>
      {channel.logoUrl === null ? (
        <p className="hint">{t('livetv.channel.noLogo')}</p>
      ) : (
        <img className="livetv-logo" src={imageUrl(baseUrl, channel.logoUrl)} alt={t('livetv.channel.logoPreview')} />
      )}
      <label className="field">
        {t('livetv.channel.logoFile')}
        <input
          type="file"
          accept={logoTypes.join(',')}
          onChange={(e) => {
            upload(e.target.files?.[0]);
            e.target.value = '';
          }}
        />
      </label>
      <p className="hint">{t('livetv.channel.logoHint')}</p>
      {refused !== null && (
        <p className="error" role="alert">
          {t(refused)}
        </p>
      )}
      <ErrorText error={put.error ?? remove.error} />
      {channel.logoUrl !== null && (
        <div className="actions">
          <IconButton icon="cross" tone="danger" label={t('livetv.channel.removeLogo')} tipAlign="start" disabled={remove.isPending} onClick={() => { remove.mutate(channel.id, { onSuccess: () => { setLogo(null); } }); }} />
        </div>
      )}
    </fieldset>
  );
}

function Danger({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const remove = useDeleteChannel();
  const reset = useResetChannel();
  return (
    <fieldset className="field">
      <legend>{t('livetv.channel.dangerZone')}</legend>
      <div className="actions">
        <ConfirmButton
          text={t('livetv.channel.reset')}
          question={t('livetv.channel.resetQuestion')}
          confirmLabel={t('livetv.channel.resetConfirm')}
          busy={reset.isPending}
          onConfirm={() => { reset.mutate(id); }}
        />
        <ConfirmButton
          text={t('livetv.channel.delete')}
          question={t('livetv.channel.deleteQuestion')}
          confirmLabel={t('livetv.channel.deleteConfirm')}
          busy={remove.isPending}
          onConfirm={() => {
            remove.mutate(id, { onSuccess: () => void navigate({ to: '/livetv/channels' }) });
          }}
        />
      </div>
      {reset.isSuccess && <Notice>{t('livetv.channel.resetAccepted')}</Notice>}
      <ErrorText error={reset.error ?? remove.error} />
    </fieldset>
  );
}
