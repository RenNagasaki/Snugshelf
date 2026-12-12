import { useEffect, useId, useLayoutEffect, useRef, useState, type PointerEvent as ReactPointerEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/problem';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { initialCrop, keyCrop, moveCrop, resizeCrop, type AspectRange, type CropRect, type Size } from './crop';
import { StillImage } from './StillImage';

interface Drag {
  readonly mode: 'move' | 'resize';
  readonly startX: number;
  readonly startY: number;
  readonly start: CropRect;
  readonly scale: number;
}

/** A client-side refusal in the server's words (`errors.avatar.*`). */
export const avatarProblem = (code: string) => new ApiError({ status: 0, code });

/**
 * Modal crop dialog (D155): the first frame of the chosen file, a frame to drag (move) and a corner to drag
 * (resize) within `aspect`; arrow keys move it, Shift with arrows resizes. Position via CSS variables, not inline styles (CSP).
 */
export function CropDialog({
  file,
  aspect,
  title,
  busy,
  error,
  onCancel,
  onConfirm,
}: {
  readonly file: Blob;
  readonly aspect: AspectRange;
  readonly title: string;
  readonly busy: boolean;
  readonly error: unknown;
  readonly onCancel: () => void;
  readonly onConfirm: (crop: CropRect) => void;
}) {
  const { t } = useTranslation();
  const dialog = useRef<HTMLDialogElement>(null);
  const stage = useRef<HTMLDivElement>(null);
  const titleId = useId();
  const hintId = useId();
  const [size, setSize] = useState<Size | null>(null);
  const [crop, setCrop] = useState<CropRect | null>(null);
  const [unreadable, setUnreadable] = useState(false);
  const drag = useRef<Drag | null>(null);

  useEffect(() => {
    const element = dialog.current;
    if (element === null) return;
    if (typeof element.showModal === 'function') element.showModal();
    else element.setAttribute('open', '');
    return () => {
      if (element.open && typeof element.close === 'function') element.close();
    };
  }, []);

  useLayoutEffect(() => {
    const element = stage.current;
    if (element === null || size === null || crop === null) return;
    element.style.setProperty('--crop-x', `${String((crop.x / size.width) * 100)}%`);
    element.style.setProperty('--crop-y', `${String((crop.y / size.height) * 100)}%`);
    element.style.setProperty('--crop-w', `${String((crop.width / size.width) * 100)}%`);
    element.style.setProperty('--crop-h', `${String((crop.height / size.height) * 100)}%`);
  }, [crop, size]);

  const scale = () =>
    size === null || stage.current === null || stage.current.clientWidth === 0 ? 1 : size.width / stage.current.clientWidth;
  const begin = (mode: Drag['mode'], event: ReactPointerEvent<HTMLElement>) => {
    if (crop === null) return;
    event.preventDefault();
    event.stopPropagation();
    event.currentTarget.setPointerCapture(event.pointerId);
    drag.current = {
      mode,
      startX: event.clientX,
      startY: event.clientY,
      start: crop,
      scale: scale(),
    };
  };
  const follow = (event: ReactPointerEvent<HTMLElement>) => {
    const current = drag.current;
    if (current === null || size === null) return;
    const dx = (event.clientX - current.startX) * current.scale;
    const dy = (event.clientY - current.startY) * current.scale;
    setCrop(current.mode === 'move' ? moveCrop(current.start, dx, dy, size) : resizeCrop(current.start, dx, dy, size, aspect));
  };
  const end = () => {
    drag.current = null;
  };
  const step = size === null ? 1 : Math.max(1, Math.round(Math.max(size.width, size.height) / 100));

  return (
    <dialog
      ref={dialog}
      className="crop-dialog"
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault();
        onCancel();
      }}
    >
      <div className="card-head">
        <h2 id={titleId}>{title}</h2>
        <IconButton
          icon="cross"
          label={t('avatars.crop.close')}
          tip="below"
          tipAlign="end"
          onClick={onCancel}
          />

          </div>

          <p
          id={hintId}
          className="hint">

          {t('avatars.crop.hint')}

          </p>

          {unreadable ? (
        <ErrorText error={avatarProblem('avatar.unreadable')} />
      ) : (
        <div ref={stage} className="crop-stage" data-ready={crop !== null}>
          <StillImage
            src={file}
            className="crop-image"
            onLoad={(natural) => {
              setSize(natural);
              setCrop(initialCrop(natural, aspect));
            }}
            onError={() => {
              setUnreadable(true);
            }}
          />
          {crop !== null && (
            <div
              className="crop-frame"
              role="slider"
              tabIndex={0}
              aria-label={t('avatars.crop.frame')}
              aria-describedby={hintId}
              aria-valuetext={t('avatars.crop.value', { ...crop })}
              aria-valuemin={0}
              aria-valuemax={size === null ? 0 : size.width - crop.width}
              aria-valuenow={crop.x}
              data-crop={`${String(crop.x)},${String(crop.y)},${String(crop.width)},${String(crop.height)}`}
              onPointerDown={(event) => {
                begin('move', event);
              }}
              onPointerMove={follow}
              onPointerUp={end}
              onPointerCancel={end}
              onKeyDown={(event) => {
                if (size === null) return;
                const next = keyCrop(crop, event.key, event.shiftKey, step, size, aspect);
                if (next === null) return;
                event.preventDefault();
                setCrop(next);
              }}
            >
              <span
                className="crop-handle"
                aria-hidden="true"
                onPointerDown={(event) => {
                  begin('resize', event);
                }}
                onPointerMove={follow}
                onPointerUp={end}
                onPointerCancel={end}
              />
            </div>
          )}
        </div>
      )}

          <ErrorText
          error={error}
          />

          <div
          className="actions">

          <IconButton
          icon="save"
          label={t('avatars.crop.save')}
          disabled={crop === null || busy}
          onClick={() => {
            if (crop !== null) onConfirm(crop);
          }}
        />
      </div>
    </dialog>
  );
}
