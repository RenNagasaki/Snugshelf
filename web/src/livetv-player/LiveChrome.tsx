import type { ReactNode } from 'react';
import type { LiveEngine, LiveEngineState, LiveProgramState } from './engine';

export interface LiveChromeProps {
  readonly state: LiveProgramState | null;
  readonly channelId: string;
  readonly engine: LiveEngine | null;
  readonly engineState: LiveEngineState;
}

/**
 * Live chrome of client stitching (live badge, now/next, channel up/down, mute, logo overlay), filled by plan
 * `m6-stitch`; never a second pause control (the page owns pause/resume and "Back to live").
 */
export const LiveChrome: (props: LiveChromeProps) => ReactNode = () => null;
