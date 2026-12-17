import { describe, expect, it, vi } from 'vitest';
import { MessageColumn } from './MessageColumn';
import { render, screen } from '@testing-library/react';
import type { RenderResult } from '@testing-library/react';
import type { MessageColumnProps } from './MessageColumn';
import { MessageAuthor } from '../../types/MessageAuthor';
import type { Message } from '../../types/ChatThread';
import type { WorkflowStatus } from '../../types/WorkflowStatus';
import { mockTexts } from '../../mocks/mockTexts';

// Test data
const userMessageContent = 'User message';
const assistantMessageContent = 'Assistant response';
const mockMessages: Message[] = [
  {
    role: MessageAuthor.User,
    content: userMessageContent,
    createdAt: new Date().toISOString(),
    allowAppChanges: false,
  },
  {
    role: MessageAuthor.Assistant,
    content: assistantMessageContent,
    createdAt: new Date().toISOString(),
    filesChanged: [],
  },
];
const workflowStatus: WorkflowStatus = {
  isActive: true,
  steps: [{ id: '1', message: 'Step', offsetMs: 0 }],
};

describe('MessageColumn', () => {
  it('should render messages and user input', () => {
    renderMessageColumn({ messages: mockMessages });

    const userMessage = screen.getByText(userMessageContent);
    const assistantMessage = screen.getByText(assistantMessageContent);
    const textarea = screen.getByPlaceholderText(mockTexts.textarea.placeholder);
    const sendButton = screen.getByRole('button', { name: mockTexts.send });

    expect(userMessage).toBeInTheDocument();
    expect(assistantMessage).toBeInTheDocument();
    expect(textarea).toBeInTheDocument();
    expect(sendButton).toBeInTheDocument();
  });

  it('scrolls to the bottom when there is a new message or a new step', () => {
    const setScrollTop = vi.spyOn(Element.prototype, 'scrollTop', 'set');
    const { rerender } = renderMessageColumn({ messages: [mockMessages[0]] });
    setScrollTop.mockClear();

    rerender(<MessageColumn {...defaultProps} messages={mockMessages} />);
    expect(setScrollTop).toHaveBeenCalledTimes(1);

    rerender(
      <MessageColumn {...defaultProps} messages={mockMessages} workflowStatus={workflowStatus} />,
    );
    expect(setScrollTop).toHaveBeenCalledTimes(2);
  });
});

const defaultProps: MessageColumnProps = {
  texts: mockTexts,
  assistantDocsUrl: 'https://docs.altinn.studio/assistant/',
  messages: [],
  onSubmitMessage: vi.fn(),
  enableCompactInterface: false,
};

const renderMessageColumn = (props?: Partial<MessageColumnProps>): RenderResult =>
  render(<MessageColumn {...defaultProps} {...props} />);
