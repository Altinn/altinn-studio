import { useCallback, useId, useRef } from 'react';
import type { ReactElement } from 'react';
import { StudioButton, StudioHeading, StudioLink } from '@designer/components';
import classes from './ThreadColumn.module.css';
import { ExternalLinkIcon, PlusIcon, SidebarLeftIcon } from '@designer/icons';
import { ThreadSelector } from './ThreadSelector';
import type { ChatThread } from '../../types/ChatThread';
import type { AssistantTexts } from '../../types/AssistantTexts';

export type ThreadColumnProps = {
  texts: AssistantTexts;
  aboutAssistantUrl: string;
  chatThreads: ChatThread[];
  selectedThreadId?: string;
  onToggleCollapse?: () => void;
  onSelectThread?: (threadId: string) => void;
  onDeleteThread?: (threadId: string) => void;
  onCreateThread?: () => void;
};

export function ThreadColumn({
  texts,
  aboutAssistantUrl,
  chatThreads,
  selectedThreadId,
  onToggleCollapse,
  onSelectThread = (): void => {},
  onDeleteThread,
  onCreateThread,
}: ThreadColumnProps): ReactElement {
  const headingId = useId();
  const newThreadButtonRef = useRef<HTMLButtonElement>(null);
  const focusNewThreadButton = useCallback(() => newThreadButtonRef.current?.focus(), []);

  return (
    <div className={classes.threadColumn}>
      <div className={classes.threadButtons}>
        <StudioButton
          variant='tertiary'
          className={classes.threadButton}
          onClick={onToggleCollapse}
          aria-label={texts.hideThreads}
          fullWidth
        >
          <SidebarLeftIcon />
          {texts.hideThreadsShort}
        </StudioButton>
        <StudioButton
          ref={newThreadButtonRef}
          variant='tertiary'
          className={classes.threadButton}
          onClick={onCreateThread}
          fullWidth
        >
          <PlusIcon />
          {texts.newThread}
        </StudioButton>
      </div>
      <StudioHeading id={headingId} level={3} data-size='2xs' className={classes.threadHeading}>
        {texts.previousThreads}
      </StudioHeading>
      <div className={classes.threadList}>
        <ThreadSelector
          texts={texts.threadSelector}
          chatThreads={chatThreads}
          selectedThreadId={selectedThreadId}
          headingId={headingId}
          onSelectThread={onSelectThread}
          onDeleteThread={onDeleteThread}
          onLastThreadDeleted={focusNewThreadButton}
        />
      </div>
      <div className={classes.aboutSection}>
        <StudioLink href={aboutAssistantUrl} target='_blank' rel='noopener noreferrer'>
          <span>{texts.aboutAssistant}</span>
          <ExternalLinkIcon />
        </StudioLink>
      </div>
    </div>
  );
}
