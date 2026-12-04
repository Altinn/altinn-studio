import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import { QueryKey } from 'app-shared/types/QueryKey';

export const useRemoveAppPolicyRuleMutation = (org: string, app: string) => {
  const queryClient = useQueryClient();
  const { removeAppPolicyRule } = useServicesContext();

  return useMutation({
    mutationFn: (ruleId: string) => removeAppPolicyRule(org, app, ruleId),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: [QueryKey.AppPolicy, org, app] });
    },
  });
};
