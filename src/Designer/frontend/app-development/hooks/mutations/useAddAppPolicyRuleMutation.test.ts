import { describe, expect, it, vi } from 'vitest';
import { waitFor } from '@testing-library/react';
import { renderHookWithProviders } from '../../test/mocks';
import { useAddAppPolicyRuleMutation } from './useAddAppPolicyRuleMutation';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { app, org } from '@designer/testing/testids';
import type { PolicyRule } from 'app-shared/types/Policy';

const rule: PolicyRule = {
  ruleId:
    'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:service-owner@signature-access',
  description: 'Signature access',
  subject: ['urn:altinn:org:[org]'],
  actions: ['signature-access'],
  resources: [['urn:altinn:org:testOrg', 'urn:altinn:app:testApp']],
};

describe('useAddAppPolicyRuleMutation', () => {
  it('posts the rule and refetches the policy', async () => {
    const queryClient = createQueryClientMock();
    const invalidateQueries = vi.spyOn(queryClient, 'invalidateQueries');
    const { result } = renderHookWithProviders(
      {},
      queryClient,
    )(() => useAddAppPolicyRuleMutation(org, app)).renderHookResult;

    await result.current.mutateAsync(rule);

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(queriesMock.addAppPolicyRule).toHaveBeenCalledWith(org, app, rule);
    expect(invalidateQueries).toHaveBeenCalledWith({ queryKey: [QueryKey.AppPolicy, org, app] });
  });
});
