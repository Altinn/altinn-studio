import { describe, expect, it } from 'vitest';
import { renderHookWithProviders } from '../../test/mocks';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { useRequireActionOnDataTypeMutation } from './useRequireActionOnDataTypeMutation';
import { app, org } from '@designer/testing/testids';

describe('useRequireActionOnDataTypeMutation', () => {
  it('requires the action on the data type', async () => {
    const { result } = renderHookWithProviders()(() =>
      useRequireActionOnDataTypeMutation(org, app),
    ).renderHookResult;

    await result.current.mutateAsync({ dataTypeId: 'signature-1234', action: 'signature-access' });

    expect(queriesMock.requireActionOnDataType).toHaveBeenCalledWith(
      org,
      app,
      'signature-1234',
      'signature-access',
    );
  });
});
