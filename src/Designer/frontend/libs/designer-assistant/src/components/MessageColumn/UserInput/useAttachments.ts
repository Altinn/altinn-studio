import { useCallback, useRef, useState } from 'react';
import type { ChangeEvent, RefObject } from 'react';
import type { UserAttachment } from '../../../types/ChatThread';
import { fileToAttachment, fitSizeLimits } from './attachmentUtils';

export type UseAttachmentsResult = {
  attachments: UserAttachment[];
  attachmentsTooLarge: boolean;
  fileInputRef: RefObject<HTMLInputElement | null>;
  handleAttachmentChange: (event: ChangeEvent<HTMLInputElement>) => Promise<void>;
  handleRemoveAttachment: (indexToRemove: number) => void;
  resetAttachments: () => void;
};

export function useAttachments(): UseAttachmentsResult {
  const [attachments, setAttachments] = useState<UserAttachment[]>([]);
  const [attachmentsTooLarge, setAttachmentsTooLarge] = useState<boolean>(false);
  const fileInputRef = useRef<HTMLInputElement | null>(null);

  const clearFileInput = useCallback((): void => {
    if (fileInputRef.current) {
      fileInputRef.current.value = '';
    }
  }, []);

  const resetAttachments = useCallback((): void => {
    setAttachments([]);
    setAttachmentsTooLarge(false);
    clearFileInput();
  }, [clearFileInput]);

  const handleAttachmentChange = useCallback(
    async (event: ChangeEvent<HTMLInputElement>) => {
      const files = event.target.files;
      if (!files || files.length === 0) return;
      const newFiles = Array.from(files);
      const tooLarge = !fitSizeLimits(attachments, newFiles);
      setAttachmentsTooLarge(tooLarge);
      if (tooLarge) {
        event.target.value = '';
        return;
      }
      try {
        const newAttachments = await Promise.all(newFiles.map((file) => fileToAttachment(file)));
        setAttachments((prev) => [...prev, ...newAttachments]);
      } catch (error) {
        console.error('Failed to read attachment', error);
      } finally {
        clearFileInput();
      }
    },
    [attachments, clearFileInput],
  );

  const handleRemoveAttachment = useCallback((indexToRemove: number) => {
    setAttachments((prev) => prev.filter((_, index) => index !== indexToRemove));
    setAttachmentsTooLarge(false);
  }, []);

  return {
    attachments,
    attachmentsTooLarge,
    fileInputRef,
    handleAttachmentChange,
    handleRemoveAttachment,
    resetAttachments,
  };
}
