import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { useChannels } from '../livetv/api';
import { useChannelEvents } from '../livetv/events';
import { useCanManage } from '../livetv/guide/canManage';
import { ChannelList, useNowBoundary } from '../livetv/list/ChannelList';
import '../livetv/livetv.css';
import { PageHeader } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { ListBones, Skeleton } from '../ui/Skeleton';
import { IconLink } from '../ui/IconButton';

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
            <IconLink to="/livetv/channels" icon="sliders" label={t('livetv.list.manage')} tipAlign="end" />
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
