import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import type { PolicyRule } from 'app-shared/types/Policy';
import { QueryKey } from 'app-shared/types/QueryKey';

export const useAddAppPolicyRuleMutation = (org: string, app: string) => {
  const queryClient = useQueryClient();
  const { addAppPolicyRule } = useServicesContext();

  return useMutation({
    mutationFn: (rule: PolicyRule) => addAppPolicyRule(org, app, rule),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: [QueryKey.AppPolicy, org, app] });
    },
  });
};
