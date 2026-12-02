import { describe, expect, it, vi } from 'vitest';
import type { MockedFunction } from 'vitest';
import { act } from '@testing-library/react';
import type { AssistantMessageEvent, UserMessage, WorkflowEvent } from '@designer/assistant';
import { MessageAuthor } from '@designer/assistant';
import { app, org } from '@designer/testing/testids';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { useAssistantWebSocket } from '../useAssistantWebSocket/useAssistantWebSocket';
import { createThreadState, renderUseAssistantWorkflow, renderWithAgentEvents } from './testUtils';

vi.mock('../useAssistantWebSocket/useAssistantWebSocket');

const mockUseAssistantWebSocket = useAssistantWebSocket as MockedFunction<
  typeof useAssistantWebSocket
>;

describe('useHandleAssistantMessage', () => {
  it.each([{ eventId: 'event-1' }, { traceId: 'trace-1' }])(
    'handles the copies of an answer with %o once, and gets the messages for each copy',
    async (answerId) => {
      const threads = createThreadState({ selectedThreadId: 'thread-a' });
      const { result, sendEvent } = renderWithAgentEvents(threads);

      // Each Designer replica forwards its own copy of the event. The copy from a replica that could not
      // save the answer can come first, so each copy gets the messages again.
      const copyOfAnswer: AssistantMessageEvent = {
        type: 'assistant_message',
        session_id: 'thread-a',
        data: answerId,
      };

      await act(async () => sendEvent(copyOfAnswer));
      await act(async () => result.current.onSubmitMessage(nextMessage));
      // A late copy must not stop the run that started after the answer.
      await act(async () => sendEvent(copyOfAnswer));

      expect(threads.refreshMessages).toHaveBeenCalledTimes(2);
      expect(threads.createMessage).toHaveBeenCalledTimes(1);
      expect(result.current.workflowStatusByThread['thread-a']?.isActive).toBe(true);
    },
  );

  it('evicts the oldest dedupe keys so late duplicates of old runs are reprocessed', async () => {
    const threads = createThreadState({ selectedThreadId: 'thread-a' });
    const { result, sendEvent } = renderWithAgentEvents(threads);

    const dedupeCapacity = 200;
    const sendAssistantMessage = (traceId: string) =>
      sendEvent({ type: 'assistant_message', session_id: 'thread-a', data: { traceId } });
    const isActive = () => result.current.workflowStatusByThread['thread-a']?.isActive;

    await act(async () => {
      for (let index = 0; index <= dedupeCapacity; index++) {
        sendAssistantMessage(`trace-${index}`);
      }
    });
    await act(async () => result.current.onSubmitMessage(nextMessage));
    await act(async () => sendAssistantMessage(`trace-${dedupeCapacity}`));
    expect(isActive()).toBe(true);

    // trace-0 was evicted from the bounded set — a late duplicate is
    // processed again instead of leaking memory forever.
    await act(async () => sendAssistantMessage('trace-0'));
    expect(isActive()).toBe(false);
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
      data: {},
    };

    await act(async () => {
      capturedOnAgentMessage!(assistantMessageEvent);
    });

    expect(threads.refreshMessages).toHaveBeenCalledWith('thread-a');
    expect(threads.refreshMessages).not.toHaveBeenCalledWith('thread-b');
  });

  it("refreshes the app's queries, the repo status among them, after an answer that changed files", async () => {
    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.RepoStatus, org, app], {});
    queryClient.setQueryData([QueryKey.TextResources, org, app], {});
    queryClient.setQueryData([QueryKey.TextResources, org, 'other-app'], {});
    const { sendEvent } = renderWithAgentEvents(
      createThreadState({ selectedThreadId: 'thread-a' }),
      {},
      queryClient,
    );

    await act(async () =>
      sendEvent({
        type: 'assistant_message',
        session_id: 'thread-a',
        data: { filesChanged: ['App/config/texts/resource.en.json'] },
      }),
    );

    const isInvalidated = (key: string[]) => queryClient.getQueryState(key)?.isInvalidated;
    expect(isInvalidated([QueryKey.RepoStatus, org, app])).toBe(true);
    expect(isInvalidated([QueryKey.TextResources, org, app])).toBe(true);
    expect(isInvalidated([QueryKey.TextResources, org, 'other-app'])).toBe(false);
  });

  it.each([{}, { filesChanged: [] }])(
    "leaves the app's queries as they were after an answer that changed no files: %o",
    async (data) => {
      const queryClient = createQueryClientMock();
      queryClient.setQueryData([QueryKey.RepoStatus, org, app], {});
      const { sendEvent } = renderWithAgentEvents(
        createThreadState({ selectedThreadId: 'thread-a' }),
        {},
        queryClient,
      );

      await act(async () => sendEvent({ type: 'assistant_message', session_id: 'thread-a', data }));

      expect(queryClient.getQueryState([QueryKey.RepoStatus, org, app])?.isInvalidated).toBe(false);
    },
  );

  it('neither resets the repository nor checks out a branch after an answer', async () => {
    const resetRepoChanges = vi.fn().mockResolvedValue(undefined);
    const checkoutBranch = vi.fn().mockResolvedValue({});
    const { sendEvent } = renderWithAgentEvents(
      createThreadState({ selectedThreadId: 'thread-a' }),
      { resetRepoChanges, checkoutBranch },
    );

    await act(async () =>
      sendEvent({
        type: 'assistant_message',
        session_id: 'thread-a',
        data: { filesChanged: ['App/ui/layouts/Side1.json'] },
      }),
    );

    expect(resetRepoChanges).not.toHaveBeenCalled();
    expect(checkoutBranch).not.toHaveBeenCalled();
  });
});

const nextMessage: UserMessage = {
  role: MessageAuthor.User,
  content: 'Neste oppgave',
  createdAt: '2026-12-02T10:00:00Z',
  allowAppChanges: false,
};
