// Shared live HLS playback of a channel (l1 token, timeshift), filled by plan `m6-livehls`.
import { LiveEngineUnavailable, type LiveEngineFactory } from './engine';

export const createLiveHlsEngine: LiveEngineFactory = () => {
  throw new LiveEngineUnavailable('liveHls');
};
