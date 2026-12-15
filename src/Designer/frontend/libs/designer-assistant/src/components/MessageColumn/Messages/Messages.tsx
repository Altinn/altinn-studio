import type { ReactElement } from 'react';
import { useEffect, useRef } from 'react';
import type { User } from '../../../types/User';
import { MessageAuthor } from '../../../types/MessageAuthor';
import classes from './Messages.module.css';
import type { Message } from '../../../types/ChatThread';
import type { AssistantTexts } from '../../../types/AssistantTexts';
import type { WorkflowStatus, TrailStep } from '../../../types/WorkflowStatus';
import type { UserFeedback } from '../../../types/UserFeedback';
import { UserMessage } from './UserMessage';
import { AssistantMessage } from './AssistantMessage';
import { AssistantLoadingBubble } from './AssistantLoadingBubble';
import { PermissionPrompt } from './PermissionPrompt';

export type MessagesProps = {
  messages: Message[];
  texts: AssistantTexts;
  workflowStatus?: WorkflowStatus;
  currentUser?: User;
  onMessageFeedback?: (feedback: UserFeedback) => void;
  onClearMessageFeedback?: (traceId: string) => void;
  onPermissionResponse?: (requestId: string, granted: boolean) => void;
};

export function Messages({
  messages,
  texts,
  workflowStatus,
  currentUser,
  onMessageFeedback,
  onClearMessageFeedback,
  onPermissionResponse,
}: MessagesProps): ReactElement {
  const showLoadingBubble = workflowStatus?.isActive === true;
  const trailSteps = resolveTrailSteps(workflowStatus);
  const permissionRequest = workflowStatus?.isActive ? workflowStatus.permissionRequest : undefined;
  const containerRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const container = containerRef.current;
    container?.scrollTo?.({ top: container.scrollHeight, behavior: 'smooth' });
  }, [messages, showLoadingBubble, permissionRequest]);

  return (
    <div ref={containerRef} className={classes.messagesContainer}>
      {messages.map((message, index) => (
        <article key={index} aria-label={texts.messagePosition(index + 1, messages.length)}>
          {message.role === MessageAuthor.User ? (
            <UserMessage message={message} currentUser={currentUser} />
          ) : (
            <AssistantMessage
              message={message}
              texts={texts}
              onMessageFeedback={onMessageFeedback}
              onClearMessageFeedback={onClearMessageFeedback}
            />
          )}
        </article>
      ))}
      {showLoadingBubble && (
        <AssistantLoadingBubble steps={trailSteps} assistantName={texts.heading} />
      )}
      {permissionRequest && onPermissionResponse && (
        <PermissionPrompt
          message={permissionRequest.message}
          texts={texts.permissionPrompt}
          onRespond={(granted) => onPermissionResponse(permissionRequest.requestId, granted)}
        />
      )}
    </div>
  );
}

/**
 * Callers that only set `message` (no `steps[]`) still get a single step
 * rendered so the trail bubble doesn't appear empty — keeps the component
 * robust against partial state.
 */
function resolveTrailSteps(workflowStatus: WorkflowStatus | undefined): TrailStep[] {
  if (!workflowStatus) return [];
  if (workflowStatus.steps && workflowStatus.steps.length > 0) {
    return workflowStatus.steps;
  }
  if (workflowStatus.message) {
    return [{ id: 'legacy', message: workflowStatus.message, offsetMs: 0 }];
  }
  return [];
}
