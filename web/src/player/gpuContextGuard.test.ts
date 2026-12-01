import { afterEach, describe, expect, it } from 'vitest';
import { guardGpuContexts, type GpuContextType } from './gpuContextGuard';

class FakeCanvas {
  readonly requested: string[] = [];
  getContext(type: string): unknown {
    this.requested.push(type);
    return { type, owner: this };
  }
}

const original = Object.getOwnPropertyDescriptor(FakeCanvas.prototype, 'getContext');

afterEach(() => {
  if (original) Object.defineProperty(FakeCanvas.prototype, 'getContext', original);
});

function guarded(usable: GpuContextType[]) {
  const probed: GpuContextType[] = [];
  guardGpuContexts(FakeCanvas.prototype, (type) => {
    probed.push(type);
    return usable.includes(type);
  });
  return { canvas: new FakeCanvas(), probed };
}

describe('guardGpuContexts', () => {
  it('returns null for a WebGL type whose probe fails and never asks the canvas', () => {
    const { canvas } = guarded([]);
    expect(canvas.getContext('webgl2')).toBeNull();
    expect(canvas.getContext('webgl')).toBeNull();
    expect(canvas.requested).toEqual([]);
    expect(canvas.getContext('2d')).toEqual({ type: '2d', owner: canvas });
    expect(canvas.requested).toEqual(['2d']);
  });

  it('hands a usable WebGL type to the canvas the call was made on', () => {
    const { canvas, probed } = guarded(['webgl2']);
    expect(canvas.getContext('webgl2')).toEqual({ type: 'webgl2', owner: canvas });
    expect(canvas.getContext('webgl')).toBeNull();
    expect(canvas.requested).toEqual(['webgl2']);
    expect(probed).toEqual(['webgl2', 'webgl']);
  });

  it('never probes for 2d or other types', () => {
    const { canvas, probed } = guarded([]);
    expect(canvas.getContext('bitmaprenderer')).toEqual({ type: 'bitmaprenderer', owner: canvas });
    expect(probed).toEqual([]);
  });
});
