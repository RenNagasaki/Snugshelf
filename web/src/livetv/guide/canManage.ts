import { useChannels, useFillerPresets, useLiveTvOptions } from '../api';

/**
 * Who reaches the management pages: the effective create right of `GET /livetv/options`, an editable channel, or an
 * own filler preset (owners keep their presets after the right is revoked).
 */
export function useCanManage(): boolean {
  const options = useLiveTvOptions();
  const channels = useChannels();
  const presets = useFillerPresets();
  return options.data?.canCreateChannels === true || channels.data?.some((c) => c.canEdit) === true || presets.data?.some((p) => p.canEdit) === true;
}
