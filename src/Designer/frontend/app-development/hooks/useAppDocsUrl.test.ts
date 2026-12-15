import { describe, expect, it } from 'vitest';
import { waitFor } from '@testing-library/react';
import { renderHookWithProviders } from 'app-shared/mocks/renderHookWithProviders';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { altinnDocsUrl } from 'app-shared/ext-urls';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { AppVersion } from 'app-shared/types/AppVersion';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { org, app } from '@designer/testing/testids';
import { useAppDocsUrl } from './useAppDocsUrl';

const paths = { v8: 'altinn-studio/v8/page/', v9: 'altinn-studio/v9/page/' };
const v8Url = altinnDocsUrl({ relativeUrl: paths.v8 });
const v9Url = altinnDocsUrl({ relativeUrl: paths.v9 });

describe('useAppDocsUrl', () => {
  it.each(['9.0.0', '9.0.0-rc.1', '10.0.0'])(
    'returns the v9 URL for backend version %s',
    (backendVersion) => {
      const { result } = renderAppDocsUrl({ version: { backendVersion, frontendVersion: '9' } });
      expect(result.current).toBe(v9Url);
    },
  );

  it('returns the v8 URL for a v8 app', () => {
    const { result } = renderAppDocsUrl({
      version: { backendVersion: '8.9.0', frontendVersion: '4.0.0' },
    });
    expect(result.current).toBe(v8Url);
  });

  it('returns the v8 URL while the version is loading', () => {
    const { result } = renderAppDocsUrl();
    expect(result.current).toBe(v8Url);
  });

  it('returns the v8 URL when the version cannot be fetched', async () => {
    const queryClient = createQueryClientMock();
    const { result } = renderAppDocsUrl({
      queryClient,
      queries: { getAppVersion: () => Promise.reject(new Error('Not found')) },
    });

    await waitFor(() =>
      expect(queryClient.getQueryState([QueryKey.AppVersion, org, app])?.status).toBe('error'),
    );
    expect(result.current).toBe(v8Url);
  });
});

type RenderOptions = {
  version?: AppVersion;
  queries?: Partial<ServicesContextProps>;
  queryClient?: ReturnType<typeof createQueryClientMock>;
};

const renderAppDocsUrl = ({
  version,
  queries = {},
  queryClient = createQueryClientMock(),
}: RenderOptions = {}) => {
  if (version) queryClient.setQueryData([QueryKey.AppVersion, org, app], version);

  return renderHookWithProviders(() => useAppDocsUrl(paths), {
    queryClient,
    queries,
    appRouteParams: { org, app },
  });
};
