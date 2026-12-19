export type GpuContextType = 'webgl' | 'webgl2';

interface ContextSource {
  getContext(type: string, options?: unknown): unknown;
}

/** True when a fresh canvas gets a context of this type that is not lost. */
export type GpuContextProbe = (type: GpuContextType) => boolean;

function isGpuType(type: string): type is GpuContextType {
  return type === 'webgl' || type === 'webgl2';
}

/**
 * Makes `getContext('webgl' | 'webgl2')` return `null` without touching the canvas when the probe fails.
 * JASSUB tries WebGL2, WebGL1 and 2D on the same canvas, and a canvas that once handed out a (lost) WebGL
 * context refuses every other type, so its 2D fallback only works if WebGL never touched the canvas.
 */
export function guardGpuContexts(target: ContextSource, probe: GpuContextProbe): void {
  // eslint-disable-next-line @typescript-eslint/unbound-method -- a prototype method, called with the canvas as this
  const original = target.getContext;
  target.getContext = function (this: ContextSource, type: string, options?: unknown): unknown {
    if (isGpuType(type) && !probe(type)) return null;
    return original.call(this, type, options);
  };
}

/** Probes on a throwaway 1x1 OffscreenCanvas; WebKit may hand out a context that is already lost. */
export const probeOffscreenGpu: GpuContextProbe = (type) => {
  const canvas = new OffscreenCanvas(1, 1);
  const context = type === 'webgl2' ? canvas.getContext('webgl2') : canvas.getContext('webgl');
  if (context === null) return false;
  const usable = !context.isContextLost();
  context.getExtension('WEBGL_lose_context')?.loseContext();
  return usable;
};
