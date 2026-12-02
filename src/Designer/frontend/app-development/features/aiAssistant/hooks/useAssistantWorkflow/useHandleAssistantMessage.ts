import { useCallback, useRef } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import type { AssistantMessageEvent } from '@designer/assistant';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { isAppSpecificQuery } from 'app-shared/utils/tanstackQueryUtils';
import type { SetWorkflowStatus } from './workflowStatus';
import type { RunTracker } from './RunTracker';

const MAX_HANDLED_ASSISTANT_EVENTS = 200;

export type UseHandleAssistantMessageProps = {
  refreshMessages: (threadId: string) => void;
  runTracker: RunTracker;
  setWorkflowStatus: SetWorkflowStatus;
};

/** Gets the saved answer, stops the run and refreshes the app after the changes of the assistant. */
export const useHandleAssistantMessage = ({
  refreshMessages,
  runTracker,
  setWorkflowStatus,
}: UseHandleAssistantMessageProps): ((event: AssistantMessageEvent) => void) => {
  const { org, app } = useStudioEnvironmentParams();
  const queryClient = useQueryClient();
  const handledAssistantEventsRef = useRef<Set<string>>(new Set());

  // Designer has written the changes into the working copy before it forwards the answer. The editors
  // and the count of changes to share read the files again.
  const refreshAppQueries = useCallback(
    () =>
      queryClient.invalidateQueries({ predicate: (query) => isAppSpecificQuery(query, org, app) }),
    [queryClient, org, app],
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
      // Each replica that forwards the answer has applied it, so each copy can refresh.
      if (assistantMessage.filesChanged?.length) refreshAppQueries();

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

      runTracker.markTerminated(threadId);
      setWorkflowStatus(threadId, { isActive: false });
    },
    [refreshMessages, refreshAppQueries, runTracker, setWorkflowStatus],
  );
};
