// Client stitching of a channel (now, preload, advance at the boundary), filled by plan `m6-stitch`.
import { LiveEngineUnavailable, type LiveEngineFactory } from './engine';

export const createStitchEngine: LiveEngineFactory = () => {
  throw new LiveEngineUnavailable('clientStitching');
};
