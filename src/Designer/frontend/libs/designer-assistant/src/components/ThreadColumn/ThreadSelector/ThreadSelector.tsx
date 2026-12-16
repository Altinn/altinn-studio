import type { ReactElement } from 'react';
import type { ChatThread } from '../../../types/ChatThread';
import type { ThreadSelectorTexts } from '../../../types/AssistantTexts';
import { useThreadFocus } from './useThreadFocus';
import { ThreadItem } from './ThreadItem';
import classes from './ThreadSelector.module.css';

export type ThreadSelectorProps = {
  texts: ThreadSelectorTexts;
  chatThreads: ChatThread[];
  selectedThreadId?: string;
  headingId: string;
  onSelectThread: (threadId: string) => void;
  onDeleteThread?: (threadId: string) => void;
  onLastThreadDeleted?: () => void;
};

export function ThreadSelector({
  texts,
  chatThreads,
  selectedThreadId,
  headingId,
  onSelectThread,
  onDeleteThread,
  onLastThreadDeleted,
}: ThreadSelectorProps): ReactElement {
  const getButtonProps = useThreadFocus({
    chatThreads,
    selectedThreadId,
    canDelete: onDeleteThread !== undefined,
    onLastThreadDeleted,
  });

  return (
    <nav aria-labelledby={headingId}>
      <ul className={classes.list}>
        {chatThreads.map((thread) => (
          <ThreadItem
            key={thread.id}
            thread={thread}
            texts={texts}
            isSelected={thread.id === selectedThreadId}
            getButtonProps={(part) => getButtonProps({ threadId: thread.id, part })}
            onSelect={() => onSelectThread(thread.id)}
            onDelete={onDeleteThread && ((): void => onDeleteThread(thread.id))}
          />
        ))}
      </ul>
    </nav>
  );
}
