import { describe, expect, it, vi } from 'vitest';
import type { MockedFunction } from 'vitest';
import { act, waitFor } from '@testing-library/react';
import type { UserMessage, WorkflowEvent } from '@designer/assistant';
import { MessageAuthor } from '@designer/assistant';
import { app, org } from '@designer/testing/testids';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { repoStatus, repository } from 'app-shared/mocks/mocks';
import { QueryKey } from 'app-shared/types/QueryKey';
import { useAssistantWebSocket } from '../useAssistantWebSocket/useAssistantWebSocket';
import type { AssistantThreadState } from '../useAssistantThreads/useAssistantThreads';
import { createThreadState, renderUseAssistantWorkflow } from './testUtils';

vi.mock('../useAssistantWebSocket/useAssistantWebSocket');

const mockUseAssistantWebSocket = useAssistantWebSocket as MockedFunction<
  typeof useAssistantWebSocket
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

    const { result } = renderUseAssistantWorkflow(threads, {
      respondToAssistantPermission: respondToPermission,
    });

    await act(async () => {
      await result.current.respondToPermission('stale-request-id', true);
    });

    expect(respondToPermission).not.toHaveBeenCalled();
  });

  describe('the unshared changes dialog', () => {
    const appChangeMessage = (allowAppChanges: boolean): UserMessage => ({
      role: MessageAuthor.User,
      content: 'Oversett tekstene til engelsk',
      createdAt: new Date().toISOString(),
      allowAppChanges,
    });

    const renderWithRepoStatus = (
      threads: AssistantThreadState,
      queries: Partial<ServicesContextProps>,
      hasUncommittedChanges: boolean,
    ) => {
      const status = {
        ...repoStatus,
        contentStatus: hasUncommittedChanges
          ? [{ filePath: 'App/config/texts/resource.nb.json', fileStatus: 'ModifiedInWorkdir' }]
          : [],
      };
      const queryClient = createQueryClientMock();
      queryClient.setQueryData([QueryKey.RepoStatus, org, app], status);
      queryClient.setQueryData([QueryKey.RepoMetadata, org, app], {
        ...repository,
        permissions: { ...repository.permissions, push: true },
      });
      return renderUseAssistantWorkflow(
        threads,
        { getRepoStatus: vi.fn().mockResolvedValue(status), ...queries },
        queryClient,
      );
    };

    const renderWithChangesToShare = (
      startWorkflow: ServicesContextProps['startAssistantWorkflow'],
    ) => {
      mockUseAssistantWebSocket.mockReturnValue({
        connectionStatus: 'connected',
        onAgentMessage: vi.fn(),
      });
      return renderWithRepoStatus(
        createThreadState(),
        { startAssistantWorkflow: startWorkflow },
        true,
      );
    };

    const renderWithPermissionRequest = async (
      respondToPermission: ServicesContextProps['respondToAssistantPermission'],
      hasUncommittedChanges = true,
    ) => {
      let sendEvent: (event: WorkflowEvent) => void = () => {};
      mockUseAssistantWebSocket.mockReturnValue({
        connectionStatus: 'connected',
        onAgentMessage: vi.fn((callback) => {
          sendEvent = callback;
        }),
      });
      const { result } = renderWithRepoStatus(
        createThreadState({ selectedThreadId: 'thread-a' }),
        {
          startAssistantWorkflow: vi.fn().mockResolvedValue(undefined),
          respondToAssistantPermission: respondToPermission,
        },
        hasUncommittedChanges,
      );
      await act(() => result.current.onSubmitMessage(appChangeMessage(false)));
      await act(async () => {
        sendEvent({
          type: 'permission_request',
          session_id: 'thread-a',
          data: { request_id: 'req-1', message: 'write_file: App/ui/Side1.json' },
        });
      });
      return { result };
    };

    it('holds a message that may change the app', async () => {
      const startWorkflow = vi.fn().mockResolvedValue(undefined);
      const { result } = renderWithChangesToShare(startWorkflow);

      await act(() => result.current.onSubmitMessage(appChangeMessage(true)));

      expect(result.current.isActionHeld).toBe(true);
      expect(startWorkflow).not.toHaveBeenCalled();
    });

    it('sends a message that may not change the app', async () => {
      const startWorkflow = vi.fn().mockResolvedValue(undefined);
      const { result } = renderWithChangesToShare(startWorkflow);

      await act(() => result.current.onSubmitMessage(appChangeMessage(false)));

      expect(result.current.isActionHeld).toBe(false);
      expect(startWorkflow).toHaveBeenCalledTimes(1);
    });

    it('sends the held message when the user goes on', async () => {
      const startWorkflow = vi.fn().mockResolvedValue(undefined);
      const { result } = renderWithChangesToShare(startWorkflow);
      await act(() => result.current.onSubmitMessage(appChangeMessage(true)));

      act(() => result.current.sendHeldAction());

      expect(result.current.isActionHeld).toBe(false);
      await waitFor(() => expect(startWorkflow).toHaveBeenCalledTimes(1));
    });

    it('puts the text of the held message back in the input field when the user cancels', async () => {
      const startWorkflow = vi.fn().mockResolvedValue(undefined);
      const { result } = renderWithChangesToShare(startWorkflow);
      await act(() => result.current.onSubmitMessage(appChangeMessage(true)));

      act(() => result.current.cancelHeldAction());

      expect(result.current.isActionHeld).toBe(false);
      expect(result.current.cancelledMessageContent).toBe('Oversett tekstene til engelsk');
      expect(startWorkflow).not.toHaveBeenCalled();
    });

    it('holds a permission grant', async () => {
      const respondToPermission = vi.fn().mockResolvedValue(undefined);
      const { result } = await renderWithPermissionRequest(respondToPermission);

      await act(() => result.current.respondToPermission('req-1', true));

      expect(result.current.isActionHeld).toBe(true);
      expect(respondToPermission).not.toHaveBeenCalled();
    });

    it('sends the held permission grant and clears the prompt when the user goes on', async () => {
      const respondToPermission = vi.fn().mockResolvedValue(undefined);
      const { result } = await renderWithPermissionRequest(respondToPermission);
      await act(() => result.current.respondToPermission('req-1', true));

      act(() => result.current.sendHeldAction());

      expect(result.current.isActionHeld).toBe(false);
      await waitFor(() =>
        expect(
          result.current.workflowStatusByThread['thread-a']?.permissionRequest,
        ).toBeUndefined(),
      );
      expect(respondToPermission).toHaveBeenCalledWith(org, app, 'thread-a', {
        requestId: 'req-1',
        granted: true,
      });
    });

    it('sends nothing and keeps the prompt when the user cancels a held permission grant', async () => {
      const respondToPermission = vi.fn().mockResolvedValue(undefined);
      const { result } = await renderWithPermissionRequest(respondToPermission);
      await act(() => result.current.respondToPermission('req-1', true));

      act(() => result.current.cancelHeldAction());

      expect(result.current.isActionHeld).toBe(false);
      expect(result.current.cancelledMessageContent).toBeNull();
      expect(respondToPermission).not.toHaveBeenCalled();
      expect(result.current.workflowStatusByThread['thread-a']?.permissionRequest).toEqual({
        requestId: 'req-1',
        message: 'write_file: App/ui/Side1.json',
      });
    });

    it('sends a permission denial', async () => {
      const respondToPermission = vi.fn().mockResolvedValue(undefined);
      const { result } = await renderWithPermissionRequest(respondToPermission);

      await act(() => result.current.respondToPermission('req-1', false));

      expect(result.current.isActionHeld).toBe(false);
      expect(respondToPermission).toHaveBeenCalledWith(org, app, 'thread-a', {
        requestId: 'req-1',
        granted: false,
      });
    });

    it('sends a permission grant when the user has no changes to share', async () => {
      const respondToPermission = vi.fn().mockResolvedValue(undefined);
      const { result } = await renderWithPermissionRequest(respondToPermission, false);

      await act(() => result.current.respondToPermission('req-1', true));

      expect(result.current.isActionHeld).toBe(false);
      expect(respondToPermission).toHaveBeenCalledWith(org, app, 'thread-a', {
        requestId: 'req-1',
        granted: true,
      });
    });
  });
});
