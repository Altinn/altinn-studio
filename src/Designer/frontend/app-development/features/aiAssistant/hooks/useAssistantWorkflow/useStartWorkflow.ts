import { useCallback } from 'react';
import type { UserAttachment, UserMessage } from '@designer/assistant';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useCurrentBranchQuery } from 'app-shared/hooks/queries/useCurrentBranchQuery';
import { useStartAssistantWorkflowMutation } from 'app-shared/hooks/mutations/useStartAssistantWorkflowMutation';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import { createWorkflowFormData } from '../../utils/workflowFormData';
import { createWorkflowErrorMessage, WORKFLOW_ERROR_MESSAGE } from '../../utils/messageUtils';
import { createStartedStatus } from './workflowStatus';
import type { SetWorkflowStatus } from './workflowStatus';
import type { RunTracker } from './RunTracker';

export type UseStartWorkflowProps = {
  threads: AssistantThreadState;
  runTracker: RunTracker;
  setWorkflowStatus: SetWorkflowStatus;
};

export type UseStartWorkflowResult = {
  onSubmitMessage: (message: UserMessage) => Promise<void>;
};

/** Makes a thread if necessary, saves the message of the user and starts a run of the assistant. */
export const useStartWorkflow = ({
  threads,
  runTracker,
  setWorkflowStatus,
}: UseStartWorkflowProps): UseStartWorkflowResult => {
  const { selectedThreadId, selectThread, createThread, createMessage } = threads;
  const { org, app } = useStudioEnvironmentParams();
  const { data: currentBranchInfo } = useCurrentBranchQuery(org, app);
  const { mutateAsync: startWorkflow } = useStartAssistantWorkflowMutation();
  const currentBranch = currentBranchInfo?.branchName;

  const startAgentWorkflow = useCallback(
    async (
      threadId: string,
      goal: string,
      allowAppChanges: boolean,
      attachments?: UserAttachment[],
    ): Promise<void> => {
      if (!currentBranch)
        throw new Error('Current branch is unknown — branch query has not loaded');
      runTracker.markStarted(threadId);
      setWorkflowStatus(threadId, createStartedStatus());
      const start = startWorkflow({
        threadId,
        payload: createWorkflowFormData({
          goal,
          branch: currentBranch,
          allowAppChanges,
          attachments,
        }),
      });
      runTracker.setPendingStart(threadId, start);
      try {
        await start;
      } catch (error) {
        runTracker.markStartFailed(threadId);
        setWorkflowStatus(threadId, { isActive: false });
        throw error;
      } finally {
        runTracker.clearPendingStart(threadId, start);
      }
    },
    [currentBranch, runTracker, startWorkflow, setWorkflowStatus],
  );

  const runWorkflowForSession = useCallback(
    async (threadId: string, userMessage: UserMessage): Promise<void> => {
      try {
        await createMessage(threadId, userMessage);
        await startAgentWorkflow(
          threadId,
          userMessage.content,
          userMessage.allowAppChanges,
          userMessage.attachments,
        );
      } catch (error) {
        console.error('Workflow request failed:', error);
        createMessage(threadId, createWorkflowErrorMessage(WORKFLOW_ERROR_MESSAGE));
      }
    },
    [createMessage, startAgentWorkflow],
  );

  const onSubmitMessage = useCallback(
    async (message: UserMessage): Promise<void> => {
      if (!message.content) return;

      let threadId = selectedThreadId;
      if (!threadId) {
        try {
          threadId = await createThread(createThreadTitle(message.content));
          selectThread(threadId);
        } catch (error) {
          console.error('Failed to create thread:', error);
          return;
        }
      }

      await runWorkflowForSession(threadId, message);
    },
    [selectedThreadId, createThread, runWorkflowForSession, selectThread],
  );

  return { onSubmitMessage };
};

function createThreadTitle(messageContent: string): string {
  const titleMaxLength = 50;
  const truncatedMessageContent = messageContent.slice(0, titleMaxLength);
  const punctuation = messageContent.length > titleMaxLength ? '...' : '';
  return truncatedMessageContent + punctuation;
}
