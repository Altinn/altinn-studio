import { describe, expect, it, vi } from 'vitest';
import type { MockedFunction } from 'vitest';
import { act, waitFor } from '@testing-library/react';
import type { UseQueryResult } from '@tanstack/react-query';
import type { WorkflowEvent } from '@designer/assistant';
import { MessageAuthor } from '@designer/assistant';
import { app, org } from '@designer/testing/testids';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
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

describe('useCancelWorkflow', () => {
  it('keeps the workflow active when the cancel request fails', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    const threads = createThreadState({
      selectedThreadId: 'thread-a',
      chatMessages: [
        {
          id: 'msg-1',
          role: MessageAuthor.User,
          content: 'Legg til et felt',
          createdAt: '2026-01-01T00:00:00Z',
          allowAppChanges: true,
        },
      ],
      deleteMessage: vi.fn().mockResolvedValue(undefined),
    });

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      cancelAssistantWorkflow: vi.fn().mockRejectedValue(new Error('Hub disconnected')),
    });

    await act(async () => {
      await result.current.cancelCurrentWorkflow();
    });

    // The agent never got the cancel, so the run is still going.
    expect(result.current.workflowStatusByThread['thread-a']?.isActive).toBe(true);
    consoleErrorSpy.mockRestore();
  });

  it('deletes latest user message on abort when no assistant response has been received', async () => {
    const threads = createThreadState({
      selectedThreadId: 'thread-1',
      chatMessages: [
        {
          id: 'message-1',
          role: MessageAuthor.User,
          content: 'Please do this',
          createdAt: new Date().toISOString(),
          allowAppChanges: false,
        },
      ],
    });
    const cancelWorkflow = vi.fn();

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      cancelAssistantWorkflow: cancelWorkflow,
    });

    await act(async () => {
      await result.current.cancelCurrentWorkflow();
    });

    expect(threads.deleteMessage).toHaveBeenCalledWith('thread-1', 'message-1');
    expect(cancelWorkflow).toHaveBeenCalledWith(org, app, 'thread-1');
  });

  it('still cancels the workflow when deleting the pending message fails', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    const threads = createThreadState({
      selectedThreadId: 'thread-1',
      deleteMessage: vi.fn().mockRejectedValue(new Error('delete failed')),
      chatMessages: [
        {
          id: 'message-1',
          role: MessageAuthor.User,
          content: 'Please do this',
          createdAt: new Date().toISOString(),
          allowAppChanges: false,
        },
      ],
    });
    const cancelWorkflow = vi.fn();

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      cancelAssistantWorkflow: cancelWorkflow,
    });

    await act(async () => {
      await result.current.cancelCurrentWorkflow();
    });

    expect(cancelWorkflow).toHaveBeenCalledWith(org, app, 'thread-1');
    // The message was not deleted, so its content must not be restored to the composer.
    expect(result.current.cancelledMessageContent).toBeNull();
    consoleErrorSpy.mockRestore();
  });

  it('keeps the prompt in the composer when restoring it to the thread also fails', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    const threads = createThreadState({
      selectedThreadId: 'thread-1',
      deleteMessage: vi.fn().mockResolvedValue(undefined),
      createMessage: vi.fn().mockRejectedValue(new Error('thread unavailable')),
      chatMessages: [
        {
          id: 'message-1',
          role: MessageAuthor.User,
          content: 'Please do this',
          createdAt: new Date().toISOString(),
          allowAppChanges: false,
        },
      ],
    });

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      cancelAssistantWorkflow: vi.fn().mockRejectedValue(new Error('agents unreachable')),
    });

    await act(async () => {
      await result.current.cancelCurrentWorkflow();
    });

    // Last resort: the composer holds the only copy the user has left.
    expect(result.current.cancelledMessageContent).toBe('Please do this');
    consoleErrorSpy.mockRestore();
  });

  it('puts the message back in the thread when the cancel request fails', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    const threads = createThreadState({
      selectedThreadId: 'thread-1',
      deleteMessage: vi.fn().mockResolvedValue(undefined),
      chatMessages: [
        {
          id: 'message-1',
          role: MessageAuthor.User,
          content: 'Please do this',
          createdAt: new Date().toISOString(),
          allowAppChanges: false,
        },
      ],
    });

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      cancelAssistantWorkflow: vi.fn().mockRejectedValue(new Error('agents unreachable')),
    });

    await act(async () => {
      await result.current.cancelCurrentWorkflow();
    });

    // The run continues, so the prompt belongs in the thread, not the composer.
    expect(threads.createMessage).toHaveBeenCalledWith(
      'thread-1',
      expect.objectContaining({ role: MessageAuthor.User, content: 'Please do this' }),
    );
    expect(result.current.cancelledMessageContent).toBeNull();
    consoleErrorSpy.mockRestore();
  });

  it('does not delete message on abort when assistant has already responded', async () => {
    const threads = createThreadState({
      selectedThreadId: 'thread-1',
      chatMessages: [
        {
          id: 'message-1',
          role: MessageAuthor.User,
          content: 'Please do this',
          createdAt: new Date().toISOString(),
          allowAppChanges: false,
        },
        {
          id: 'message-2',
          role: MessageAuthor.Assistant,
          content: 'Done',
          createdAt: new Date().toISOString(),
          filesChanged: [],
        },
      ],
    });
    const cancelWorkflow = vi.fn();

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      cancelAssistantWorkflow: cancelWorkflow,
    });

    await act(async () => {
      await result.current.cancelCurrentWorkflow();
    });

    expect(threads.deleteMessage).not.toHaveBeenCalled();
    expect(cancelWorkflow).toHaveBeenCalledWith(org, app, 'thread-1');
  });

  it('restores the trail when the cancel request fails mid-run', async () => {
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
      cancelAssistantWorkflow: vi.fn().mockRejectedValue(new Error('Hub disconnected')),
    });

    await act(async () => {
      capturedOnAgentMessage!({
        type: 'workflow_status',
        session_id: 'thread-a',
        data: { message: 'Skanner repo', tool_use_id: 'tool-1' },
      });
    });

    await act(async () => {
      await result.current.cancelCurrentWorkflow();
    });

    const status = result.current.workflowStatusByThread['thread-a'];
    expect(status?.isActive).toBe(true);
    expect(status?.steps).toHaveLength(1);
    expect(status?.steps?.at(-1)?.message).toBe('Skanner repo');
    consoleErrorSpy.mockRestore();
  });

  it('sends the cancel after the start request has answered', async () => {
    const { result, start, cancelWorkflow } = await renderWithPendingStart();

    let cancel: Promise<void>;
    act(() => {
      cancel = result.current.cancelCurrentWorkflow();
    });
    expect(result.current.workflowStatusByThread['thread-1']?.isActive).toBe(false);
    expect(cancelWorkflow).not.toHaveBeenCalled();

    await act(async () => {
      start.resolve();
      await Promise.all([start.submit, cancel]);
    });
    expect(cancelWorkflow).toHaveBeenCalledWith(org, app, 'thread-1');
  });

  it('sends no cancel when the start request fails while the message is deleted', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    let finishDelete: () => void = () => {};
    const deleteMessage = vi.fn(() => new Promise<void>((resolve) => (finishDelete = resolve)));
    const { result, start, cancelWorkflow } = await renderWithPendingStart({
      deleteMessage,
      chatMessages: [
        {
          id: 'user-message-id',
          role: MessageAuthor.User,
          content: 'Lag et skjema',
          createdAt: new Date().toISOString(),
          allowAppChanges: false,
        },
      ],
    });

    let cancel: Promise<void>;
    act(() => {
      cancel = result.current.cancelCurrentWorkflow();
    });
    await waitFor(() => expect(deleteMessage).toHaveBeenCalled());
    await act(async () => {
      start.reject(new Error('start failed'));
      await start.submit;
    });
    await act(async () => {
      finishDelete();
      await cancel;
    });

    expect(cancelWorkflow).not.toHaveBeenCalled();
    consoleErrorSpy.mockRestore();
  });

  it('sends no cancel when the start request fails', async () => {
    const consoleErrorSpy = vi.spyOn(console, 'error').mockImplementation(() => {});
    const { result, start, cancelWorkflow } = await renderWithPendingStart();

    let cancel: Promise<void>;
    act(() => {
      cancel = result.current.cancelCurrentWorkflow();
    });
    await act(async () => {
      start.reject(new Error('start failed'));
      await Promise.all([start.submit, cancel]);
    });

    expect(cancelWorkflow).not.toHaveBeenCalled();
    consoleErrorSpy.mockRestore();
  });
});

// Submits a message whose start request has not answered yet.
const renderWithPendingStart = async (threadOverrides: Partial<AssistantThreadState> = {}) => {
  const threads = createThreadState({ selectedThreadId: 'thread-1', ...threadOverrides });
  let resolve: () => void;
  let reject: (error: Error) => void;
  const startRequest = new Promise<void>((resolveStart, rejectStart) => {
    resolve = resolveStart;
    reject = rejectStart;
  });
  const startWorkflow = vi.fn(() => startRequest);
  const cancelWorkflow = vi.fn().mockResolvedValue(undefined);
  mockUseAssistantWebSocket.mockReturnValue({
    connectionStatus: 'connected',
    onAgentMessage: vi.fn(),
  });
  mockUseCurrentBranchQuery.mockReturnValue({
    data: createMockCurrentBranchInfo(),
  } as UseQueryResult<CurrentBranchInfo>);
  const { result } = renderUseAssistantWorkflow(threads, {
    startAssistantWorkflow: startWorkflow,
    cancelAssistantWorkflow: cancelWorkflow,
  });

  let submit: Promise<void>;
  act(() => {
    submit = result.current.onSubmitMessage({
      role: MessageAuthor.User,
      content: 'Lag et skjema',
      createdAt: new Date().toISOString(),
      allowAppChanges: false,
    });
  });
  await waitFor(() => expect(startWorkflow).toHaveBeenCalled());

  return {
    result,
    cancelWorkflow,
    start: { submit, resolve, reject },
  };
};
