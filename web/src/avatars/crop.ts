/** Crop rectangle in source pixels, as the upload routes take it. */
export interface CropRect {
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
}

export interface Size {
  readonly width: number;
  readonly height: number;
}

/** Allowed width / height of the crop: users 1:1, the logo 1:1 to 4:1 (`AvatarRules.AspectFits`). */
export interface AspectRange {
  readonly min: number;
  readonly max: number;
}

export const squareAspect: AspectRange = { min: 1, max: 1 };
export const logoAspect: AspectRange = { min: 1, max: 4 };

/** Smallest side the dialog lets a crop shrink to, unless the image itself is smaller. */
export const minCropSide = 16;

const clamp = (value: number, low: number, high: number) => Math.min(Math.max(value, low), high);

/** The largest centred rectangle within the aspect range, like the server's default crop. */
export function initialCrop(image: Size, aspect: AspectRange): CropRect {
  const ratio = clamp(image.width / image.height, aspect.min, aspect.max);
  const width = Math.min(image.width, Math.floor(image.height * ratio));
  const height = Math.min(image.height, Math.floor(width / ratio));
  return {
    x: Math.floor((image.width - width) / 2),
    y: Math.floor((image.height - height) / 2),
    width,
    height,
  };
}

/** Moves the rectangle and keeps it inside the image. */
export function moveCrop(crop: CropRect, dx: number, dy: number, image: Size): CropRect {
  return {
    ...crop,
    x: clamp(Math.round(crop.x + dx), 0, image.width - crop.width),
    y: clamp(Math.round(crop.y + dy), 0, image.height - crop.height),
  };
}

/**
 * Resizes from the bottom-right corner with the top-left corner fixed. A square aspect follows the larger change;
 * otherwise the height follows the width only as far as needed to stay within the range.
 */
export function resizeCrop(crop: CropRect, dw: number, dh: number, image: Size, aspect: AspectRange): CropRect {
  const maxWidth = image.width - crop.x;
  const maxHeight = image.height - crop.y;
  const floor = Math.min(minCropSide, maxWidth, maxHeight);
  if (aspect.min === aspect.max) {
    const ratio = aspect.min;
    const delta = Math.abs(dw) >= Math.abs(dh * ratio) ? dw : dh * ratio;
    const width = clamp(Math.round(crop.width + delta), Math.ceil(floor * ratio), Math.min(maxWidth, Math.floor(maxHeight * ratio)));
    return { ...crop, width, height: Math.round(width / ratio) };
  }
  const width = clamp(Math.round(crop.width + dw), floor, maxWidth);
  const lowest = Math.max(floor, Math.ceil(width / aspect.max));
  const highest = Math.min(maxHeight, Math.floor(width / aspect.min));
  const height = clamp(Math.round(crop.height + dh), lowest, Math.max(lowest, highest));
  return { ...crop, width, height: Math.min(height, maxHeight) };
}

/** Arrow keys move by `step` source pixels; with Shift they resize. */
export function keyCrop(crop: CropRect, key: string, shift: boolean, step: number, image: Size, aspect: AspectRange): CropRect | null {
  const offsets: Readonly<Record<string, readonly [number, number]>> = {
    ArrowLeft: [-step, 0],
    ArrowRight: [step, 0],
    ArrowUp: [0, -step],
    ArrowDown: [0, step],
  };
  const offset = offsets[key];
  if (offset === undefined) return null;
  return shift ? resizeCrop(crop, offset[0], offset[1], image, aspect) : moveCrop(crop, offset[0], offset[1], image);
}
