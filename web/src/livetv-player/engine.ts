import type { components } from '../api/schema.gen';
import type { AppServices } from '../app/context';

/**
 * Engine contract of the live player page (M6 wave 0d, D-8 of plan `m6-wave0d`, extended in wave 0e), frozen for wave 2:
 * client stitching (`stitch.ts`, `m6-stitch`) and shared live HLS (`liveHls.ts`, `m6-livehls`) implement it, the page
 * only drives it. Plan `unified-player` (D141) lifted the freeze and added volume, seek and picture in picture.
 */
export type ChannelPlayResponse = components['schemas']['ChannelPlayResponse'];
export type ProgramView = components['schemas']['ProgramView'];
export type LiveTvPlayback = components['schemas']['LiveTvPlayback'];
export type ChannelPlayRequest = components['schemas']['ChannelPlayRequest'];

export type LiveEngineState = 'starting' | 'playing' | 'paused' | 'buffering' | 'timeshift' | 'ended';
export type LiveEndReason = 'revoked' | 'gone' | 'stopped' | 'replaced' | 'limit';
export interface LiveProgramState {
  readonly program: ProgramView;
  readonly next: ProgramView | null;
}
export interface LiveEngineHost {
  readonly container: HTMLElement;
  /** The page's channel; the play answer carries no channel id. */
  readonly channelId: string;
  /** API client, auth session, base URL and event hub of the app. */
  readonly services: AppServices;
  /** The body the page sent to `play` in this round, for re-decide and re-play with the same profile and language. */
  readonly playRequest: ChannelPlayRequest;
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
  /** 0..1 on every element of the engine, also those loaded later; 0 mutes. */
  setVolume(volume: number): void;
  readonly canSeek: boolean;
  /** What the server's timeshift rule allows, on the server clock; null while unknown or where `canSeek` is false. */
  seekRange(): { readonly start: Date; readonly end: Date } | null;
  /** Program date-time to play from, clamped into `seekRange()`; no-op where `canSeek` is false. */
  seekTo(at: Date): Promise<void>;
  /** The element for picture in picture; null where the engine swaps elements. */
  pictureInPictureElement(): HTMLVideoElement | null;
  /** Program date-time of the frame on screen. */
  shownAt(): Date | null;
}
export type LiveEngineFactory = (play: ChannelPlayResponse, host: LiveEngineHost) => LiveEngine;
export class LiveEngineUnavailable extends Error {}
