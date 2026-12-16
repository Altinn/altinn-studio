import { useCallback, useRef } from 'react';
import type { AssistantMessageData, AssistantMessageEvent } from '@designer/assistant';
import { createCompletedStatus } from './workflowStatus';
import type { SetWorkflowStatus } from './workflowStatus';
import type { RunTracker } from './RunTracker';
import { useSwitchToPushedBranch } from './useSwitchToPushedBranch';

const MAX_HANDLED_ASSISTANT_EVENTS = 200;

export type UseHandleAssistantMessageProps = {
  refreshMessages: (threadId: string) => void;
  runTracker: RunTracker;
  setWorkflowStatus: SetWorkflowStatus;
};

export const useHandleAssistantMessage = ({
  refreshMessages,
  runTracker,
  setWorkflowStatus,
}: UseHandleAssistantMessageProps): ((event: AssistantMessageEvent) => void) => {
  const switchToPushedBranch = useSwitchToPushedBranch();
  const handledAssistantEventsRef = useRef<Set<string>>(new Set());

  const markWorkflowCompleted = useCallback(
    (threadId: string, assistantMessage: AssistantMessageData) => {
      runTracker.markTerminated(threadId);
      setWorkflowStatus(threadId, createCompletedStatus(threadId, assistantMessage));
    },
    [runTracker, setWorkflowStatus],
  );

  return useCallback(
    (event: AssistantMessageEvent) => {
      const threadId = event.session_id;
      if (!threadId) return;

      const assistantMessage = event.data;
      // Designer saves the answer before it forwards the event. The first copy can come from a
      // replica that could not save the answer, so each copy gets the messages again.
      // If you save a copy here, the thread shows the answer two times.
      refreshMessages(threadId);

      // eventId is stamped on every answer; traceId only exists when Langfuse is on.
      const dedupeId = assistantMessage.eventId ?? assistantMessage.traceId;
      const dedupeKey = dedupeId ? `${threadId}:${dedupeId}` : null;
      if (dedupeKey) {
        const handledEvents = handledAssistantEventsRef.current;
        if (handledEvents.has(dedupeKey)) return;
        handledEvents.add(dedupeKey);
        if (handledEvents.size > MAX_HANDLED_ASSISTANT_EVENTS) {
          handledEvents.delete(handledEvents.values().next().value);
        }
      }

      markWorkflowCompleted(threadId, assistantMessage);

      if (assistantMessage.pushedBranch) {
        switchToPushedBranch(assistantMessage.pushedBranch);
      }
    },
    [switchToPushedBranch, markWorkflowCompleted, refreshMessages],
  );
};
