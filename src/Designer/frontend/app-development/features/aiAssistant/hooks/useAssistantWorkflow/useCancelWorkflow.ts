import { useCallback, useState } from 'react';
import type { Message, WorkflowStatus } from '@designer/assistant';
import { MessageAuthor } from '@designer/assistant';
import { useCancelAssistantWorkflowMutation } from 'app-shared/hooks/mutations/useCancelAssistantWorkflowMutation';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import type { SetWorkflowStatus, WorkflowStatusByThread } from './workflowStatus';
import type { RunTracker } from './RunTracker';

export type UseCancelWorkflowProps = {
  threads: AssistantThreadState;
  runTracker: RunTracker;
  workflowStatusByThread: WorkflowStatusByThread;
  setWorkflowStatus: SetWorkflowStatus;
};

export type UseCancelWorkflowResult = {
  cancelCurrentWorkflow: () => Promise<void>;
  cancelledMessageContent: string | null;
  returnCancelledMessage: (content: string) => void;
  clearCancelledMessageContent: () => void;
};

/** Stops the current run, removes the last message of the user and puts its text back in the input field. */
export const useCancelWorkflow = ({
  threads,
  runTracker,
  workflowStatusByThread,
  setWorkflowStatus,
}: UseCancelWorkflowProps): UseCancelWorkflowResult => {
  const { selectedThreadId, chatMessages, deleteMessage, createMessage } = threads;
  const [cancelledMessageContent, setCancelledMessageContent] = useState<string | null>(null);
  const { mutateAsync: cancelWorkflow } = useCancelAssistantWorkflowMutation();

  const markThreadStillRunning = useCallback(
    (threadId: string, previousStatus: WorkflowStatus | undefined) => {
      runTracker.markStillRunning(threadId);
      setWorkflowStatus(threadId, { ...previousStatus, isActive: true });
    },
    [runTracker, setWorkflowStatus],
  );

  const restoreCancelledMessage = useCallback(
    async (threadId: string, message: Message): Promise<void> => {
      try {
        await createMessage(threadId, message);
        setCancelledMessageContent(null);
      } catch (error) {
        console.error('Failed to restore the message after a failed cancel:', error);
      }
    },
    [createMessage],
  );

  const cancelCurrentWorkflow = useCallback(async (): Promise<void> => {
    const threadId = selectedThreadId;
    if (!selectedThreadId) return;

    const statusBeforeCancel = workflowStatusByThread[threadId];
    // The assistant service cannot cancel a run that has not started yet, and the start request
    // answers when the run has started.
    const pendingStart = runTracker.getPendingStart(threadId);
    runTracker.markTerminated(threadId);
    setWorkflowStatus(threadId, { isActive: false });

    const latestPersistedMessage = chatMessages.at(-1);
    const noAssistantResponseReceived = latestPersistedMessage?.role === MessageAuthor.User;
    let deletedMessage: Message | undefined;
    if (noAssistantResponseReceived) {
      try {
        // Delete before the cancel round-trip — the refetch it triggers in
        // every tab must not resurrect this message.
        await deleteMessage(threadId, latestPersistedMessage.id);
        deletedMessage = latestPersistedMessage;
        setCancelledMessageContent(latestPersistedMessage.content);
      } catch (error) {
        console.error('Failed to delete the cancelled message:', error);
      }
    }

    if (pendingStart) {
      const started = await pendingStart.then(
        () => true,
        () => false,
      );
      if (!started) return;
    }

    try {
      await cancelWorkflow(threadId);
    } catch (error) {
      // The run is still going, so stop showing it as stopped.
      markThreadStillRunning(threadId, statusBeforeCancel);
      // The run continues, so the answer needs its prompt above it.
      if (deletedMessage) await restoreCancelledMessage(threadId, deletedMessage);
      console.error('Cancel workflow request failed:', error);
    }
  }, [
    cancelWorkflow,
    selectedThreadId,
    deleteMessage,
    chatMessages,
    setWorkflowStatus,
    markThreadStillRunning,
    restoreCancelledMessage,
    workflowStatusByThread,
    runTracker,
  ]);

  // Puts the text of a message that the user did not send back in the input field.
  const returnCancelledMessage = useCallback((content: string) => {
    setCancelledMessageContent(content);
  }, []);

  const clearCancelledMessageContent = useCallback(() => {
    setCancelledMessageContent(null);
  }, []);

  return {
    cancelCurrentWorkflow,
    cancelledMessageContent,
    returnCancelledMessage,
    clearCancelledMessageContent,
  };
};
