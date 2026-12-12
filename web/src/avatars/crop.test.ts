import { describe, expect, it } from 'vitest';
import { initialCrop, keyCrop, logoAspect, moveCrop, resizeCrop, squareAspect } from './crop';

describe('initialCrop', () => {
  it('takes the largest centred square for users', () => {
    expect(initialCrop({ width: 300, height: 200 }, squareAspect)).toEqual({ x: 50, y: 0, width: 200, height: 200 });
    expect(initialCrop({ width: 120, height: 400 }, squareAspect)).toEqual({ x: 0, y: 140, width: 120, height: 120 });
  });

  it('keeps a logo between 1:1 and 4:1 like the server default', () => {
    expect(initialCrop({ width: 300, height: 100 }, logoAspect)).toEqual({ x: 0, y: 0, width: 300, height: 100 });
    expect(initialCrop({ width: 1000, height: 100 }, logoAspect)).toEqual({ x: 300, y: 0, width: 400, height: 100 });
    expect(initialCrop({ width: 100, height: 300 }, logoAspect)).toEqual({ x: 0, y: 100, width: 100, height: 100 });
  });
});

describe('moveCrop', () => {
  it('stops at the image edges', () => {
    const crop = { x: 50, y: 0, width: 200, height: 200 };
    expect(moveCrop(crop, 500, -20, { width: 300, height: 200 })).toEqual({ x: 100, y: 0, width: 200, height: 200 });
    expect(moveCrop(crop, -500, 0, { width: 300, height: 200 })).toEqual({ x: 0, y: 0, width: 200, height: 200 });
  });
});

describe('resizeCrop', () => {
  const image = { width: 300, height: 200 };

  it('keeps a square square and inside the image', () => {
    expect(resizeCrop({ x: 50, y: 50, width: 100, height: 100 }, 30, 5, image, squareAspect)).toEqual({ x: 50, y: 50, width: 130, height: 130 });
    expect(resizeCrop({ x: 50, y: 50, width: 100, height: 100 }, 400, 0, image, squareAspect)).toEqual({ x: 50, y: 50, width: 150, height: 150 });
    expect(resizeCrop({ x: 50, y: 50, width: 100, height: 100 }, -400, 0, image, squareAspect)).toEqual({ x: 50, y: 50, width: 16, height: 16 });
  });

  it('lets a logo change its aspect only between 1:1 and 4:1', () => {
    const crop = { x: 0, y: 0, width: 200, height: 100 };
    expect(resizeCrop(crop, 0, -80, image, logoAspect)).toEqual({ x: 0, y: 0, width: 200, height: 50 });
    expect(resizeCrop(crop, 0, 150, image, logoAspect)).toEqual({ x: 0, y: 0, width: 200, height: 200 });
    expect(resizeCrop(crop, 100, 0, image, logoAspect)).toEqual({ x: 0, y: 0, width: 300, height: 100 });
  });
});

describe('keyCrop', () => {
  const image = { width: 300, height: 200 };
  const crop = { x: 50, y: 50, width: 100, height: 100 };

  it('moves with arrows and resizes with Shift', () => {
    expect(keyCrop(crop, 'ArrowRight', false, 3, image, squareAspect)).toEqual({ ...crop, x: 53 });
    expect(keyCrop(crop, 'ArrowUp', false, 3, image, squareAspect)).toEqual({ ...crop, y: 47 });
    expect(keyCrop(crop, 'ArrowDown', true, 3, image, squareAspect)).toEqual({ ...crop, width: 103, height: 103 });
  });

  it('ignores other keys', () => {
    expect(keyCrop(crop, 'Enter', false, 3, image, squareAspect)).toBeNull();
  });
});
