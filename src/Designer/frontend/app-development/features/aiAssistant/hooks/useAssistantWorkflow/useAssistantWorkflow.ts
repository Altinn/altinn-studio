import { useCallback, useState } from 'react';
import type { ConnectionStatus, UserMessage, WorkflowStatus } from '@designer/assistant';
import { useRespondToAssistantPermissionMutation } from 'app-shared/hooks/mutations/useRespondToAssistantPermissionMutation';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import { useHasChangesToShare } from '../useHasChangesToShare/useHasChangesToShare';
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
  isMessageHeld: boolean;
  sendHeldMessage: () => void;
  returnHeldMessage: () => void;
  cancelledMessageContent: string | null;
  clearCancelledMessageContent: () => void;
}

/** Keeps the run status of all threads and gives it to the hooks that start, stop and follow a run. */
export const useAssistantWorkflow = (threads: AssistantThreadState): UseAssistantWorkflowResult => {
  const [workflowStatusByThread, setWorkflowStatusByThread] = useState<WorkflowStatusByThread>({});
  const { mutateAsync: sendPermissionResponse } = useRespondToAssistantPermissionMutation();
  const [runTracker] = useState(() => new RunTracker());
  const [heldMessage, setHeldMessage] = useState<UserMessage | null>(null);
  const hasChangesToShare = useHasChangesToShare();

  const setWorkflowStatus = useCallback<SetWorkflowStatus>((threadId, status) => {
    setWorkflowStatusByThread((prev) => updateThreadStatus(prev, threadId, status));
  }, []);

  const connectionStatus = useWorkflowEvents({ threads, runTracker, setWorkflowStatus });
  const { onSubmitMessage: sendMessage } = useStartWorkflow({
    threads,
    runTracker,
    setWorkflowStatus,
  });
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

  const onSubmitMessage = useCallback(
    async (message: UserMessage): Promise<void> => {
      if (message.allowAppChanges && hasChangesToShare) {
        setHeldMessage(message);
        return;
      }
      await sendMessage(message);
    },
    [hasChangesToShare, sendMessage],
  );

  const sendHeldMessage = useCallback(() => {
    setHeldMessage(null);
    void sendMessage(heldMessage);
  }, [heldMessage, sendMessage]);

  const returnHeldMessage = useCallback(() => {
    setHeldMessage(null);
    returnCancelledMessage(heldMessage.content);
  }, [heldMessage, returnCancelledMessage]);

  return {
    connectionStatus,
    workflowStatusByThread,
    onSubmitMessage,
    cancelCurrentWorkflow,
    respondToPermission,
    isMessageHeld: heldMessage !== null,
    sendHeldMessage,
    returnHeldMessage,
    cancelledMessageContent,
    clearCancelledMessageContent,
  };
};
