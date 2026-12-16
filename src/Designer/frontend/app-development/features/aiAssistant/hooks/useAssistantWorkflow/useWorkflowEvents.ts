import { useCallback, useEffect } from 'react';
import type {
  ConnectionStatus,
  PermissionRequest,
  WorkflowEvent,
  WorkflowStatus,
} from '@designer/assistant';
import { useAssistantWebSocket } from '../useAssistantWebSocket/useAssistantWebSocket';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import { createWorkflowErrorMessage, WORKFLOW_ERROR_MESSAGE } from '../../utils/messageUtils';
import {
  withPermissionRequest,
  withoutPermissionRequest,
  withStatusMessage,
} from './workflowStatus';
import type { SetWorkflowStatus } from './workflowStatus';
import type { RunTracker } from './RunTracker';
import { useHandleAssistantMessage } from './useHandleAssistantMessage';

const DEFAULT_WORKFLOW_WAIT_MESSAGE = 'Vent litt...';

export type UseWorkflowEventsProps = {
  threads: AssistantThreadState;
  runTracker: RunTracker;
  setWorkflowStatus: SetWorkflowStatus;
};

export const useWorkflowEvents = ({
  threads,
  runTracker,
  setWorkflowStatus,
}: UseWorkflowEventsProps): ConnectionStatus => {
  const { createMessage, refreshMessages } = threads;
  const { connectionStatus, onAgentMessage } = useAssistantWebSocket();
  const handleAssistantMessage = useHandleAssistantMessage({
    refreshMessages,
    runTracker,
    setWorkflowStatus,
  });

  // Fetches the initiating tab's user message when adopting a run this tab didn't start.
  const refreshMessagesForAdoptedRun = useCallback(
    (threadId: string) => {
      if (runTracker.claimAdoptedRunRefresh(threadId)) refreshMessages(threadId);
    },
    [runTracker, refreshMessages],
  );

  const applyStatusMessage = useCallback(
    (threadId: string, statusMessage: string, toolUseId?: string, elapsedMs?: number) => {
      runTracker.anchorTrailClock(threadId, elapsedMs);
      setWorkflowStatus(threadId, (status) => {
        // No active workflow here means another tab started the run — adopt
        // it, unless the status is a straggler from a run that just ended.
        if (!status?.isActive && runTracker.isRecentlyTerminated(threadId)) return status;
        const activeStatus: WorkflowStatus = status?.isActive
          ? status
          : { isActive: true, sessionId: threadId };
        const receivedAtMs = performance.now();
        return withStatusMessage(activeStatus, {
          text: statusMessage,
          toolUseId,
          runStartedAtMs: runTracker.getRunStartedAtMs(threadId) ?? receivedAtMs,
          receivedAtMs,
        });
      });
    },
    [runTracker, setWorkflowStatus],
  );

  const applyPermissionRequest = useCallback(
    (threadId: string, permissionRequest: PermissionRequest) => {
      setWorkflowStatus(threadId, (status) => withPermissionRequest(status, permissionRequest));
    },
    [setWorkflowStatus],
  );

  const clearPermissionRequest = useCallback(
    (threadId: string) => setWorkflowStatus(threadId, withoutPermissionRequest),
    [setWorkflowStatus],
  );

  // Agent events reach every tab, including tabs open on other apps.
  const ownsThread = useCallback(
    (threadId: string) => threads.chatThreads.some((thread) => thread.id === threadId),
    [threads.chatThreads],
  );

  const handleWorkflowEvent = useCallback(
    (event: WorkflowEvent) => {
      const threadId = event.session_id;
      if (!threadId || !ownsThread(threadId)) return;

      if (event.type === 'assistant_message') {
        handleAssistantMessage(event);
        return;
      }

      if (event.type === 'status') {
        const isTerminal =
          event.data?.status === 'completed' ||
          event.data?.status === 'failed' ||
          event.data?.done === true;
        if (isTerminal) {
          runTracker.markTerminated(threadId);
          setWorkflowStatus(threadId, { isActive: false });
        } else {
          refreshMessagesForAdoptedRun(threadId);
          applyStatusMessage(
            threadId,
            event.data?.message || DEFAULT_WORKFLOW_WAIT_MESSAGE,
            event.data?.tool_use_id,
            event.data?.elapsed_ms,
          );
        }
      } else if (event.type === 'workflow_status') {
        refreshMessagesForAdoptedRun(threadId);
        applyStatusMessage(
          threadId,
          event.data.message || DEFAULT_WORKFLOW_WAIT_MESSAGE,
          event.data?.tool_use_id,
          event.data?.elapsed_ms,
        );
      } else if (event.type === 'permission_request') {
        if (event.data.resolved) {
          // Answered in another tab or timed out.
          clearPermissionRequest(threadId);
        } else {
          applyPermissionRequest(threadId, {
            requestId: event.data.request_id,
            message: event.data.message ?? '',
          });
        }
      } else if (event.type === 'error') {
        runTracker.markTerminated(threadId);
        setWorkflowStatus(threadId, { isActive: false });
        if (event.data?.status === 'cancelled') {
          // Drop the message the cancelling tab deleted.
          refreshMessages(threadId);
          return;
        }
        // Rejections carry the actual reason — show it instead of the generic text.
        const content =
          event.data?.status === 'rejected' && event.data.message
            ? event.data.message
            : WORKFLOW_ERROR_MESSAGE;
        createMessage(threadId, createWorkflowErrorMessage(content));
      }
    },
    [
      applyStatusMessage,
      applyPermissionRequest,
      clearPermissionRequest,
      handleAssistantMessage,
      ownsThread,
      createMessage,
      setWorkflowStatus,
      runTracker,
      refreshMessagesForAdoptedRun,
      refreshMessages,
    ],
  );

  useEffect(() => {
    onAgentMessage((event: WorkflowEvent) => {
      handleWorkflowEvent(event);
    });
  }, [onAgentMessage, handleWorkflowEvent]);

  return connectionStatus;
};
