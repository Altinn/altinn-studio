import { describe, expect, it } from 'vitest';
import { app, org } from '@designer/testing/testids';
import { repoStatus, repository } from 'app-shared/mocks/mocks';
import { QueryKey } from 'app-shared/types/QueryKey';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { renderHookWithProviders } from '../../../../test/mocks';
import { useCanShareUncommittedChanges } from './useCanShareUncommittedChanges';

describe('useCanShareUncommittedChanges', () => {
  it.each([
    { changed: true, canPush: true, expected: true },
    { changed: true, canPush: false, expected: false },
    { changed: false, canPush: true, expected: false },
  ])(
    'returns $expected when changed is $changed and canPush is $canPush',
    ({ changed, canPush, expected }) => {
      const queryClient = createQueryClientMock();
      queryClient.setQueryData([QueryKey.RepoStatus, org, app], {
        ...repoStatus,
        contentStatus: changed
          ? [{ filePath: 'App/config/texts/resource.nb.json', fileStatus: 'ModifiedInWorkdir' }]
          : [],
      });
      queryClient.setQueryData([QueryKey.RepoMetadata, org, app], {
        ...repository,
        permissions: { ...repository.permissions, push: canPush },
      });

      const { result } = renderHookWithProviders(
        {},
        queryClient,
      )(() => useCanShareUncommittedChanges()).renderHookResult;

      expect(result.current).toBe(expected);
    },
  );
});
