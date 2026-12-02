import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import type { UserAttachment, UserMessage } from '@designer/assistant';
import { ServerCodes } from 'app-shared/enums/ServerCodes';
import { isHttpError } from 'app-shared/utils/networking';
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
  const { t } = useTranslation();
  const { selectedThreadId, selectThread, createThread, createMessage } = threads;
  const { mutateAsync: startWorkflow } = useStartAssistantWorkflowMutation();

  const startAgentWorkflow = useCallback(
    async (
      threadId: string,
      goal: string,
      allowAppChanges: boolean,
      attachments?: UserAttachment[],
    ): Promise<void> => {
      runTracker.markStarted(threadId);
      setWorkflowStatus(threadId, createStartedStatus());
      const start = startWorkflow({
        threadId,
        payload: createWorkflowFormData({
          goal,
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
    [runTracker, startWorkflow, setWorkflowStatus],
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
        createMessage(
          threadId,
          createWorkflowErrorMessage(
            isAppTooLarge(error) ? t('ai_assistant.app_too_large') : WORKFLOW_ERROR_MESSAGE,
          ),
        );
      }
    },
    [createMessage, startAgentWorkflow, t],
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

// Designer sends the files of the app to the assistant, and refuses when they are too large.
function isAppTooLarge(error: unknown): boolean {
  return isHttpError(error) && error.response?.status === ServerCodes.TooLargeContent;
}
