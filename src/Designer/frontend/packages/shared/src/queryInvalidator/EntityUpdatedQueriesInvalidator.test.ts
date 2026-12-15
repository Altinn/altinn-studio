import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { Mock } from 'vitest';
import { QueryClient } from '@tanstack/react-query';
import type { Query } from '@tanstack/react-query';
import { EntityUpdatedQueriesInvalidator } from './EntityUpdatedQueriesInvalidator';
import { QueryKey } from 'app-shared/types/QueryKey';
import { waitFor } from '@testing-library/react';
import { org, app } from '@designer/testing/testids';

vi.mock('@tanstack/react-query');

describe('EntityUpdatedQueriesInvalidator', () => {
  let queryClientMock: QueryClient;

  beforeEach(async () => {
    EntityUpdatedQueriesInvalidator.resetInstance();
    queryClientMock = new QueryClient();
    queryClientMock.invalidateQueries = vi.fn();
  });

  it('should invalidate query cache only once when invalidateQueriesByResourceName is called for a resource', async () => {
    const queriesInvalidator = EntityUpdatedQueriesInvalidator.getInstance(
      queryClientMock,
      org,
      app,
    );

    const resourceName = 'Deployment';
    queriesInvalidator.invalidateQueriesByResourceName(resourceName);
    queriesInvalidator.invalidateQueriesByResourceName(resourceName);

    await waitFor(() =>
      expect(queryClientMock.invalidateQueries).toHaveBeenCalledWith({
        queryKey: [QueryKey.AppDeployments, org, app],
      }),
    );
    expect(queryClientMock.invalidateQueries).toHaveBeenCalledTimes(1);
  });

  it('should not invalidate query cache when invalidateQueriesByResourceName is called with an unknown resource name', async () => {
    const queriesInvalidator = EntityUpdatedQueriesInvalidator.getInstance(
      queryClientMock,
      org,
      app,
    );

    const resourceName = 'UnknownResource';
    queriesInvalidator.invalidateQueriesByResourceName(resourceName);

    await new Promise((resolve) => setTimeout(resolve, 501));
    expect(queryClientMock.invalidateQueries).not.toHaveBeenCalled();
  });

  it('should invalidate queries with correct cache keys when invalidateQueriesByResourceName is called for a known resource', async () => {
    const queriesInvalidator = EntityUpdatedQueriesInvalidator.getInstance(
      queryClientMock,
      org,
      app,
    );

    const resourceName = 'Deployment';
    queriesInvalidator.invalidateQueriesByResourceName(resourceName);

    await waitFor(() => {
      expect(queryClientMock.invalidateQueries).toHaveBeenCalledWith({
        queryKey: [QueryKey.AppDeployments, org, app],
      });
    });
    expect(queryClientMock.invalidateQueries).toHaveBeenCalledTimes(1);
  });

  it('should handle multiple resource invalidations correctly', async () => {
    const queriesInvalidator = EntityUpdatedQueriesInvalidator.getInstance(
      queryClientMock,
      org,
      app,
    );

    queriesInvalidator.invalidateQueriesByResourceName('Deployment');
    queriesInvalidator.invalidateQueriesByResourceName('Deployment'); // Same resource, should be called once
    queriesInvalidator.invalidateQueriesByResourceName('UnknownResource'); // Should do nothing

    await waitFor(() => {
      expect(queryClientMock.invalidateQueries).toHaveBeenCalledWith({
        queryKey: [QueryKey.AppDeployments, org, app],
      });
    });

    expect(queryClientMock.invalidateQueries).toHaveBeenCalledTimes(1);
  });

  it('should invalidate every query of the app once when its working copy changed', async () => {
    const queriesInvalidator = EntityUpdatedQueriesInvalidator.getInstance(
      queryClientMock,
      org,
      app,
    );

    queriesInvalidator.invalidateQueriesByResourceName('WorkingCopy');
    queriesInvalidator.invalidateQueriesByResourceName('WorkingCopy');

    await waitFor(() => expect(queryClientMock.invalidateQueries).toHaveBeenCalledTimes(1));
    const [{ predicate }] = (queryClientMock.invalidateQueries as Mock).mock.calls[0];
    const isInvalidated = (queryKey: string[]) => predicate({ queryKey } as unknown as Query);
    expect(isInvalidated([QueryKey.RepoStatus, org, app])).toBe(true);
    expect(isInvalidated([QueryKey.TextResources, org, app])).toBe(true);
    expect(isInvalidated([QueryKey.TextResources, org, 'other-app'])).toBe(false);
    expect(isInvalidated([QueryKey.CurrentUser])).toBe(false);
  });
});
