import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import type { Policy, PolicyRule } from 'app-shared/types/Policy';
import { PaymentPolicyBuilder } from 'app-development/utils/policy';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import { TestAppRouter } from '@designer/testing/testRoutingUtils';
import { ServicesContextProvider } from 'app-shared/contexts/ServicesContext';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { BpmnContext } from '../../../../contexts/BpmnContext';
import { mockBpmnContextValue } from '../../../../../test/mocks/bpmnContextMock';
import { mockBpmnDetails } from '../../../../../test/mocks/bpmnDetailsMock';
import { PaymentPolicyWarning } from './PaymentPolicyWarning';

const taskId = 'Task_1';
const warningText = textMock('process_editor.configuration_panel.payment_policy_missing_grant');
const serviceOwnerRules = new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(taskId).rules;
const endUserRule: PolicyRule = {
  ruleId: 'urn:altinn:example:ruleid:1',
  description: '',
  subject: ['urn:altinn:rolecode:dagl'],
  actions: ['read', 'pay', 'confirm', 'reject'],
  resources: [['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]']],
};

describe('PaymentPolicyWarning', () => {
  it('warns when no user can pay in the task', () => {
    renderPaymentPolicyWarning(serviceOwnerRules);
    expect(screen.getByText(warningText)).toBeInTheDocument();
  });

  it('does not warn when the policy lets users pay in the whole app', () => {
    renderPaymentPolicyWarning([...serviceOwnerRules, endUserRule]);
    expect(screen.queryByText(warningText)).not.toBeInTheDocument();
  });
});

const renderPaymentPolicyWarning = (rules: PolicyRule[]) => {
  const policy: Policy = {
    rules,
    requiredAuthenticationLevelEndUser: '3',
    requiredAuthenticationLevelOrg: '3',
  };
  const queryClient = createQueryClientMock();
  queryClient.setQueryData([QueryKey.AppPolicy, org, app], policy);
  render(
    <TestAppRouter>
      <ServicesContextProvider {...queriesMock} client={queryClient}>
        <BpmnContext.Provider
          value={{
            ...mockBpmnContextValue,
            bpmnDetails: { ...mockBpmnDetails, id: taskId, taskType: 'payment' },
          }}
        >
          <PaymentPolicyWarning />
        </BpmnContext.Provider>
      </ServicesContextProvider>
    </TestAppRouter>,
  );
};
