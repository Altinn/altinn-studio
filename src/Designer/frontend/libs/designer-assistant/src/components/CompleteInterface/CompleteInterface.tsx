import type { ReactElement } from 'react';
import { useCallback, useState } from 'react';
import { StudioResizableLayout } from '@designer/components';
import { ToolColumn } from '../ToolColumn/ToolColumn';
import classes from './CompleteInterface.module.css';
import { HeadingBar } from '../HeadingBar/HeadingBar';
import { ThreadColumn } from '../ThreadColumn/ThreadColumn';
import { ThreadColumnCollapsed } from '../ThreadColumnCollapsed/ThreadColumnCollapsed';
import { MessageColumn } from '../MessageColumn/MessageColumn';
import { ToolColumnMode } from '../../types/ToolColumnMode';
import type { AssistantProps } from '../../Assistant/Assistant';

export type CompleteInterfaceProps = Omit<AssistantProps, 'enableCompactInterface'>;

/**
 * Full page version of the chat interface with thread history, preview and code viewer.
 */
export function CompleteInterface({
  texts,
  aboutAssistantUrl,
  chatThreads = [],
  messages = [],
  onSubmitMessage,
  onCancelWorkflow,
  cancelledMessageContent,
  onCancelledMessageConsumed,
  activeThreadId,
  connectionStatus,
  workflowStatusByThread,
  onSelectThread,
  onDeleteThread,
  onCreateThread,
  onMessageFeedback,
  onClearMessageFeedback,
  onPermissionResponse,
  previewContent,
  fileBrowserContent,
  currentUser,
}: CompleteInterfaceProps): ReactElement {
  const [isThreadColumnCollapsed, setIsThreadColumnCollapsed] = useState(false);
  const [toolColumnMode, setToolColumnMode] = useState<ToolColumnMode>(ToolColumnMode.Preview);

  const currentThreadWorkflowStatus = activeThreadId
    ? workflowStatusByThread?.[activeThreadId]
    : undefined;

  const canSubmit = connectionStatus === 'connected';

  const handleToggleCollapse = (): void => setIsThreadColumnCollapsed(!isThreadColumnCollapsed);

  const handleCreateThread = useCallback(() => {
    if (onCreateThread) {
      onCreateThread();
      setIsThreadColumnCollapsed(false);
    }
  }, [onCreateThread]);

  return (
    <div className={classes.container}>
      <HeadingBar
        texts={texts}
        selectedToolColumnMode={toolColumnMode}
        onModeChange={setToolColumnMode}
      />

      <StudioResizableLayout.Container orientation='horizontal' localStorageContext='ai-chat'>
        <StudioResizableLayout.Element
          minimumSize={200}
          maximumSize={350}
          collapsed={isThreadColumnCollapsed}
          collapsedSize={64}
        >
          {isThreadColumnCollapsed ? (
            <ThreadColumnCollapsed
              texts={texts}
              onToggleCollapse={handleToggleCollapse}
              onCreateThread={handleCreateThread}
            />
          ) : (
            <ThreadColumn
              texts={texts}
              aboutAssistantUrl={aboutAssistantUrl}
              chatThreads={chatThreads}
              selectedThreadId={activeThreadId || undefined}
              onSelectThread={onSelectThread}
              onDeleteThread={onDeleteThread}
              onCreateThread={handleCreateThread}
              onToggleCollapse={handleToggleCollapse}
            />
          )}
        </StudioResizableLayout.Element>
        <StudioResizableLayout.Element minimumSize={400}>
          <MessageColumn
            texts={texts}
            messages={messages}
            onSubmitMessage={onSubmitMessage}
            onCancelWorkflow={onCancelWorkflow}
            cancelledMessageContent={cancelledMessageContent}
            onCancelledMessageConsumed={onCancelledMessageConsumed}
            onMessageFeedback={onMessageFeedback}
            onClearMessageFeedback={onClearMessageFeedback}
            onPermissionResponse={onPermissionResponse}
            threadId={activeThreadId}
            workflowStatus={currentThreadWorkflowStatus}
            canSubmit={canSubmit}
            connectionLost={connectionStatus === 'disconnected' || connectionStatus === 'error'}
            enableCompactInterface={false}
            currentUser={currentUser}
          />
        </StudioResizableLayout.Element>
        <StudioResizableLayout.Element minimumSize={200}>
          <ToolColumn
            mode={toolColumnMode}
            previewContent={previewContent}
            fileBrowserContent={fileBrowserContent}
          />
        </StudioResizableLayout.Element>
      </StudioResizableLayout.Container>
    </div>
  );
}
