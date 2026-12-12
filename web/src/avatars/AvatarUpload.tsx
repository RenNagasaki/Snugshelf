import type { UseMutationResult } from '@tanstack/react-query';
import { useId, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ErrorText } from '../ui/forms';
import { IconFileInput } from '../ui/IconButton';
import { acceptedTypes, maxUploadBytes, type Upload } from './api';
import { avatarProblem, CropDialog } from './CropDialog';
import type { AspectRange } from './crop';

export interface AvatarUploadTexts {
  readonly choose: string;
  readonly cropTitle: string;
  readonly remove: string;
  readonly removeQuestion: string;
  readonly hint: string;
}

/**
 * Picture of a user or the server logo: preview, file choice (refused above 10 MiB before sending), crop dialog,
 * upload, delete in two steps. Shared by the account page and the appearance page.
 */
export function AvatarUpload({
  preview,
  hasImage,
  aspect,
  texts,
  upload,
  remove,
}: {
  readonly preview: ReactNode;
  readonly hasImage: boolean;
  readonly aspect: AspectRange;
  readonly texts: AvatarUploadTexts;
  readonly upload: UseMutationResult<unknown, Error, Upload>;
  readonly remove: UseMutationResult<unknown, Error, void>;
}) {
  const { t } = useTranslation();
  const input = useRef<HTMLInputElement>(null);
  const hintId = useId();
  const [file, setFile] = useState<File | null>(null);
  const [refused, setRefused] = useState<unknown>(null);
  const close = () => {
    setFile(null);
    upload.reset();
    input.current?.focus();
  };
  return (
    <div className="avatar-upload">
      <div className="avatar-upload-preview">{preview}</div>
      <div className="avatar-upload-controls">
        <p id={hintId} className="hint">
          {texts.hint}
        </p>
        <div className="actions">
          <IconFileInput
            ref={input}
            icon="upload"
            label={texts.choose}
            accept={acceptedTypes}
            aria-describedby={hintId}
            onChange={(event) => {
              const chosen = event.target.files?.[0] ?? null;
              event.target.value = '';
              if (chosen === null) return;
              if (chosen.size > maxUploadBytes) {
                setRefused(avatarProblem('avatar.too_large'));
                return;
              }
              setRefused(null);
              remove.reset();
              setFile(chosen);
            }}
          />
          {hasImage && (
            <ConfirmButton
              icon="trash"
              text={texts.remove}
              question={texts.removeQuestion}
              confirmLabel={t('avatars.removeConfirm')}
              busy={remove.isPending}
              onConfirm={() => {
                remove.mutate();
              }}
            />
          )}
        </div>
        <ErrorText error={refused ?? remove.error} />
      </div>
      {file !== null && (
        <CropDialog
          file={file}
          aspect={aspect}
          title={texts.cropTitle}
          busy={upload.isPending}
          error={upload.error}
          onCancel={close}
          onConfirm={(crop) => {
            upload.mutate(
              { file, crop },
              {
                onSuccess: () => {
                  setFile(null);
                  upload.reset();
                },
              },
            );
          }}
        />
      )}
    </div>
  );
}
