import { useState, type ReactElement } from 'react';
import { Assistant, type UserMessage } from '@designer/assistant';
import {
  useAssistantDocsUrl,
  useAssistantTexts,
  useAssistantThreads,
  useAssistantWorkflow,
} from '../hooks';
import { Preview } from './Preview';
import { FileBrowser } from './FileBrowser';
import { UnsharedChangesDialog } from './UnsharedChangesDialog';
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

// A message waits while the user answers the question ('ask'), shares in the share dialog ('share') and Studio reads the
// repo status after the share dialog closes ('check').
type HeldMessage = { message: UserMessage; step: 'ask' | 'share' | 'check' };

export function AssistantWorkspace(): ReactElement {
  const { org, app } = useStudioEnvironmentParams();
  const { data: currentUser } = useUserQuery();
  const { mutate: sendChatFeedback } = useChatFeedbackMutation(org, app);
  const { mutate: clearChatFeedback } = useClearChatFeedbackMutation(org, app);
  const { data: repoStatus, refetch: refetchRepoStatus } = useRepoStatusQuery(org, app);
  const { data: currentRepo } = useRepoMetadataQuery(org, app);
  const { doReloadPreview } = usePreviewContext();
  const generateDataModels = useGenerateDataModelsBeforeShare(org, app);
  const texts = useAssistantTexts();
  const assistantDocsUrl = useAssistantDocsUrl(org, app);
  const threads = useAssistantThreads();
  const [heldMessage, setHeldMessage] = useState<HeldMessage | null>(null);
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
      setHeldMessage({ message, step: 'ask' });
      return;
    }
    await onSubmitMessage(message);
  };

  const sendHeldMessage = () => {
    setHeldMessage(null);
    void onSubmitMessage(heldMessage.message);
  };

  // The composer cleared the text when the user sent it, so it gets the text back.
  const returnHeldMessage = () => {
    setHeldMessage(null);
    setHeldMessageContent(heldMessage.message.content);
  };

  // The share dialog closes after a share, a failed share and a cancel. The message goes only if the user's changes are
  // now committed.
  const finishSharing = async () => {
    if (heldMessage?.step !== 'share') return;
    setHeldMessage({ ...heldMessage, step: 'check' });
    const { data } = await refetchRepoStatus();
    if (data && !hasUncommittedChanges(data)) sendHeldMessage();
    else returnHeldMessage();
  };

  const consumeReturnedContent = () => {
    setHeldMessageContent(null);
    clearCancelledMessageContent();
  };

  return (
    <div className={classes.container}>
      <UnsharedChangesDialog
        open={heldMessage?.step === 'ask'}
        onShareFirst={() => setHeldMessage({ ...heldMessage, step: 'share' })}
        onContinue={sendHeldMessage}
        onClose={returnHeldMessage}
      />
      <GiteaHeaderContextProvider owner={org} repoName={app}>
        <VersionControlButtonsContextProvider
          currentRepo={currentRepo}
          repoStatus={repoStatus}
          onPullSuccess={doReloadPreview}
          onBeforeShare={generateDataModels}
        >
          <ShareChangesDialog open={heldMessage?.step === 'share'} onClose={finishSharing} />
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
