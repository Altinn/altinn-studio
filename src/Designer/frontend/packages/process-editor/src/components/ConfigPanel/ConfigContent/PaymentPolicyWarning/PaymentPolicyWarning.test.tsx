import { describe, expect, it } from 'vitest';
import { screen } from '@testing-library/react';
import type { Policy, PolicyRule } from 'app-shared/types/Policy';
import { PaymentPolicyBuilder } from 'app-development/utils/policy';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import { QueryKey } from 'app-shared/types/QueryKey';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { PaymentPolicyWarning } from './PaymentPolicyWarning';
import { renderWithProviders } from '../../../../../test/renderWithProviders';
import { mockBpmnDetails } from '../../../../../test/mocks/bpmnDetailsMock';
import { mockBpmnContextValue } from '../../../../../test/mocks/bpmnContextMock';

const taskId = 'Task_1';
const warningText = textMock('process_editor.configuration_panel.payment_policy_missing_grant');
const serviceOwnerRules = new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(taskId).rules;
const endUserRule: PolicyRule = {
  ruleId: 'urn:altinn:example:ruleid:1',
  description: '',
  subject: ['urn:altinn:rolecode:dagl'],
  actions: ['read', 'pay', 'confirm', 'reject'],
  resources: [['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]', `urn:altinn:task:${taskId}`]],
};

describe('PaymentPolicyWarning', () => {
  it('warns and links to the policy editor when no user can pay in the task', () => {
    renderPaymentPolicyWarning(serviceOwnerRules);

    expect(screen.getByText(warningText)).toBeInTheDocument();
    expect(
      screen.getByRole('link', {
        name: textMock('process_editor.configuration_panel.edit_policy_open_policy_editor_link'),
      }),
    ).toHaveAttribute('href', '/editor/testOrg/testApp/app-settings?currentTab=policy');
  });

  it('does not warn when the policy lets users pay in the task', () => {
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
  renderWithProviders(<PaymentPolicyWarning />, {
    queryClient,
    bpmnContextProps: {
      ...mockBpmnContextValue,
      bpmnDetails: { ...mockBpmnDetails, id: taskId, taskType: 'payment' },
    },
  });
};
