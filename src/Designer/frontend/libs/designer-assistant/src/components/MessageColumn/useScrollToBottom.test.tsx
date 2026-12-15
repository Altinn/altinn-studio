import type { ReactElement } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { useScrollToBottom } from './useScrollToBottom';
import type { Message } from '../../types/ChatThread';
import type { WorkflowStatus } from '../../types/WorkflowStatus';
import { MessageAuthor } from '../../types/MessageAuthor';

// Test data
const heightBefore = 1000;
const heightAfter = 1200;
const scrolledUpPosition = 500;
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
    const { rerender } = render(<Column messages={messages} workflowStatus={oneStep} />);

    mockScrollHeight(heightAfter);
    rerender(<Column {...newProps} />);

    expect(getColumn().scrollTop).toBe(heightAfter);
  });

  it.each([
    { content: 'step', newProps: { messages, workflowStatus: twoSteps } },
    { content: 'message', newProps: { messages: moreMessages, workflowStatus: oneStep } },
  ])('does not move on a new $content when the user has scrolled up', ({ newProps }) => {
    const { rerender } = render(<Column messages={messages} workflowStatus={oneStep} />);
    scrollColumnTo(scrolledUpPosition);

    mockScrollHeight(heightAfter);
    rerender(<Column {...newProps} />);

    expect(getColumn().scrollTop).toBe(scrolledUpPosition);
  });

  it('stays at the bottom again when the user has returned to it', () => {
    const { rerender } = render(<Column messages={messages} workflowStatus={oneStep} />);
    scrollColumnTo(scrolledUpPosition);
    scrollColumnTo(heightBefore);

    mockScrollHeight(heightAfter);
    rerender(<Column messages={messages} workflowStatus={twoSteps} />);

    expect(getColumn().scrollTop).toBe(heightAfter);
  });
});

type ColumnProps = {
  messages: Message[];
  workflowStatus: WorkflowStatus;
};

function Column({ messages: columnMessages, workflowStatus }: ColumnProps): ReactElement {
  const { scrollRef, onScroll } = useScrollToBottom(columnMessages, workflowStatus);
  return <div role='main' ref={scrollRef} onScroll={onScroll} />;
}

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
