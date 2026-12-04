import { useState, type ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { Assistant, type UserMessage } from '@designer/assistant';
import { StudioButton } from '@designer/components';
import {
  useAssistantDocsUrl,
  useAssistantTexts,
  useAssistantThreads,
  useAssistantWorkflow,
} from '../hooks';
import { Preview } from './Preview';
import { FileBrowser } from './FileBrowser';
import { hasUncommittedChanges } from 'app-shared/components/GiteaHeader/VersionControlButtons/utils/repoStatus';
import { ShareChangesDialog } from 'app-shared/components/GiteaHeader/VersionControlButtons/components/ShareChangesDialog';
import { VersionControlButtonsContextProvider } from 'app-shared/components/GiteaHeader/VersionControlButtons/context';
import { GiteaHeaderContextProvider } from 'app-shared/components/GiteaHeader/context/GiteaHeaderContext';
import { usePreviewContext } from 'app-shared/contexts/PreviewContext';
import { useGenerateDataModelsBeforeShare } from 'app-development/features/appBuilder/useGenerateDataModelsBeforeShare';
import classes from '../AiAssistant.module.css';
import { useRepoMetadataQuery, useRepoStatusQuery, useUserQuery } from 'app-shared/hooks/queries';
import { useChatFeedbackMutation } from 'app-shared/hooks/mutations/useChatFeedbackMutation';
import { useClearChatFeedbackMutation } from 'app-shared/hooks/mutations/useClearChatFeedbackMutation';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';

export function AssistantWorkspace(): ReactElement {
  const { org, app } = useStudioEnvironmentParams();
  const { data: currentUser } = useUserQuery();
  const { mutate: sendChatFeedback } = useChatFeedbackMutation(org, app);
  const { mutate: clearChatFeedback } = useClearChatFeedbackMutation(org, app);
  const { data: repoStatus } = useRepoStatusQuery(org, app);
  const { data: currentRepo } = useRepoMetadataQuery(org, app);
  const { doReloadPreview } = usePreviewContext();
  const generateDataModels = useGenerateDataModelsBeforeShare(org, app);
  const { t } = useTranslation();
  const texts = useAssistantTexts();
  const assistantDocsUrl = useAssistantDocsUrl(org, app);
  const threads = useAssistantThreads();
  const [heldMessage, setHeldMessage] = useState<UserMessage | null>(null);
  const [heldMessageContent, setHeldMessageContent] = useState<string | null>(null);

  const {
    connectionStatus,
    workflowStatusByThread,
    onSubmitMessage,
    cancelCurrentWorkflow,
    respondToPermission,
    cancelledMessageContent,
    clearCancelledMessageContent,
  } = useAssistantWorkflow(threads);

  // The assistant writes its changes on top of the user's changes that are not shared. Undoing the assistant's changes
  // then also undoes the user's own, so a user who can share them is asked to share them first.
  const submitMessage = async (message: UserMessage): Promise<void> => {
    const canShare =
      currentRepo?.permissions?.push && repoStatus && hasUncommittedChanges(repoStatus);
    if (message.allowAppChanges && canShare) {
      setHeldMessage(message);
      return;
    }
    await onSubmitMessage(message);
  };

  const sendHeldMessage = () => {
    setHeldMessage(null);
    void onSubmitMessage(heldMessage);
  };

  // The composer cleared the text when the user sent it, so it gets the text back.
  const returnHeldMessage = () => {
    setHeldMessage(null);
    setHeldMessageContent(heldMessage.content);
  };

  const consumeReturnedContent = () => {
    setHeldMessageContent(null);
    clearCancelledMessageContent();
  };

  return (
    <div className={classes.container}>
      <GiteaHeaderContextProvider owner={org} repoName={app}>
        <VersionControlButtonsContextProvider
          currentRepo={currentRepo}
          repoStatus={repoStatus}
          onPullSuccess={doReloadPreview}
          onBeforeShare={generateDataModels}
        >
          <ShareChangesDialog
            open={!!heldMessage}
            onClose={returnHeldMessage}
            onShared={sendHeldMessage}
            heading={t('ai_assistant.uncommitted_changes_heading')}
            description={t('ai_assistant.uncommitted_changes_description')}
          >
            <StudioButton variant='secondary' onClick={sendHeldMessage}>
              {t('ai_assistant.uncommitted_changes_continue')}
            </StudioButton>
          </ShareChangesDialog>
        </VersionControlButtonsContextProvider>
      </GiteaHeaderContextProvider>
      <Assistant
        texts={texts}
        assistantDocsUrl={assistantDocsUrl}
        enableCompactInterface={false}
        chatThreads={threads.chatThreads}
        messages={threads.chatMessages}
        activeThreadId={threads.selectedThreadId}
        onSubmitMessage={submitMessage}
        onCancelWorkflow={cancelCurrentWorkflow}
        cancelledMessageContent={heldMessageContent ?? cancelledMessageContent}
        onCancelledMessageConsumed={consumeReturnedContent}
        onSelectThread={threads.selectThread}
        onCreateThread={() => threads.selectThread(null)}
        onDeleteThread={threads.deleteThread}
        onMessageFeedback={sendChatFeedback}
        onClearMessageFeedback={clearChatFeedback}
        onPermissionResponse={respondToPermission}
        connectionStatus={connectionStatus}
        workflowStatusByThread={workflowStatusByThread}
        previewContent={<Preview />}
        fileBrowserContent={<FileBrowser />}
        currentUser={currentUser}
      />
    </div>
  );
}
