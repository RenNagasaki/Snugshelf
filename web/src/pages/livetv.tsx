import { Link } from '@tanstack/react-router';
import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { useChannels, useFillerPresets, useLiveTvOptions } from '../livetv/api';
import { useChannelEvents } from '../livetv/events';
import { ChannelList, useNowBoundary } from '../livetv/list/ChannelList';
import '../livetv/livetv.css';
import { PageHeader } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { ListBones, Skeleton } from '../ui/Skeleton';

/**
 * Who reaches the management pages: the effective create right of `GET /livetv/options`, an editable channel, or an
 * own filler preset (owners keep their presets after the right is revoked).
 */
function useCanManage(): boolean {
  const options = useLiveTvOptions();
  const channels = useChannels();
  const presets = useFillerPresets();
  return options.data?.canCreateChannels === true || channels.data?.some((c) => c.canEdit) === true || presets.data?.some((p) => p.canEdit) === true;
}

/** Channel list `/livetv` (area `livetv`): channels with now and next, a link to the player per row. */
export function LiveTvPage() {
  const { t } = useTranslation();
  useChannelEvents();
  const channels = useChannels();
  const canManage = useCanManage();
  const { refetch } = channels;
  const refetchList = useCallback(() => refetch({ cancelRefetch: false }), [refetch]);
  useNowBoundary(channels.data, refetchList);
  return (
    <section className="livetv" data-page="livetv-list">
      <PageHeader
        title={t('livetv.pages.list')}
        actions={
          canManage ? (
            <Link to="/livetv/channels" className="button">
              {t('livetv.list.manage')}
            </Link>
          ) : undefined
        }
      />
      {channels.isPending ? (
        <Skeleton>
          <ListBones />
        </Skeleton>
      ) : channels.isError ? (
        <ErrorText error={channels.error} />
      ) : (
        <ChannelList channels={channels.data} refetch={refetchList} />
      )}
    </section>
  );
}
