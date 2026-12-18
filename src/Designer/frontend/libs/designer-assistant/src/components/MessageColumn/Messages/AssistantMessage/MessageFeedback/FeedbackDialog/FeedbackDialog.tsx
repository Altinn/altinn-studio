import type { ReactElement } from 'react';
import { useState } from 'react';
import {
  StudioButton,
  StudioDialog,
  StudioFormGroup,
  StudioHeading,
  StudioTextarea,
} from '@designer/components';
import { PaperplaneFillIcon, XMarkIcon } from '@designer/icons';
import type { MessageFeedbackTexts } from '../../../../../../types/AssistantTexts';
import classes from './FeedbackDialog.module.css';

export type FeedbackDialogProps = {
  texts: MessageFeedbackTexts;
  vote: boolean | null;
  onSend: (comment: string | undefined) => void;
  onClose: () => void;
};

export function FeedbackDialog({
  texts,
  vote,
  onSend,
  onClose,
}: FeedbackDialogProps): ReactElement {
  const [commentText, setCommentText] = useState<string>('');
  const commentPlaceholder = vote === true ? texts.thumbsUp : texts.thumbsDown;

  const handleClose = (): void => {
    setCommentText('');
    onClose();
  };

  const handleSend = (): void => {
    onSend(commentText.trim() || undefined);
    handleClose();
  };

  return (
    <StudioDialog open={vote !== null} closedby='any' onClose={handleClose}>
      <StudioDialog.Block>
        <StudioHeading level={2}>{texts.heading}</StudioHeading>
      </StudioDialog.Block>
      <StudioDialog.Block className={classes.dialogContent}>
        <StudioFormGroup legend={texts.detailsLabel} tagText={texts.detailsOptionalTag}>
          <StudioTextarea
            value={commentText}
            onChange={(event) => setCommentText(event.target.value)}
            placeholder={commentPlaceholder}
          />
        </StudioFormGroup>
        <div className={classes.dialogActions}>
          <StudioButton variant='primary' onClick={handleSend} icon={<PaperplaneFillIcon />}>
            {texts.submit}
          </StudioButton>
          <StudioButton variant='secondary' onClick={handleClose} icon={<XMarkIcon />}>
            {texts.cancel}
          </StudioButton>
        </div>
      </StudioDialog.Block>
    </StudioDialog>
  );
}
