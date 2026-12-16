import type { ReactElement } from 'react';
import cn from 'classnames';
import { StudioDeleteButton } from '@designer/components';
import type { ChatThread } from '../../../types/ChatThread';
import type { ThreadSelectorTexts } from '../../../types/AssistantTexts';
import type { ThreadPart } from './utils';
import { useThreadFocus } from './useThreadFocus';
import type { ThreadButtonProps } from './useThreadFocus';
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

type ThreadItemProps = {
  thread: ChatThread;
  texts: ThreadSelectorTexts;
  isSelected: boolean;
  getButtonProps: (part: ThreadPart) => ThreadButtonProps;
  onSelect: () => void;
  onDelete?: () => void;
};

function ThreadItem({
  thread,
  texts,
  isSelected,
  getButtonProps,
  onSelect,
  onDelete,
}: ThreadItemProps): ReactElement {
  const deleteLabel = `${texts.deleteThread} ${thread.title}`;

  return (
    <li className={cn(classes.item, { [classes.selected]: isSelected })}>
      <button
        type='button'
        {...getButtonProps('thread')}
        className={classes.threadButton}
        aria-current={isSelected ? 'true' : undefined}
        title={thread.title}
        onClick={onSelect}
      >
        <span className={classes.title}>{thread.title}</span>
      </button>
      {onDelete && (
        <StudioDeleteButton
          {...getButtonProps('delete')}
          variant='tertiary'
          data-size='sm'
          className={classes.deleteButton}
          aria-label={deleteLabel}
          title={deleteLabel}
          confirmMessage={texts.deleteThreadConfirm}
          onDelete={onDelete}
        />
      )}
    </li>
  );
}
