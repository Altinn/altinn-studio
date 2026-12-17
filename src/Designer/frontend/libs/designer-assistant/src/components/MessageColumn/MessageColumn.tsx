import type { ReactElement } from 'react';
import cn from 'classnames';
import { Messages } from './Messages/Messages';
import { PlaceholderMessage } from './PlaceholderMessage';
import type { UserFeedback } from '../../types/UserFeedback';
import { UserInput } from './UserInput/UserInput';
import { useScrollToBottom } from './useScrollToBottom';
import { useInputHeightProperty } from './useInputHeightProperty';
import classes from './MessageColumn.module.css';
import type { Message } from '../../types/ChatThread';
import type { AssistantTexts } from '../../types/AssistantTexts';
import type { User } from '../../types/User';
import type { WorkflowStatus } from '../../types/WorkflowStatus';

export type MessageColumnProps = {
  texts: AssistantTexts;
  assistantDocsUrl: string;
  threadId?: string;
  messages: Message[];
  onSubmitMessage: (message: Message) => void;
  onCancelWorkflow?: () => void;
  cancelledMessageContent?: string | null;
  onCancelledMessageConsumed?: () => void;
  onMessageFeedback?: (feedback: UserFeedback) => void;
  onClearMessageFeedback?: (traceId: string) => void;
  onPermissionResponse?: (requestId: string, granted: boolean) => void;
  workflowStatus?: WorkflowStatus;
  canSubmit?: boolean;
  connectionLost?: boolean;
  enableCompactInterface: boolean;
  currentUser?: User;
};

export function MessageColumn({
  texts,
  assistantDocsUrl,
  threadId,
  messages,
  onSubmitMessage,
  onCancelWorkflow,
  cancelledMessageContent,
  onCancelledMessageConsumed,
  onMessageFeedback,
  onClearMessageFeedback,
  onPermissionResponse,
  workflowStatus,
  canSubmit,
  connectionLost,
  enableCompactInterface,
  currentUser,
}: MessageColumnProps): ReactElement {
  const workflowIsActive = workflowStatus?.isActive === true;
  const hasMessages = messages.length > 0;
  const { scrollRef, onScroll } = useScrollToBottom(threadId, messages, workflowStatus);
  const inputRef = useInputHeightProperty(scrollRef);

  return (
    <div ref={scrollRef} className={classes.messageColumn} onScroll={onScroll}>
      <div className={cn(classes.messagesWrapper, { [classes.hasMessages]: hasMessages })}>
        {hasMessages ? (
          <Messages
            messages={messages}
            texts={texts}
            workflowStatus={workflowStatus}
            currentUser={currentUser}
            onMessageFeedback={onMessageFeedback}
            onClearMessageFeedback={onClearMessageFeedback}
            onPermissionResponse={onPermissionResponse}
          />
        ) : (
          <PlaceholderMessage texts={texts.emptyThread} />
        )}
      </div>
      <UserInput
        ref={inputRef}
        texts={texts}
        assistantDocsUrl={assistantDocsUrl}
        onSubmitMessage={onSubmitMessage}
        onCancelWorkflow={onCancelWorkflow}
        cancelledMessageContent={cancelledMessageContent}
        onCancelledMessageConsumed={onCancelledMessageConsumed}
        workflowIsActive={workflowIsActive}
        canSubmit={canSubmit}
        connectionLost={connectionLost}
        enableCompactInterface={enableCompactInterface}
      />
    </div>
  );
}
