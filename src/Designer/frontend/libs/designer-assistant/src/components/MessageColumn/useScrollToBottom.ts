import { useLayoutEffect, useRef } from 'react';
import type { RefObject, UIEvent } from 'react';
import type { Message } from '../../types/ChatThread';
import type { WorkflowStatus } from '../../types/WorkflowStatus';

const BOTTOM_TOLERANCE_PX = 20;

type ScrollToBottomResult = {
  scrollRef: RefObject<HTMLDivElement | null>;
  onScroll: (event: UIEvent<HTMLDivElement>) => void;
};

/** Keeps the chat at the bottom when it gets new content, unless the user has scrolled up. */
export function useScrollToBottom(
  messages: Message[],
  workflowStatus: WorkflowStatus | undefined,
): ScrollToBottomResult {
  const scrollRef = useRef<HTMLDivElement>(null);
  const isAtBottomRef = useRef(true);

  const onScroll = (event: UIEvent<HTMLDivElement>): void => {
    const { scrollTop, scrollHeight, clientHeight } = event.currentTarget;
    isAtBottomRef.current = scrollHeight - clientHeight - scrollTop <= BOTTOM_TOLERANCE_PX;
  };

  useLayoutEffect(() => {
    const element = scrollRef.current;
    if (element && isAtBottomRef.current) element.scrollTop = element.scrollHeight;
  }, [messages, workflowStatus]);

  return { scrollRef, onScroll };
}
