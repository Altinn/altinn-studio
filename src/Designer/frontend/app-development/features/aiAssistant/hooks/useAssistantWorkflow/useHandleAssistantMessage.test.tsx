import { describe, expect, it, vi } from 'vitest';
import type { MockedFunction } from 'vitest';
import { act, waitFor } from '@testing-library/react';
import type { UseQueryResult } from '@tanstack/react-query';
import type { AssistantMessageEvent, UserMessage, WorkflowEvent } from '@designer/assistant';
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

describe('useHandleAssistantMessage', () => {
  it.each([{ eventId: 'event-1' }, { traceId: 'trace-1' }])(
    'handles the copies of an answer with %o once, and gets the messages for each copy',
    async (answerId) => {
      const resetRepoChanges = vi.fn().mockResolvedValue(undefined);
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

      const { result } = renderUseAssistantWorkflow(threads, { resetRepoChanges });

      // Each Designer replica forwards its own copy of the event. The copy from a replica that could not
      // save the answer can come first, so each copy gets the messages again.
      const copyOfAnswer: AssistantMessageEvent = {
        type: 'assistant_message',
        session_id: 'thread-a',
        data: { content: 'Svar', pushedBranch: 'assistant_thread-a', ...answerId },
      };

      await act(async () => {
        capturedOnAgentMessage!(copyOfAnswer);
        capturedOnAgentMessage!(copyOfAnswer);
      });

      expect(threads.refreshMessages).toHaveBeenCalledTimes(2);
      expect(threads.createMessage).not.toHaveBeenCalled();
      expect(resetRepoChanges).toHaveBeenCalledTimes(1);
      expect(result.current.workflowStatusByThread['thread-a']?.isActive).toBe(false);
    },
  );

  it('evicts the oldest dedupe keys so late duplicates of old runs are reprocessed', async () => {
    const resetRepoChanges = vi.fn().mockResolvedValue(undefined);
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

    renderUseAssistantWorkflow(threads, { resetRepoChanges });

    const dedupeCapacity = 200;
    const sendAssistantMessage = (traceId: string) =>
      capturedOnAgentMessage!({
        type: 'assistant_message',
        session_id: 'thread-a',
        data: { content: 'Svar', traceId, pushedBranch: 'assistant_thread-a' },
      });

    await act(async () => {
      for (let index = 0; index <= dedupeCapacity; index++) {
        sendAssistantMessage(`trace-${index}`);
      }
    });
    expect(resetRepoChanges).toHaveBeenCalledTimes(dedupeCapacity + 1);

    // trace-0 was evicted from the bounded set — a late duplicate is
    // processed again instead of leaking memory forever.
    await act(async () => {
      sendAssistantMessage('trace-0');
    });
    expect(resetRepoChanges).toHaveBeenCalledTimes(dedupeCapacity + 2);
  });

  it('refreshes the submission thread even when the user has switched to another thread', async () => {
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

    const { result, rerender } = renderUseAssistantWorkflow(threads);

    const userMessage: UserMessage = {
      role: MessageAuthor.User,
      content: 'Hello from thread A',
      createdAt: new Date().toISOString(),
      allowAppChanges: false,
    };

    await act(async () => {
      await result.current.onSubmitMessage(userMessage);
    });

    threads.selectedThreadId = 'thread-b';
    rerender();

    const assistantMessageEvent: AssistantMessageEvent = {
      type: 'assistant_message',
      session_id: 'thread-a',
      data: { content: 'Assistant reply for thread A' },
    };

    await act(async () => {
      capturedOnAgentMessage!(assistantMessageEvent);
    });

    expect(threads.refreshMessages).toHaveBeenCalledWith('thread-a');
    expect(threads.refreshMessages).not.toHaveBeenCalledWith('thread-b');
  });

  it('checks out the branch that the finished run pushed', async () => {
    const resetRepoChanges = vi.fn().mockResolvedValue(undefined);
    const checkoutBranch = vi.fn().mockResolvedValue({});
    const threads = createThreadState({
      selectedThreadId: 'thread-a',
      chatThreads: [{ id: 'thread-a', title: 'Tråd A', createdAt: '2026-01-01T00:00:00Z' }],
    });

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

    renderUseAssistantWorkflow(threads, { resetRepoChanges, checkoutBranch });

    await act(async () => {
      capturedOnAgentMessage!({
        type: 'assistant_message',
        session_id: 'thread-a',
        data: { content: 'Svar', pushedBranch: 'assistant_thread-a' },
      });
    });

    expect(resetRepoChanges).toHaveBeenCalledTimes(1);
    await waitFor(() =>
      expect(checkoutBranch).toHaveBeenCalledWith(org, app, 'assistant_thread-a'),
    );
  });

  it('checks out the pushed branch when the hook unmounts during the reset', async () => {
    let finishReset: () => void = () => {};
    const resetRepoChanges = vi.fn(
      () =>
        new Promise<void>((resolve) => {
          finishReset = resolve;
        }),
    );
    const checkoutBranch = vi.fn().mockResolvedValue({});
    const threads = createThreadState({
      selectedThreadId: 'thread-a',
      chatThreads: [{ id: 'thread-a', title: 'Tråd A', createdAt: '2026-01-01T00:00:00Z' }],
    });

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

    const { unmount } = renderUseAssistantWorkflow(threads, { resetRepoChanges, checkoutBranch });

    await act(async () => {
      capturedOnAgentMessage!({
        type: 'assistant_message',
        session_id: 'thread-a',
        data: { content: 'Svar', pushedBranch: 'assistant_thread-a' },
      });
    });
    expect(resetRepoChanges).toHaveBeenCalledTimes(1);

    unmount();
    finishReset();

    await waitFor(() =>
      expect(checkoutBranch).toHaveBeenCalledWith(org, app, 'assistant_thread-a'),
    );
  });

  it('leaves the repository and branch as they were when the finished run pushed nothing', async () => {
    const resetRepoChanges = vi.fn().mockResolvedValue(undefined);
    const checkoutBranch = vi.fn().mockResolvedValue({});
    const threads = createThreadState({
      selectedThreadId: 'thread-a',
      chatThreads: [{ id: 'thread-a', title: 'Tråd A', createdAt: '2026-01-01T00:00:00Z' }],
    });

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

    renderUseAssistantWorkflow(threads, { resetRepoChanges, checkoutBranch });

    await act(async () => {
      capturedOnAgentMessage!({
        type: 'assistant_message',
        session_id: 'thread-a',
        data: { content: 'Svar' },
      });
    });

    expect(threads.refreshMessages).toHaveBeenCalledWith('thread-a');
    expect(resetRepoChanges).not.toHaveBeenCalled();
    expect(checkoutBranch).not.toHaveBeenCalled();
  });
});
