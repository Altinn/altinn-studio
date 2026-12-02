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
import { UncommittedChangesDialog } from './UncommittedChangesDialog';
import { hasUncommittedChanges } from 'app-shared/components/GiteaHeader/VersionControlButtons/utils/repoStatus';
import classes from '../AiAssistant.module.css';
import { useRepoStatusQuery, useUserQuery } from 'app-shared/hooks/queries';
import { useChatFeedbackMutation } from 'app-shared/hooks/mutations/useChatFeedbackMutation';
import { useClearChatFeedbackMutation } from 'app-shared/hooks/mutations/useClearChatFeedbackMutation';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';

export function AssistantWorkspace(): ReactElement {
  const { org, app } = useStudioEnvironmentParams();
  const { data: currentUser } = useUserQuery();
  const { mutate: sendChatFeedback } = useChatFeedbackMutation(org, app);
  const { mutate: clearChatFeedback } = useClearChatFeedbackMutation(org, app);
  const { data: repoStatus } = useRepoStatusQuery(org, app);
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

  // The assistant writes its changes on top of the user's changes that are not shared, so the user chooses first.
  const submitMessage = async (message: UserMessage): Promise<void> => {
    if (message.allowAppChanges && repoStatus && hasUncommittedChanges(repoStatus)) {
      setHeldMessage(message);
      return;
    }
    await onSubmitMessage(message);
  };

  const sendHeldMessage = (message: UserMessage) => {
    setHeldMessage(null);
    void onSubmitMessage(message);
  };

  // The composer cleared the text when the user sent it, so it gets the text back.
  const returnHeldMessage = (message: UserMessage) => {
    setHeldMessage(null);
    setHeldMessageContent(message.content);
  };

  const consumeReturnedContent = () => {
    setHeldMessageContent(null);
    clearCancelledMessageContent();
  };

  return (
    <div className={classes.container}>
      <UncommittedChangesDialog
        message={heldMessage}
        onSend={sendHeldMessage}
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
