import type { ReactElement } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import type { RenderResult } from '@testing-library/react';
import { useScrollToBottom } from './useScrollToBottom';
import type { Message } from '../../types/ChatThread';
import type { WorkflowStatus } from '../../types/WorkflowStatus';
import { MessageAuthor } from '../../types/MessageAuthor';

// Test data
const heightBefore = 1000;
const heightAfter = 1200;
const scrolledUpPosition = 500;
const threadId = 'thread-1';
const otherThreadId = 'thread-2';
const messages: Message[] = [createMessage('First')];
const moreMessages: Message[] = [...messages, createMessage('Second')];
const oneStep = createWorkflowStatus(1);
const twoSteps = createWorkflowStatus(2);

describe('useScrollToBottom', () => {
  beforeEach(() => mockScrollHeight(heightBefore));

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it.each([
    { content: 'step', newProps: { messages, workflowStatus: twoSteps } },
    { content: 'message', newProps: { messages: moreMessages, workflowStatus: oneStep } },
  ])('stays at the bottom when there is a new $content', ({ newProps }) => {
    const { rerender } = renderColumn({ messages, workflowStatus: oneStep });

    mockScrollHeight(heightAfter);
    rerender(<Column threadId={threadId} {...newProps} />);

    expect(getColumn().scrollTop).toBe(heightAfter);
  });

  it.each([
    { content: 'step', newProps: { messages, workflowStatus: twoSteps } },
    { content: 'message', newProps: { messages: moreMessages, workflowStatus: oneStep } },
  ])('does not move on a new $content when the user has scrolled up', ({ newProps }) => {
    const { rerender } = renderColumn({ messages, workflowStatus: oneStep });
    scrollColumnTo(scrolledUpPosition);

    mockScrollHeight(heightAfter);
    rerender(<Column threadId={threadId} {...newProps} />);

    expect(getColumn().scrollTop).toBe(scrolledUpPosition);
  });

  it('stays at the bottom again when the user has returned to it', () => {
    const { rerender } = renderColumn({ messages, workflowStatus: oneStep });
    scrollColumnTo(scrolledUpPosition);
    scrollColumnTo(heightBefore);

    mockScrollHeight(heightAfter);
    rerender(<Column threadId={threadId} messages={messages} workflowStatus={twoSteps} />);

    expect(getColumn().scrollTop).toBe(heightAfter);
  });

  it('goes to the bottom of another thread when the user had scrolled up', () => {
    const { rerender } = renderColumn({ messages, workflowStatus: oneStep });
    scrollColumnTo(scrolledUpPosition);

    mockScrollHeight(heightAfter);
    rerender(<Column threadId={otherThreadId} messages={moreMessages} workflowStatus={oneStep} />);

    expect(getColumn().scrollTop).toBe(heightAfter);
  });
});

type ColumnProps = {
  threadId: string;
  messages: Message[];
  workflowStatus: WorkflowStatus;
};

function Column({
  threadId: columnThreadId,
  messages: columnMessages,
  workflowStatus,
}: ColumnProps): ReactElement {
  const { scrollRef, onScroll } = useScrollToBottom(columnThreadId, columnMessages, workflowStatus);
  return <div role='main' ref={scrollRef} onScroll={onScroll} />;
}

const renderColumn = (props: Omit<ColumnProps, 'threadId'>): RenderResult =>
  render(<Column threadId={threadId} {...props} />);

function getColumn(): HTMLElement {
  return screen.getByRole('main');
}

function scrollColumnTo(scrollTop: number): void {
  fireEvent.scroll(getColumn(), { target: { scrollTop } });
}

function mockScrollHeight(scrollHeight: number): void {
  vi.spyOn(Element.prototype, 'scrollHeight', 'get').mockReturnValue(scrollHeight);
}

function createMessage(content: string): Message {
  return { role: MessageAuthor.User, content, createdAt: '', allowAppChanges: false };
}

function createWorkflowStatus(numberOfSteps: number): WorkflowStatus {
  const steps = Array.from({ length: numberOfSteps }, (_, index) => ({
    id: `${index}`,
    message: `Step ${index}`,
    offsetMs: index,
  }));
  return { isActive: true, steps };
}
