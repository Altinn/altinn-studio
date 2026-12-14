import { useCallback, useState } from 'react';
import type { ConnectionStatus, UserMessage, WorkflowStatus } from '@designer/assistant';
import { useRespondToAssistantPermissionMutation } from 'app-shared/hooks/mutations/useRespondToAssistantPermissionMutation';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import { useCanShareUncommittedChanges } from '../useCanShareUncommittedChanges/useCanShareUncommittedChanges';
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
  isActionHeld: boolean;
  sendHeldAction: () => void;
  cancelHeldAction: () => void;
  cancelledMessageContent: string | null;
  clearCancelledMessageContent: () => void;
}

type HeldAction =
  | { kind: 'message'; message: UserMessage }
  | { kind: 'permissionGrant'; requestId: string };

/** Keeps the run status of all threads and gives it to the hooks that start, stop and follow a run. */
export const useAssistantWorkflow = (threads: AssistantThreadState): UseAssistantWorkflowResult => {
  const [workflowStatusByThread, setWorkflowStatusByThread] = useState<WorkflowStatusByThread>({});
  const { mutateAsync: sendPermissionResponse } = useRespondToAssistantPermissionMutation();
  const [runTracker] = useState(() => new RunTracker());
  const [heldAction, setHeldAction] = useState<HeldAction | null>(null);
  const canShareUncommittedChanges = useCanShareUncommittedChanges();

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

  const sendPermissionResponseForRequest = useCallback(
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

  const respondToPermission = useCallback(
    async (requestId: string, granted: boolean): Promise<void> => {
      if (granted && canShareUncommittedChanges) {
        setHeldAction({ kind: 'permissionGrant', requestId });
        return;
      }
      await sendPermissionResponseForRequest(requestId, granted);
    },
    [canShareUncommittedChanges, sendPermissionResponseForRequest],
  );

  const onSubmitMessage = useCallback(
    async (message: UserMessage): Promise<void> => {
      if (message.allowAppChanges && canShareUncommittedChanges) {
        setHeldAction({ kind: 'message', message });
        return;
      }
      await sendMessage(message);
    },
    [canShareUncommittedChanges, sendMessage],
  );

  const sendHeldAction = useCallback(() => {
    if (!heldAction) return;
    setHeldAction(null);
    if (heldAction.kind === 'message') {
      void sendMessage(heldAction.message);
    } else {
      void sendPermissionResponseForRequest(heldAction.requestId, true);
    }
  }, [heldAction, sendMessage, sendPermissionResponseForRequest]);

  const cancelHeldAction = useCallback(() => {
    if (!heldAction) return;
    setHeldAction(null);
    if (heldAction.kind === 'message') {
      returnCancelledMessage(heldAction.message.content);
    }
  }, [heldAction, returnCancelledMessage]);

  return {
    connectionStatus,
    workflowStatusByThread,
    onSubmitMessage,
    cancelCurrentWorkflow,
    respondToPermission,
    isActionHeld: heldAction !== null,
    sendHeldAction,
    cancelHeldAction,
    cancelledMessageContent,
    clearCancelledMessageContent,
  };
};
