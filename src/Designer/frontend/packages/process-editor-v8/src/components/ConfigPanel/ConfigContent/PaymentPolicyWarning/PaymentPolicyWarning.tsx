import React from 'react';
import { StudioAlert, StudioParagraph } from '@designer/components';
import { useTranslation } from 'react-i18next';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useAppPolicyQuery } from 'app-development/hooks/queries';
import { canUsersPayInTask } from 'app-development/utils/policy';
import { useBpmnContext } from '../../../../contexts/BpmnContext';
import { PolicyEditorLink } from '../EditPolicy';

export const PaymentPolicyWarning = (): React.ReactElement | null => {
  const { t } = useTranslation();
  const { org, app } = useStudioEnvironmentParams();
  const { bpmnDetails } = useBpmnContext();
  const { data: policy } = useAppPolicyQuery(org, app);

  if (!policy || canUsersPayInTask(policy.rules, { org, app, taskId: bpmnDetails.id })) return null;

  return (
    <StudioAlert data-color='warning'>
      <StudioParagraph data-size='sm' spacing>
        {t('process_editor.configuration_panel.payment_policy_missing_grant')}
      </StudioParagraph>
      <PolicyEditorLink />
    </StudioAlert>
  );
};
