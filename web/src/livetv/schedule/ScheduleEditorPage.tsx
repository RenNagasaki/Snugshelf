import { Link } from '@tanstack/react-router';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../app/context';
import { PageHeader } from '../../ui/blocks';
import { ErrorText, Notice } from '../../ui/forms';
import { ListBones, Skeleton } from '../../ui/Skeleton';
import { useChannel, useFillerPresets, usePutSchedule, useSchedule } from '../api';
import { ChangedNotice, codeOf, gateScreen, useBaseline, useFieldMessages } from '../channels/editorParts';
import { useChannelEvents } from '../events';
import '../livetv.css';
import type { ChannelView, FillerPresetView, ScheduleView } from '../model';
import { AudioPins } from './AudioPins';
import { BlockEditor, FillerSet, type EditorContext } from './ScheduleParts';
import { fromView, move, newBlock, scheduleLimits, toView, validate, type ScheduleError } from './scheduleForm';
import './schedule.css';

/** Schedule editor `/livetv/channels/$id/schedule` (owner and admins). */
export function ScheduleEditorPage({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  useChannelEvents();
  const channel = useChannel(id);
  const schedule = useSchedule(id);
  const presets = useFillerPresets();
  const error = channel.error ?? schedule.error;
  const screen = gateScreen(error, channel.data?.canEdit, channel.data !== undefined && schedule.data !== undefined);
  return (
    <section className="livetv" data-page="livetv-schedule" data-channel-id={id}>
      <PageHeader
        title={t('livetv.pages.schedule')}
        lead={channel.data?.name}
        actions={
          <Link to="/livetv/channels/$id" params={{ id }} className="button">
            {t('livetv.schedule.channelSettings')}
          </Link>
        }
      />
      {screen ??
        (channel.data === undefined || schedule.data === undefined || presets.isPending ? (
          <Skeleton>
            <ListBones />
          </Skeleton>
        ) : (
          <ScheduleEditor
            id={id}
            channel={channel.data}
            live={schedule.data}
            presets={presets.data ?? []}
            presetsError={presets.error}
            refetch={schedule.refetch}
          />
        ))}
    </section>
  );
}

function ScheduleEditor({
  id,
  channel,
  live,
  presets,
  presetsError,
  refetch,
}: {
  readonly id: string;
  readonly channel: ChannelView;
  readonly live: ScheduleView;
  readonly presets: readonly FillerPresetView[];
  readonly presetsError: unknown;
  readonly refetch: () => Promise<{ readonly data?: ScheduleView | undefined }>;
}) {
  const { t } = useTranslation();
  const auth = useAuth();
  const put = usePutSchedule();
  const editor = useBaseline(live, fromView, put.isPending);
  const [clientError, setClientError] = useState<ScheduleError | null>(null);
  const [savedNotice, setSavedNotice] = useState(false);
  const conflict = codeOf(put.error) === 'channel.version_conflict';
  const messages = useFieldMessages(clientError, conflict ? null : put.error);
  const { form } = editor;
  if (form === null) return null;
  const context: EditorContext = {
    ownerPresets: presets.filter((p) => p.ownerUserId === channel.ownerUserId),
    allPresets: presets,
    isOwner: auth.status === 'signedIn' && auth.userId === channel.ownerUserId,
    timeZone: channel.timeZone,
    hasRoundStarts: channel.roundStartMinutes !== null,
    messageAt: messages.at,
  };
  const change = (update: Parameters<typeof editor.setForm>[0]) => {
    setSavedNotice(false);
    editor.setForm(update);
  };
  const setBlocks = (blocks: typeof form.blocks) => {
    change((current) => ({ ...current, blocks }));
  };
  const reload = async () => {
    const fresh = await refetch();
    if (fresh.data !== undefined) editor.reset(fresh.data);
    put.reset();
    setClientError(null);
  };
  const submit = (e: SyntheticEvent) => {
    e.preventDefault();
    const invalid = validate(form);
    setClientError(invalid);
    setSavedNotice(false);
    if (invalid !== null) return;
    put.mutate(
      { id, body: toView(form) },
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
      {(editor.changed || conflict) && <ChangedNotice text={t('livetv.channel.changed')} error={conflict ? put.error : undefined} onReload={() => void reload()} />}
      <ErrorText error={presetsError} />
      <form className="livetv-form livetv-schedule" onSubmit={submit} aria-label={t('livetv.pages.schedule')} noValidate>
        <FillerSet
          scope="fillers"
          legend={t('livetv.schedule.channelFillers')}
          fillers={form.fillers}
          onChange={(fillers) => { change((current) => ({ ...current, fillers })); }}
          context={context}
        />
        {messages.at('fillers') !== null && (
          <p className="error" role="alert">
            {messages.at('fillers')}
          </p>
        )}
        {messages.at('blocks') !== null && (
          <p className="error" role="alert">
            {messages.at('blocks')}
          </p>
        )}
        {form.blocks.length === 0 && <p className="livetv-empty">{t('livetv.schedule.noBlocks')}</p>}
        {form.blocks.map((block, b) => (
          <BlockEditor
            key={block.key}
            block={block}
            index={b}
            count={form.blocks.length}
            context={context}
            onChange={(next) => { setBlocks(form.blocks.map((x, i) => (i === b ? next : x))); }}
            onRemove={() => { setBlocks(form.blocks.filter((_, i) => i !== b)); }}
            onMove={(by) => { setBlocks(move(form.blocks, b, by)); }}
          />
        ))}
        <div className="actions">
          <button type="button" disabled={form.blocks.length >= scheduleLimits.maxBlocks} onClick={() => { setBlocks([...form.blocks, newBlock()]); }}>
            {t('livetv.schedule.addBlock')}
          </button>
        </div>
        {clientError !== null && (
          <p className="error" role="alert">
            {t('livetv.schedule.checkFields')}
          </p>
        )}
        <ErrorText error={messages.unplaced} />
        {savedNotice && <Notice>{t('livetv.schedule.saved')}</Notice>}
        <div className="actions">
          <button type="submit" disabled={put.isPending}>
            {t('livetv.schedule.save')}
          </button>
        </div>
      </form>
      <AudioPins channelId={id} />
    </>
  );
}
