import { describe, expect, it, vi } from 'vitest';
import type { Mock } from 'vitest';
import type { ReactNode } from 'react';
import type { Query } from '@tanstack/react-query';
import { QueryKey } from 'app-shared/types/QueryKey';
import { screen, waitFor } from '@testing-library/react';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { useWebSocket } from 'app-shared/hooks/useWebSocket';
import { syncEntityUpdateWebSocketHub, syncEventsWebSocketHub } from 'app-shared/api/paths';
import { WSConnector } from 'app-shared/websockets/WSConnector';
import type { SyncError, SyncSuccess } from 'app-shared/types/api/SyncResponses';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { app, org } from '@designer/testing/testids';
import { SyncSuccessQueriesInvalidator } from 'app-shared/queryInvalidator/SyncSuccessQueriesInvalidator';
import { WebSocketSyncWrapper } from './WebSocketSyncWrapper';
import { renderWithProviders } from '../../test/testUtils';
import { APP_DEVELOPMENT_BASENAME } from 'app-shared/constants';
import type { EntityUpdated } from 'app-shared/types/api/EntityUpdated';
import { EntityUpdatedQueriesInvalidator } from 'app-shared/queryInvalidator/EntityUpdatedQueriesInvalidator';

vi.mock('app-shared/hooks/useWebSocket', () => ({
  useWebSocket: vi.fn(),
}));

describe('WebSocketSyncWrapper', () => {
  it('should call useWebSocket with the correct parameters', () => {
    (useWebSocket as Mock).mockReturnValue({ onWSMessageReceived: vi.fn() });
    renderWebSocketSyncWrapper();

    expect(useWebSocket).toHaveBeenCalledWith({
      clientsName: ['FileSyncSuccess', 'FileSyncError', 'EntityUpdated'],
      webSocketUrls: [syncEntityUpdateWebSocketHub(), syncEventsWebSocketHub()],
      webSocketConnector: WSConnector,
      onWSMessageReceived: expect.any(Function),
    });
  });

  it('should invoke mockOnWSMessageReceived when error occur and display error message to the user', async () => {
    const syncErrorMock: SyncError = {
      errorCode: 'applicationMetadataTaskIdSyncError',
      source: {
        name: '',
        path: '',
      },
      details: '',
    };

    (useWebSocket as Mock).mockImplementation(({ onWSMessageReceived }) => {
      onWSMessageReceived(syncErrorMock);
    });

    renderWebSocketSyncWrapper();

    await screen.findByText(textMock('process_editor.sync_error_application_metadata_task_id'));
  });

  it('should invalidate query cache to the updated file when mockOnWSMessageReceived is invoked with success details', async () => {
    const syncSuccessMock: SyncSuccess = {
      source: {
        name: 'applicationMetadata.json',
        path: '/fake/path/applicationMetadata.json',
      },
    };

    const queryClientMock = createQueryClientMock();
    const invalidator = SyncSuccessQueriesInvalidator.getInstance(queryClientMock, org, app);

    invalidator.invalidateQueriesByFileLocation = vi.fn();

    (useWebSocket as Mock).mockImplementation(({ onWSMessageReceived }) => {
      onWSMessageReceived(syncSuccessMock);
    });

    renderWebSocketSyncWrapper();
    await waitFor(() => {
      expect(invalidator.invalidateQueriesByFileLocation).toHaveBeenCalledWith(
        syncSuccessMock.source.name,
      );
    });
  });

  it('should invalidate entity queries by resourceName when a message with resourceName is received', async () => {
    const entityUpdateMock: EntityUpdated = {
      resourceName: 'entityResourceName',
    };
    const queryClientMock = createQueryClientMock();
    const invalidator = EntityUpdatedQueriesInvalidator.getInstance(queryClientMock, org, app);
    invalidator.invalidateQueriesByResourceName = vi.fn();

    (useWebSocket as Mock).mockImplementation(({ onWSMessageReceived }) => {
      onWSMessageReceived(entityUpdateMock);
    });

    renderWebSocketSyncWrapper();

    await waitFor(() => {
      expect(invalidator.invalidateQueriesByResourceName).toHaveBeenCalledWith(
        entityUpdateMock.resourceName,
      );
    });
  });

  it('should invalidate the queries of the app when its working copy changed', async () => {
    const entityUpdateMock: EntityUpdated = { resourceName: 'WorkingCopy' };
    const queryClient = createQueryClientMock();
    queryClient.invalidateQueries = vi.fn();
    const invalidator = EntityUpdatedQueriesInvalidator.getInstance(queryClient, org, app);
    invalidator.invalidateQueriesByResourceName = vi.fn();

    (useWebSocket as Mock).mockImplementation(({ onWSMessageReceived }) => {
      onWSMessageReceived(entityUpdateMock);
    });

    renderWebSocketSyncWrapper(queryClient);

    await waitFor(() => expect(queryClient.invalidateQueries).toHaveBeenCalledTimes(1));
    const [{ predicate }] = (queryClient.invalidateQueries as Mock).mock.calls[0];
    const isInvalidated = (queryKey: string[]) => predicate({ queryKey } as unknown as Query);
    expect(isInvalidated([QueryKey.TextResources, org, app])).toBe(true);
    expect(isInvalidated([QueryKey.TextResources, org, 'other-app'])).toBe(false);
    expect(isInvalidated([QueryKey.CurrentUser])).toBe(false);
    expect(invalidator.invalidateQueriesByResourceName).not.toHaveBeenCalled();
  });
});

const mockChildren: ReactNode = <div></div>;

const renderWebSocketSyncWrapper = (queryClient = createQueryClientMock()) => {
  return renderWithProviders(<WebSocketSyncWrapper>{mockChildren}</WebSocketSyncWrapper>, {
    queryClient,
    startUrl: `${APP_DEVELOPMENT_BASENAME}/${org}/${app}`,
  });
};
