import { vi } from 'vitest';
import { app, org } from '@designer/testing/testids';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import { useAssistantWorkflow } from './useAssistantWorkflow';
import { renderHookWithProviders } from '../../../../test/mocks';
import type { CurrentBranchInfo } from 'app-shared/types/api/BranchTypes';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';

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

const currentBranchInfo: CurrentBranchInfo = {
  branchName: 'feature-branch',
  commitSha: 'abc123def456',
  isTracking: true,
  remoteName: 'origin',
};

export const renderUseAssistantWorkflow = (
  threads: AssistantThreadState,
  queries: Partial<ServicesContextProps> = {},
) => {
  const queryClient = createQueryClientMock();
  queryClient.setQueryData([QueryKey.CurrentBranch, org, app], currentBranchInfo);
  return renderHookWithProviders(queries, queryClient)(() => useAssistantWorkflow(threads))
    .renderHookResult;
};
