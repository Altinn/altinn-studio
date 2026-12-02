import { useMutation } from '@tanstack/react-query';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { ServerCodes } from 'app-shared/enums/ServerCodes';
import type { HttpError } from 'app-shared/utils/networking';

type StartAssistantWorkflowMutationArgs = { threadId: string; payload: FormData };

export const useStartAssistantWorkflowMutation = () => {
  const { startAssistantWorkflow } = useServicesContext();
  const { org, app } = useStudioEnvironmentParams();
  return useMutation({
    mutationFn: ({ threadId, payload }: StartAssistantWorkflowMutationArgs) =>
      startAssistantWorkflow(org, app, threadId, payload),
    meta: {
      // The chat explains that the app is too large for the assistant.
      hideDefaultError: (error: HttpError) =>
        error?.response?.status === ServerCodes.TooLargeContent,
    },
  });
};
