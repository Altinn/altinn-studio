import type { UserAttachment } from '../../../types/ChatThread';

export const allowedAttachmentFileExtensions = '.pdf,.md,.txt,.png,.jpg,.jpeg,.gif,.webp';
const maxAttachmentBytes = 20 * 1024 * 1024;
// The message and its attachments go in one request, and the load balancer accepts up to 50 MB.
// The last 5 MB are for the text and the form encoding.
const maxTotalAttachmentBytes = 45 * 1024 * 1024;

export function fitSizeLimits(attachments: UserAttachment[], newFiles: File[]): boolean {
  const attachedBytes = attachments.reduce((sum, attachment) => sum + (attachment.size ?? 0), 0);
  const newBytes = newFiles.reduce((sum, file) => sum + file.size, 0);
  return (
    newFiles.every((file) => file.size <= maxAttachmentBytes) &&
    attachedBytes + newBytes <= maxTotalAttachmentBytes
  );
}

export function fileToAttachment(file: File): Promise<UserAttachment> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = (): void => {
      resolve({
        name: file.name,
        mimeType: file.type || 'application/octet-stream',
        size: file.size,
        dataBase64: typeof reader.result === 'string' ? reader.result : '',
      });
    };
    reader.onerror = (): void => reject(reader.error ?? new Error('Failed to read file'));
    reader.readAsDataURL(file);
  });
}
