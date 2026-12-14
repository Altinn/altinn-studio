import { useCallback, useState } from 'react';
import type { ConnectionStatus, UserMessage, WorkflowStatus } from '@designer/assistant';
import { useRespondToAssistantPermissionMutation } from 'app-shared/hooks/mutations/useRespondToAssistantPermissionMutation';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import {
  findThreadIdByPermissionRequestId,
  updateThreadStatus,
  withoutPermissionRequest,
} from './workflowStatus';
import type { SetWorkflowStatus, WorkflowStatusByThread } from './workflowStatus';
import { RunTracker } from './RunTracker';
import { useWorkflowEvents } from './useWorkflowEvents';
import { useStartWorkflow } from './useStartWorkflow';
import { useCancelWorkflow } from './useCancelWorkflow';

export interface UseAssistantWorkflowResult {
  connectionStatus: ConnectionStatus;
  workflowStatusByThread: Record<string, WorkflowStatus>;
  onSubmitMessage: (message: UserMessage) => Promise<void>;
  cancelCurrentWorkflow: () => Promise<void>;
  respondToPermission: (requestId: string, granted: boolean) => Promise<void>;
  cancelledMessageContent: string | null;
  returnCancelledMessage: (content: string) => void;
  clearCancelledMessageContent: () => void;
}

/** Keeps the run status of all threads and gives it to the hooks that start, stop and follow a run. */
export const useAssistantWorkflow = (threads: AssistantThreadState): UseAssistantWorkflowResult => {
  const [workflowStatusByThread, setWorkflowStatusByThread] = useState<WorkflowStatusByThread>({});
  const { mutateAsync: sendPermissionResponse } = useRespondToAssistantPermissionMutation();
  const [runTracker] = useState(() => new RunTracker());

  const setWorkflowStatus = useCallback<SetWorkflowStatus>((threadId, status) => {
    setWorkflowStatusByThread((prev) => updateThreadStatus(prev, threadId, status));
  }, []);

  const connectionStatus = useWorkflowEvents({ threads, runTracker, setWorkflowStatus });
  const { onSubmitMessage } = useStartWorkflow({ threads, runTracker, setWorkflowStatus });
  const {
    cancelCurrentWorkflow,
    cancelledMessageContent,
    returnCancelledMessage,
    clearCancelledMessageContent,
  } = useCancelWorkflow({ threads, runTracker, workflowStatusByThread, setWorkflowStatus });

  const respondToPermission = useCallback(
    async (requestId: string, granted: boolean): Promise<void> => {
      const threadId = findThreadIdByPermissionRequestId(workflowStatusByThread, requestId);
      if (!threadId) return;
      try {
        await sendPermissionResponse({ threadId, payload: { requestId, granted } });
        setWorkflowStatus(threadId, withoutPermissionRequest);
      } catch (error) {
        console.error('Permission response failed:', error);
      }
    },
    [workflowStatusByThread, setWorkflowStatus, sendPermissionResponse],
  );

  return {
    connectionStatus,
    workflowStatusByThread,
    onSubmitMessage,
    cancelCurrentWorkflow,
    respondToPermission,
    cancelledMessageContent,
    returnCancelledMessage,
    clearCancelledMessageContent,
  };
};
