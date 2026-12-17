import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import type { KeyboardEvent, ReactElement, Ref } from 'react';
import {
  StudioButton,
  StudioLink,
  StudioParagraph,
  StudioSwitch,
  StudioTextarea,
  StudioValidationMessage,
} from '@designer/components';
import { ExternalLinkIcon, PaperclipIcon, PaperplaneFillIcon, XMarkIcon } from '@designer/icons';
import type { UserMessage } from '../../../types/ChatThread';
import classes from './UserInput.module.css';
import { createUserMessage } from '../../../utils/messageUtils';
import type { AssistantTexts } from '../../../types/AssistantTexts';
import { allowedAttachmentFileExtensions } from './attachmentUtils';
import { useAttachments } from './useAttachments';
import { AttachmentList } from './AttachmentList';

export type UserInputProps = {
  ref?: Ref<HTMLDivElement>;
  texts: AssistantTexts;
  assistantDocsUrl: string;
  onSubmitMessage: (message: UserMessage) => void;
  onCancelWorkflow?: () => void;
  cancelledMessageContent?: string | null;
  onCancelledMessageConsumed?: () => void;
  workflowIsActive?: boolean;
  canSubmit?: boolean;
  connectionLost?: boolean;
  enableCompactInterface: boolean;
};

export function UserInput({
  ref,
  texts,
  assistantDocsUrl,
  onSubmitMessage,
  onCancelWorkflow,
  cancelledMessageContent,
  onCancelledMessageConsumed,
  workflowIsActive = false,
  canSubmit = true,
  connectionLost = false,
  enableCompactInterface,
}: UserInputProps): ReactElement {
  const [messageContent, setMessageContent] = useState<string>('');
  const [allowAppChanges, setAllowAppChanges] = useState<boolean>(false);
  const {
    attachments,
    attachmentsTooLarge,
    fileInputRef,
    handleAttachmentChange,
    handleRemoveAttachment,
    resetAttachments,
  } = useAttachments();
  const textareaRef = useRef<HTMLTextAreaElement | null>(null);

  useLayoutEffect(() => fitHeightToContent(textareaRef.current), [messageContent]);

  useEffect(() => {
    if (cancelledMessageContent) {
      setMessageContent(cancelledMessageContent);
      onCancelledMessageConsumed?.();
    }
  }, [cancelledMessageContent, onCancelledMessageConsumed]);

  const hasTextContent = messageContent.trim().length > 0;

  const resetInputs = useCallback((): void => {
    setMessageContent('');
    resetAttachments();
  }, [resetAttachments]);

  const handleSubmit = (): void => {
    if (!hasTextContent || !canSubmit) return;
    const message: UserMessage = createUserMessage(messageContent, allowAppChanges, attachments);
    onSubmitMessage(message);
    resetInputs();
  };

  const handleKeyDown = (e: KeyboardEvent<HTMLTextAreaElement>): void => {
    if (e.key === 'Enter' && !e.shiftKey) {
      e.preventDefault();
      handleSubmit();
    }
  };

  return (
    <div ref={ref} className={classes.inputContainer}>
      <div className={classes.inputContent}>
        <StudioTextarea
          ref={textareaRef}
          className={classes.textareaContainer}
          value={messageContent}
          onChange={(e) => setMessageContent(e.target.value)}
          onKeyDown={handleKeyDown}
          placeholder={texts.textarea.placeholder}
        />
        <div className={classes.actionsRow}>
          <div className={classes.actionsRowLeft}>
            {!enableCompactInterface && (
              <>
                <input
                  accept={allowedAttachmentFileExtensions}
                  multiple
                  onChange={handleAttachmentChange}
                  ref={fileInputRef}
                  type='file'
                  className={classes.hiddenFileInput}
                  aria-label={texts.addAttachment}
                />
                <StudioButton
                  variant='secondary'
                  title={texts.addAttachment}
                  aria-label={texts.addAttachment}
                  onClick={() => fileInputRef.current?.click()}
                >
                  <PaperclipIcon />
                </StudioButton>
              </>
            )}
            {!enableCompactInterface && (
              <StudioSwitch
                checked={allowAppChanges}
                disabled={false}
                onChange={(e) => setAllowAppChanges(e.target.checked)}
                label={texts.allowAppChangesSwitch}
              />
            )}
          </div>
          {workflowIsActive && onCancelWorkflow ? (
            <StudioButton onClick={onCancelWorkflow} variant='secondary'>
              {texts.cancel} <XMarkIcon />
            </StudioButton>
          ) : (
            <StudioButton onClick={handleSubmit} disabled={!hasTextContent || !canSubmit}>
              {texts.send} <PaperplaneFillIcon />
            </StudioButton>
          )}
        </div>
        {connectionLost && (
          <StudioValidationMessage>{texts.connectionLost}</StudioValidationMessage>
        )}
        {attachmentsTooLarge && (
          <StudioValidationMessage>{texts.attachmentsTooLarge}</StudioValidationMessage>
        )}
        {attachments.length > 0 && (
          <AttachmentList attachments={attachments} onRemove={handleRemoveAttachment} />
        )}
        <StudioParagraph data-size='xs' className={classes.privacyNotice}>
          {texts.privacyNotice}{' '}
          <StudioLink
            href={assistantDocsUrl}
            target='_blank'
            rel='noopener noreferrer'
            className={classes.privacyNoticeLink}
          >
            <span>{texts.privacyNoticeLink}</span>
            <ExternalLinkIcon />
          </StudioLink>
        </StudioParagraph>
      </div>
    </div>
  );
}

function fitHeightToContent(textarea: HTMLTextAreaElement | null): void {
  if (!textarea) return;
  textarea.style.height = 'auto';
  const borderHeight = textarea.offsetHeight - textarea.clientHeight;
  textarea.style.height = `${textarea.scrollHeight + borderHeight}px`;
}
