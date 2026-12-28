import type { ReactElement } from 'react';
import { useState } from 'react';
import { StudioButton } from '@designer/components';
import { ThumbDownIcon, ThumbUpIcon, ThumbDownFillIcon, ThumbUpFillIcon } from '@designer/icons';
import type { MessageFeedbackTexts } from '../../../../../types/AssistantTexts';
import type { FeedbackPayload } from '../../../../../types/UserFeedback';
import { FeedbackDialog } from './FeedbackDialog';
import classes from './MessageFeedback.module.css';

export type MessageFeedbackProps = {
  texts: MessageFeedbackTexts;
  currentVote?: boolean;
  onSubmit: (payload: FeedbackPayload) => void;
  onClear?: () => void;
};

export function MessageFeedback({
  texts,
  currentVote,
  onSubmit,
  onClear,
}: MessageFeedbackProps): ReactElement {
  const [selectedVote, setSelectedVote] = useState<boolean | null>(null);

  const handleVoteClick = (vote: boolean): void => {
    if (currentVote === vote && onClear) {
      onClear();
      return;
    }
    setSelectedVote(vote);
  };

  const handleSendFeedback = (comment: string | undefined): void => {
    if (selectedVote === null) return;
    onSubmit({ thumbsUp: selectedVote, comment });
  };

  return (
    <>
      <div className={classes.feedbackBar}>
        <StudioButton
          variant='tertiary'
          data-size='sm'
          aria-label={texts.thumbsUp}
          aria-pressed={currentVote === true}
          title={currentVote === true ? texts.clear : texts.thumbsUp}
          className={currentVote === true ? classes.selectedVote : undefined}
          onClick={() => handleVoteClick(true)}
          icon={currentVote === true ? <ThumbUpFillIcon /> : <ThumbUpIcon />}
        />
        <StudioButton
          variant='tertiary'
          data-size='sm'
          aria-label={texts.thumbsDown}
          aria-pressed={currentVote === false}
          title={currentVote === false ? texts.clear : texts.thumbsDown}
          className={currentVote === false ? classes.selectedVote : undefined}
          onClick={() => handleVoteClick(false)}
          icon={currentVote === false ? <ThumbDownFillIcon /> : <ThumbDownIcon />}
        />
      </div>
      <FeedbackDialog
        texts={texts}
        vote={selectedVote}
        onSend={handleSendFeedback}
        onClose={() => setSelectedVote(null)}
      />
    </>
  );
}
