import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { PageHeader } from '../../ui/blocks';
import { ErrorText } from '../../ui/forms';
import { ListBones, Skeleton } from '../../ui/Skeleton';
import { useChannels, useFillerPresets, useLiveTvOptions } from '../api';
import { useChannelEvents } from '../events';
import '../livetv.css';
import { byNumber, toInt } from '../model';
import './channels.css';

/**
 * Management list `/livetv/channels`: the editable channels of `GET /channels` (no request per channel), "New channel"
 * and the clip tag link with the effective create right, the preset link also for owners of presets (W-5, W-8).
 */
export function ManageChannelsPage() {
  const { t } = useTranslation();
  useChannelEvents();
  const channels = useChannels();
  const options = useLiveTvOptions();
  const presets = useFillerPresets();
  const canCreate = options.data?.canCreateChannels === true;
  const ownsPreset = presets.data?.some((p) => p.canEdit) === true;
  const editable = byNumber((channels.data ?? []).filter((c) => c.canEdit));
  return (
    <section className="livetv" data-page="livetv-manage">
      <PageHeader
        title={t('livetv.pages.manage')}
        actions={
          canCreate || ownsPreset ? (
            <>
              {canCreate && (
                <Link to="/livetv/channels/new" className="button">
                  {t('livetv.manage.newChannel')}
                </Link>
              )}
              <Link to="/livetv/fillers" className="button">
                {t('livetv.manage.fillers')}
              </Link>
              {canCreate && (
                <Link to="/livetv/clips" className="button">
                  {t('livetv.manage.clips')}
                </Link>
              )}
            </>
          ) : undefined
        }
      />
      {channels.isPending ? (
        <Skeleton>
          <ListBones />
        </Skeleton>
      ) : channels.isError ? (
        <ErrorText error={channels.error} />
      ) : editable.length === 0 ? (
        <p className="livetv-empty">{t('livetv.manage.empty')}</p>
      ) : (
        <ul className="livetv-list" aria-label={t('livetv.manage.listLabel')}>
          {editable.map((channel) => (
            <li key={channel.id} className="livetv-row livetv-manage-row">
              <span className="livetv-number">{toInt(channel.number)}</span>
              <span className="livetv-manage-name">{channel.name}</span>
              <span className="actions">
                <Link to="/livetv/channels/$id" params={{ id: channel.id }} className="button">
                  {t('livetv.manage.edit', { name: channel.name })}
                </Link>
                <Link to="/livetv/channels/$id/schedule" params={{ id: channel.id }} className="button">
                  {t('livetv.manage.schedule', { name: channel.name })}
                </Link>
              </span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
