import { vi } from 'vitest';
import { QueryClient } from '@tanstack/react-query';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import { useAssistantWorkflow } from './useAssistantWorkflow';
import { renderHookWithProviders } from '../../../../test/mocks';
import type { CurrentBranchInfo } from 'app-shared/types/api/BranchTypes';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';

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
) => {
  const queryClient = new QueryClient();
  return renderHookWithProviders(queries, queryClient)(() => useAssistantWorkflow(threads))
    .renderHookResult;
};

export const createMockCurrentBranchInfo = (
  overrides?: Partial<CurrentBranchInfo>,
): CurrentBranchInfo => ({
  branchName: 'feature-branch',
  commitSha: 'abc123def456',
  isTracking: true,
  remoteName: 'origin',
  ...overrides,
});
