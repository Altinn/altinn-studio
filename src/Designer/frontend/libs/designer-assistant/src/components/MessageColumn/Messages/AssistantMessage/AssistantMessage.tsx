import type { ReactElement } from 'react';
import type { AssistantMessage } from '../../../../types/ChatThread';
import type { AssistantTexts } from '../../../../types/AssistantTexts';
import type { UserFeedback } from '../../../../types/UserFeedback';
import { filterCriticalFileNames } from '../../../../utils/messageUtils';
import { formatAssistantMessageContent } from '../../../../utils/formatAssistantMessageContent';
import { MessageFeedback } from './MessageFeedback';
import { MessageRow } from '../MessageRow';
import { SourceList } from './SourceList';
import { CriticalFileAlert } from './CriticalFileAlert';
import { SecurityNoticeAlert } from './SecurityNoticeAlert';
import classes from './AssistantMessage.module.css';

export type AssistantMessageProps = {
  message: AssistantMessage;
  texts: AssistantTexts;
  onMessageFeedback?: (feedback: UserFeedback) => void;
  onClearMessageFeedback?: (traceId: string) => void;
};

export function AssistantMessage({
  message,
  texts,
  onMessageFeedback,
  onClearMessageFeedback,
}: AssistantMessageProps): ReactElement {
  const { traceId } = message;
  const sources = message.sources ?? [];
  const criticalFiles = filterCriticalFileNames(message.filesChanged ?? []);
  const showFeedback = traceId && onMessageFeedback;

  return (
    <MessageRow label={texts.heading} variant='assistant'>
      <div className={classes.assistantBody}>
        <div
          className={classes.assistantContent}
          dangerouslySetInnerHTML={{ __html: formatAssistantMessageContent(message.content) }}
        />
      </div>
      {sources.length > 0 && <SourceList sources={sources} label={texts.sourcesLabel} />}
      {criticalFiles.length > 0 && (
        <CriticalFileAlert criticalFiles={criticalFiles} texts={texts.criticalFileAlert} />
      )}
      {message.attachmentInstructionFlagged && (
        <SecurityNoticeAlert texts={texts.securityNoticeAlert} />
      )}
      {showFeedback && (
        <MessageFeedback
          texts={texts.feedback}
          currentVote={message.feedbackThumbsUp}
          onSubmit={(payload) => onMessageFeedback({ traceId, payload })}
          onClear={onClearMessageFeedback && ((): void => onClearMessageFeedback(traceId))}
        />
      )}
    </MessageRow>
  );
}
