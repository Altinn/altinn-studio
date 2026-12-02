import { vi } from 'vitest';
import type { QueryClient } from '@tanstack/react-query';
import type { WorkflowEvent } from '@designer/assistant';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import { useAssistantWebSocket } from '../useAssistantWebSocket/useAssistantWebSocket';
import { useAssistantWorkflow } from './useAssistantWorkflow';
import { renderHookWithProviders } from '../../../../test/mocks';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';

export const createThreadState = (
  overrides: Partial<AssistantThreadState> = {},
): AssistantThreadState => {
  const base: AssistantThreadState = {
    chatThreads: [],
    selectedThreadId: null,
    chatMessages: [],
    selectThread: vi.fn(),
    createThread: vi.fn().mockResolvedValue('new-thread-id'),
    deleteThread: vi.fn(),
    deleteMessage: vi.fn(),
    createMessage: vi.fn().mockResolvedValue({ id: 'persisted-message-id' }),
    refreshMessages: vi.fn(),
    ...overrides,
  };
  if (base.selectedThreadId && !overrides.chatThreads) {
    base.chatThreads = [
      { id: base.selectedThreadId, title: 'Tråd', createdAt: '2026-01-01T00:00:00Z' },
    ];
  }
  return base;
};

export const renderUseAssistantWorkflow = (
  threads: AssistantThreadState,
  queries: Partial<ServicesContextProps> = {},
  queryClient: QueryClient = createQueryClientMock(),
) =>
  renderHookWithProviders(queries, queryClient)(() => useAssistantWorkflow(threads))
    .renderHookResult;

/** Renders the hook and gives a function that sends an agent event to it. The caller mocks the WebSocket hook. */
export const renderWithAgentEvents = (
  threads: AssistantThreadState,
  queries: Partial<ServicesContextProps> = {},
  queryClient?: QueryClient,
) => {
  let sendEvent: (event: WorkflowEvent) => void = () => {};
  vi.mocked(useAssistantWebSocket).mockReturnValue({
    connectionStatus: 'connected',
    onAgentMessage: vi.fn((callback) => {
      sendEvent = callback;
    }),
  });
  const renderResult = renderUseAssistantWorkflow(threads, queries, queryClient);
  return { ...renderResult, sendEvent: (event: WorkflowEvent) => sendEvent(event) };
};
