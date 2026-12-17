import { useLayoutEffect, useRef } from 'react';
import type { RefObject, UIEvent } from 'react';
import type { Message } from '../../types/ChatThread';
import type { WorkflowStatus } from '../../types/WorkflowStatus';

const BOTTOM_TOLERANCE_PX = 20;

type ScrollToBottomResult = {
  scrollRef: RefObject<HTMLDivElement | null>;
  onScroll: (event: UIEvent<HTMLDivElement>) => void;
};

/** Keeps the chat at the bottom when it gets new content or another thread, unless the user has scrolled up. */
export function useScrollToBottom(
  threadId: string | undefined,
  messages: Message[],
  workflowStatus: WorkflowStatus | undefined,
): ScrollToBottomResult {
  const scrollRef = useRef<HTMLDivElement>(null);
  const isAtBottomRef = useRef(true);
  const threadIdRef = useRef(threadId);

  const onScroll = (event: UIEvent<HTMLDivElement>): void => {
    const { scrollTop, scrollHeight, clientHeight } = event.currentTarget;
    isAtBottomRef.current = scrollHeight - clientHeight - scrollTop <= BOTTOM_TOLERANCE_PX;
  };

  useLayoutEffect(() => {
    if (threadIdRef.current !== threadId) {
      threadIdRef.current = threadId;
      isAtBottomRef.current = true;
    }
    const element = scrollRef.current;
    if (element && isAtBottomRef.current) element.scrollTop = element.scrollHeight;
  }, [threadId, messages, workflowStatus]);

  return { scrollRef, onScroll };
}
