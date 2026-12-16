import { describe, expect, it, vi } from 'vitest';
import type { MockedFunction } from 'vitest';
import { act } from '@testing-library/react';
import type { UseQueryResult } from '@tanstack/react-query';
import type { WorkflowEvent } from '@designer/assistant';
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

describe('useAssistantWorkflow', () => {
  it('stores a permission request on the active thread status and clears it when the user responds', async () => {
    const threads = createThreadState({ selectedThreadId: 'thread-a' });
    const respondToPermission = vi.fn().mockResolvedValue(undefined);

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
      respondToAssistantPermission: respondToPermission,
    });

    await act(async () => {
      await result.current.onSubmitMessage({
        role: MessageAuthor.User,
        content: 'Legg til en ny side',
        createdAt: new Date().toISOString(),
        allowAppChanges: false,
      });
    });

    await act(async () => {
      capturedOnAgentMessage!({
        type: 'permission_request',
        session_id: 'thread-a',
        data: { request_id: 'req-1', message: 'write_file: App/ui/Side1.json' },
      });
    });

    expect(result.current.workflowStatusByThread['thread-a']?.permissionRequest).toEqual({
      requestId: 'req-1',
      message: 'write_file: App/ui/Side1.json',
    });

    await act(async () => {
      await result.current.respondToPermission('req-1', true);
    });

    expect(respondToPermission).toHaveBeenCalledWith(org, app, 'thread-a', {
      requestId: 'req-1',
      granted: true,
    });
    expect(result.current.workflowStatusByThread['thread-a']?.permissionRequest).toBeUndefined();
  });

  it('clears the prompt once when the user responds twice to the same request', async () => {
    const threads = createThreadState({ selectedThreadId: 'thread-a' });
    const respondToPermission = vi.fn().mockResolvedValue(undefined);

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
      respondToAssistantPermission: respondToPermission,
    });

    await act(async () => {
      await result.current.onSubmitMessage({
        role: MessageAuthor.User,
        content: 'Legg til en ny side',
        createdAt: new Date().toISOString(),
        allowAppChanges: false,
      });
    });

    await act(async () => {
      capturedOnAgentMessage!({
        type: 'permission_request',
        session_id: 'thread-a',
        data: { request_id: 'req-1', message: 'write_file: App/ui/Side1.json' },
      });
    });

    // Both calls see the request in the same render (e.g. a double-click);
    // the second clear must find it already gone and leave state untouched.
    await act(async () => {
      await Promise.all([
        result.current.respondToPermission('req-1', true),
        result.current.respondToPermission('req-1', true),
      ]);
    });

    expect(result.current.workflowStatusByThread['thread-a']?.permissionRequest).toBeUndefined();
    expect(result.current.workflowStatusByThread['thread-a']?.isActive).toBe(true);
  });

  it('keeps the permission prompt when sending the response fails', async () => {
    const threads = createThreadState({ selectedThreadId: 'thread-a' });
    const respondToPermission = vi.fn().mockRejectedValue(new Error('Hub disconnected'));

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
      respondToAssistantPermission: respondToPermission,
    });

    await act(async () => {
      await result.current.onSubmitMessage({
        role: MessageAuthor.User,
        content: 'Legg til en ny side',
        createdAt: new Date().toISOString(),
        allowAppChanges: false,
      });
    });

    await act(async () => {
      capturedOnAgentMessage!({
        type: 'permission_request',
        session_id: 'thread-a',
        data: { request_id: 'req-1', message: 'write_file: App/ui/Side1.json' },
      });
    });

    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    await act(async () => {
      await result.current.respondToPermission('req-1', true);
    });
    consoleError.mockRestore();

    expect(respondToPermission).toHaveBeenCalledWith(org, app, 'thread-a', {
      requestId: 'req-1',
      granted: true,
    });
    expect(result.current.workflowStatusByThread['thread-a']?.permissionRequest).toEqual({
      requestId: 'req-1',
      message: 'write_file: App/ui/Side1.json',
    });
  });

  it('does not send a permission response for an unknown request id', async () => {
    const threads = createThreadState({ selectedThreadId: 'thread-a' });
    const respondToPermission = vi.fn();

    mockUseAssistantWebSocket.mockReturnValue({
      connectionStatus: 'connected',
      onAgentMessage: vi.fn(),
    });
    mockUseCurrentBranchQuery.mockReturnValue({
      data: createMockCurrentBranchInfo(),
    } as UseQueryResult<CurrentBranchInfo>);

    const { result } = renderUseAssistantWorkflow(threads, {
      respondToAssistantPermission: respondToPermission,
    });

    await act(async () => {
      await result.current.respondToPermission('stale-request-id', true);
    });

    expect(respondToPermission).not.toHaveBeenCalled();
  });
});
