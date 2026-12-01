import { describe, expect, it, vi } from 'vitest';
import { renderHookWithProviders } from '../../test/mocks';
import { useRemoveAppPolicyRuleMutation } from './useRemoveAppPolicyRuleMutation';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { app, org } from '@designer/testing/testids';

const ruleId = 'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:Task_1';

describe('useRemoveAppPolicyRuleMutation', () => {
  it('removes the rule and refetches the policy', async () => {
    const queryClient = createQueryClientMock();
    const invalidateQueries = vi.spyOn(queryClient, 'invalidateQueries');
    const { result } = renderHookWithProviders(
      {},
      queryClient,
    )(() => useRemoveAppPolicyRuleMutation(org, app)).renderHookResult;

    await result.current.mutateAsync(ruleId);

    expect(queriesMock.removeAppPolicyRule).toHaveBeenCalledWith(org, app, ruleId);
    expect(invalidateQueries).toHaveBeenCalledWith({ queryKey: [QueryKey.AppPolicy, org, app] });
  });
});
