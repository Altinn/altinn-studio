import { useCallback } from 'react';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useResetRepositoryMutation } from 'app-shared/hooks/mutations/useResetRepositoryMutation';
import { useCheckoutBranchMutation } from 'app-shared/hooks/mutations/useCheckoutBranchMutation';

/** Removes the local changes in the repository and changes to the branch that the assistant pushed. */
export const useSwitchToPushedBranch = (): ((branch: string) => Promise<void>) => {
  const { org, app } = useStudioEnvironmentParams();
  const { mutateAsync: resetRepository } = useResetRepositoryMutation(org, app);
  const { mutateAsync: checkoutBranch } = useCheckoutBranchMutation(org, app);

  // A callback on `mutate` does not run after this hook unmounts. The reset is slow,
  // and the user can go to a different page before the checkout starts.
  return useCallback(
    async (branch: string) => {
      try {
        await resetRepository();
        await checkoutBranch(branch);
      } catch {
        // The mutation cache shows the error to the user, except for a checkout conflict.
      }
    },
    [resetRepository, checkoutBranch],
  );
};
