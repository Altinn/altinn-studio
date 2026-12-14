import type { ReactElement } from 'react';
import { Assistant } from '@designer/assistant';
import {
  useAssistantDocsUrl,
  useAssistantTexts,
  useAssistantThreads,
  useAssistantWorkflow,
} from '../hooks';
import { Preview } from './Preview';
import { FileBrowser } from './FileBrowser';
import { UnsharedChangesDialog } from './UnsharedChangesDialog';
import classes from '../AiAssistant.module.css';
import { useUserQuery } from 'app-shared/hooks/queries';
import { useChatFeedbackMutation } from 'app-shared/hooks/mutations/useChatFeedbackMutation';
import { useClearChatFeedbackMutation } from 'app-shared/hooks/mutations/useClearChatFeedbackMutation';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';

export function AssistantWorkspace(): ReactElement {
  const { org, app } = useStudioEnvironmentParams();
  const { data: currentUser } = useUserQuery();
  const { mutate: sendChatFeedback } = useChatFeedbackMutation(org, app);
  const { mutate: clearChatFeedback } = useClearChatFeedbackMutation(org, app);
  const texts = useAssistantTexts();
  const assistantDocsUrl = useAssistantDocsUrl(org, app);
  const threads = useAssistantThreads();

  const {
    connectionStatus,
    workflowStatusByThread,
    onSubmitMessage,
    cancelCurrentWorkflow,
    respondToPermission,
    isMessageHeld,
    sendHeldMessage,
    returnHeldMessage,
    cancelledMessageContent,
    clearCancelledMessageContent,
  } = useAssistantWorkflow(threads);

  return (
    <div className={classes.container}>
      <UnsharedChangesDialog
        open={isMessageHeld}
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
        onSubmitMessage={onSubmitMessage}
        onCancelWorkflow={cancelCurrentWorkflow}
        cancelledMessageContent={cancelledMessageContent}
        onCancelledMessageConsumed={clearCancelledMessageContent}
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
