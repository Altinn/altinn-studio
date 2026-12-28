import { describe, expect, it } from 'vitest';
import { renderHookWithProviders } from '../../../../test/mocks';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { AppVersion } from 'app-shared/types/AppVersion';
import { app, org } from '@designer/testing/testids';
import { assistantDocsUrls, useAssistantDocsUrl } from './useAssistantDocsUrl';

describe('useAssistantDocsUrl', () => {
  it('should return the v9 docs for a v9 app', () => {
    const { result } = renderUseAssistantDocsUrl({
      frontendVersion: '9.0.0',
      backendVersion: '9.0.0',
    });

    expect(result.current).toBe(assistantDocsUrls.v9);
  });

  it('should return the v8 docs for a v8 app', () => {
    const { result } = renderUseAssistantDocsUrl({
      frontendVersion: '4.20.0',
      backendVersion: '8.6.0',
    });

    expect(result.current).toBe(assistantDocsUrls.v8);
  });

  it('should return the v8 docs while the version is unknown', () => {
    const { result } = renderUseAssistantDocsUrl();

    expect(result.current).toBe(assistantDocsUrls.v8);
  });
});

const renderUseAssistantDocsUrl = (version?: AppVersion) => {
  const queryClient = createQueryClientMock();
  if (version) queryClient.setQueryData([QueryKey.AppVersion, org, app], version);
  const { renderHookResult } = renderHookWithProviders(
    {},
    queryClient,
  )(() => useAssistantDocsUrl(org, app));
  return renderHookResult;
};
