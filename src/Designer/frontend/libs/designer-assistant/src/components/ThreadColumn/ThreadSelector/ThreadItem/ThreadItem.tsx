import type { ReactElement } from 'react';
import cn from 'classnames';
import { StudioDeleteButton } from '@designer/components';
import type { ChatThread } from '../../../../types/ChatThread';
import type { ThreadSelectorTexts } from '../../../../types/AssistantTexts';
import type { ThreadPart } from '../utils';
import type { ThreadButtonProps } from '../useThreadFocus';
import classes from './ThreadItem.module.css';

export type ThreadItemProps = {
  thread: ChatThread;
  texts: ThreadSelectorTexts;
  isSelected: boolean;
  getButtonProps: (part: ThreadPart) => ThreadButtonProps;
  onSelect: () => void;
  onDelete?: () => void;
};

export function ThreadItem({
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
