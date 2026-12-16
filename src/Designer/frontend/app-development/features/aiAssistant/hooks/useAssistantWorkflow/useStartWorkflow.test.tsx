import { describe, expect, it, vi } from 'vitest';
import type { MockedFunction } from 'vitest';
import { act } from '@testing-library/react';
import type { UseQueryResult } from '@tanstack/react-query';
import type { UserMessage, WorkflowEvent } from '@designer/assistant';
import { MessageAuthor } from '@designer/assistant';
import { app, org } from '@designer/testing/testids';
import { useAssistantWebSocket } from '../useAssistantWebSocket/useAssistantWebSocket';
import { useCurrentBranchQuery } from 'app-shared/hooks/queries/useCurrentBranchQuery';
import type { CurrentBranchInfo } from 'app-shared/types/api/BranchTypes';
import {
  createMockCurrentBranchInfo,
  createThreadState,
  renderUseAssistantWorkflow,
} from './testUtils';

vi.mock('../useAssistantWebSocket/useAssistantWebSocket');
vi.mock('app-shared/hooks/queries/useCurrentBranchQuery');

const mockUseAssistantWebSocket = useAssistantWebSocket as MockedFunction<
  typeof useAssistantWebSocket
>;
const mockUseCurrentBranchQuery = useCurrentBranchQuery as MockedFunction<
  typeof useCurrentBranchQuery
>;

describe('useStartWorkflow', () => {
  it('skips workflow when message content is empty', async () => {
    const threads = createThreadState();
    const startWorkflow = vi.fn();

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      startAssistantWorkflow: startWorkflow,
    });

    const message: UserMessage = {
      role: MessageAuthor.User,
      content: '',
      createdAt: new Date().toISOString(),
      allowAppChanges: false,
    };

    await act(async () => {
      await result.current.onSubmitMessage(message);
    });

    expect(startWorkflow).not.toHaveBeenCalled();
    expect(threads.createMessage).not.toHaveBeenCalled();
  });

  it('creates thread and starts workflow for new session', async () => {
    const threads = createThreadState();
    const startWorkflow = vi.fn().mockResolvedValue(undefined);

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      startAssistantWorkflow: startWorkflow,
    });

    const message: UserMessage = {
      role: MessageAuthor.User,
      content: 'Hello',
      createdAt: new Date().toISOString(),
      allowAppChanges: false,
    };

    await act(async () => {
      await result.current.onSubmitMessage(message);
    });

    expect(threads.createThread).toHaveBeenCalledWith('Hello');
    expect(threads.selectThread).toHaveBeenCalledWith('new-thread-id');
    expect(threads.createMessage).toHaveBeenCalledWith(
      'new-thread-id',
      expect.objectContaining({ role: MessageAuthor.User, content: 'Hello' }),
    );
    expect(startWorkflow).toHaveBeenCalledWith(org, app, 'new-thread-id', expect.any(FormData));
    const payload: FormData = startWorkflow.mock.calls[0][3];
    expect(payload.get('goal')).toBe('Hello');
    expect(payload.get('branch')).toBe('feature-branch');
    expect(payload.get('allowAppChanges')).toBe('false');
  });

  it('keeps the message and saves the generic failure text after it when the workflow start fails', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    let finishSavingUserMessage: () => void = () => {};
    const createMessage = vi
      .fn()
      .mockImplementationOnce(
        () =>
          new Promise((resolve) => {
            finishSavingUserMessage = () => resolve({ id: 'user-message-id' });
          }),
      )
      .mockResolvedValue({ id: 'error-message-id' });
    const threads = createThreadState({ selectedThreadId: 'thread-a', createMessage });
    const startWorkflow = vi.fn().mockRejectedValue(new Error('assistant unavailable'));

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      startAssistantWorkflow: startWorkflow,
    });

    const message: UserMessage = {
      role: MessageAuthor.User,
      content: 'Hello',
      createdAt: new Date().toISOString(),
      allowAppChanges: false,
    };

    let submission: Promise<void> = Promise.resolve();
    await act(async () => {
      submission = result.current.onSubmitMessage(message);
    });

    // The server sorts the messages in the order that it saves them.
    // Thus the start waits until the server saves the message.
    expect(startWorkflow).not.toHaveBeenCalled();
    expect(createMessage).toHaveBeenCalledTimes(1);
    expect(createMessage).toHaveBeenCalledWith(
      'thread-a',
      expect.objectContaining({ role: MessageAuthor.User, content: 'Hello' }),
    );

    await act(async () => {
      finishSavingUserMessage();
      await submission;
    });

    expect(createMessage).toHaveBeenCalledTimes(2);
    expect(createMessage).toHaveBeenLastCalledWith(
      'thread-a',
      expect.objectContaining({
        role: MessageAuthor.Assistant,
        content:
          'Beklager, noe gikk galt under behandlingen av forespørselen din. Prøv igjen, eller ta kontakt med oss.',
      }),
    );
    expect(result.current.workflowStatusByThread['thread-a']?.isActive).not.toBe(true);
    consoleErrorSpy.mockRestore();
  });

  it('does not start the workflow when the message cannot be saved', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    const createMessage = vi
      .fn()
      .mockRejectedValueOnce(new Error('thread unavailable'))
      .mockResolvedValue({ id: 'error-message-id' });
    const threads = createThreadState({ selectedThreadId: 'thread-a', createMessage });
    const startWorkflow = vi.fn();

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      startAssistantWorkflow: startWorkflow,
    });

    const message: UserMessage = {
      role: MessageAuthor.User,
      content: 'Hello',
      createdAt: new Date().toISOString(),
      allowAppChanges: false,
    };

    await act(async () => {
      await result.current.onSubmitMessage(message);
    });

    expect(startWorkflow).not.toHaveBeenCalled();
    expect(createMessage).toHaveBeenLastCalledWith(
      'thread-a',
      expect.objectContaining({
        role: MessageAuthor.Assistant,
        content:
          'Beklager, noe gikk galt under behandlingen av forespørselen din. Prøv igjen, eller ta kontakt med oss.',
      }),
    );
    consoleErrorSpy.mockRestore();
  });

  it('adopts a run that another tab starts after the start in this tab failed', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    const threads = createThreadState({ selectedThreadId: 'thread-a' });
    let capturedOnAgentMessage: ((event: WorkflowEvent) => void) | null = null;
    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn((callback) => {
        capturedOnAgentMessage = callback;
      }),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);
    const { result } = renderUseAssistantWorkflow(threads, {
      startAssistantWorkflow: vi.fn().mockRejectedValue(new Error('start failed')),
    });

    await act(async () => {
      await result.current.onSubmitMessage({
        role: MessageAuthor.User,
        content: 'Lag et skjema',
        createdAt: new Date().toISOString(),
        allowAppChanges: false,
      });
    });
    await act(async () => {
      capturedOnAgentMessage!({
        type: 'workflow_status',
        session_id: 'thread-a',
        data: { message: 'Skanner repo', tool_use_id: 'tool-1' },
      });
    });

    expect(threads.refreshMessages).toHaveBeenCalledWith('thread-a');
    consoleErrorSpy.mockRestore();
  });
});
