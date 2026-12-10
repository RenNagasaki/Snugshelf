import { useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { IconButton } from '../../ui/IconButton';
import { AudioTrackPicker } from './AudioTrackPicker';
import { useFocusReturn } from './focusReturn';

/** Modal `<dialog>` (background inert, Escape closes). jsdom has no `showModal`, there only `open`. */
function AudioPinDialog({ channelId, itemId, title, onClose }: { readonly channelId: string; readonly itemId: string; readonly title: string; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const dialog = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  useEffect(() => {
    const element = dialog.current;
    if (element === null) return;
    if (typeof element.showModal === 'function') element.showModal();
    else element.setAttribute('open', '');
    return () => {
      if (element.open && typeof element.close === 'function') element.close();
    };
  }, []);
  return (
    <dialog
      ref={dialog}
      className="livetv-audio-dialog"
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault();
        onClose();
      }}
      // The player stage handles keys of its descendants (space, Escape closes the list): this dialog keeps its own.
      onKeyDown={(event) => {
        event.stopPropagation();
      }}
    >
      <div className="card-head">
        <h2 id={titleId}>{t('livetv.audio.dialogTitle', { title })}</h2>
        <IconButton icon="cross" label={t('livetv.audio.close')} tip="below" tipAlign="end" onClick={onClose} />
      </div>
      <AudioTrackPicker channelId={channelId} itemId={itemId} onSaved={onClose} />
    </dialog>
  );
}

/**
 * "Audio track" button of a program in the live player's programs list (editors only); the dialog renders next to
 * the button, so inside the stage while the list is the stage overlay. Focus returns to the button on close.
 */
export function AudioPinAction({ channelId, itemId, title }: { readonly channelId: string; readonly itemId: string; readonly title: string }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const { ref: button, arm: armFocus } = useFocusReturn(open);
  return (
    <>
      <button
        ref={button}
        type="button"
        className="livetv-audio-button"
        aria-label={t('livetv.audio.buttonFor', { title })}
        onClick={() => {
          setOpen(true);
        }}
      >
        {t('livetv.audio.button')}
      </button>
      {open && (
        <AudioPinDialog
          channelId={channelId}
          itemId={itemId}
          title={title}
          onClose={() => {
            armFocus();
            setOpen(false);
          }}
        />
      )}
    </>
  );
}
