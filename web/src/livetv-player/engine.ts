import type { components } from '../api/schema.gen';

/**
 * Engine contract of the live player page (M6 wave 0d, D-8 of plan `m6-wave0d`), frozen for wave 2: client stitching
 * (`stitch.ts`, `m6-stitch`) and shared live HLS (`liveHls.ts`, `m6-livehls`) implement it, the page only drives it.
 */
export type ChannelPlayResponse = components['schemas']['ChannelPlayResponse'];
export type ProgramView = components['schemas']['ProgramView'];
export type LiveTvPlayback = components['schemas']['LiveTvPlayback'];

export type LiveEngineState = 'starting' | 'playing' | 'paused' | 'buffering' | 'timeshift' | 'ended';
export type LiveEndReason = 'revoked' | 'gone' | 'stopped' | 'replaced' | 'limit';
export interface LiveProgramState {
  readonly program: ProgramView;
  readonly next: ProgramView | null;
}
export interface LiveEngineHost {
  readonly container: HTMLElement;
  onProgram(state: LiveProgramState): void;
  onState(state: LiveEngineState, behindLiveMs: number): void;
  onFirstFrame(at: Date): void;
  onEnded(reason: LiveEndReason): void;
  onError(code: string): void;
}
export interface LiveEngine {
  readonly canGoLive: boolean;
  start(): Promise<void>;
  /** Ends the preloaded session before the current one. */
  stop(): Promise<void>;
  pause(): void;
  resume(): Promise<void>;
  /** No-op where `canGoLive` is false. */
  goLive(): Promise<void>;
  setMuted(muted: boolean): void;
  /** Program date-time of the frame on screen. */
  shownAt(): Date | null;
}
export type LiveEngineFactory = (play: ChannelPlayResponse, host: LiveEngineHost) => LiveEngine;
export class LiveEngineUnavailable extends Error {}
