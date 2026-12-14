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
  const texts = useAssistantTexts();
  const assistantDocsUrl = useAssistantDocsUrl(org, app);
  const threads = useAssistantThreads();
  // The message waits while the user answers the dialog.
  const [heldMessage, setHeldMessage] = useState<UserMessage | null>(null);
  const [returnedMessageContent, setReturnedMessageContent] = useState<string | null>(null);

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
  // then also undoes the user's own, so a user who can share them gets a warning first.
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

  // The composer cleared the text when the user sent it, so it gets the text back. The user can then share the changes
  // with the button in the page header and send the message again.
  const returnHeldMessage = () => {
    setHeldMessage(null);
    setReturnedMessageContent(heldMessage.content);
  };

  const consumeReturnedContent = () => {
    setReturnedMessageContent(null);
    clearCancelledMessageContent();
  };

  return (
    <div className={classes.container}>
      <UnsharedChangesDialog
        open={heldMessage !== null}
        onContinue={sendHeldMessage}
        onClose={returnHeldMessage}
      />
      <Assistant
        texts={texts}
        assistantDocsUrl={assistantDocsUrl}
        enableCompactInterface={false}
        chatThreads={threads.chatThreads}
        messages={threads.chatMessages}
        activeThreadId={threads.selectedThreadId}
        onSubmitMessage={submitMessage}
        onCancelWorkflow={cancelCurrentWorkflow}
        cancelledMessageContent={returnedMessageContent ?? cancelledMessageContent}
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
