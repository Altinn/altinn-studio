import { useMutation } from '@tanstack/react-query';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { ServerCodes } from 'app-shared/enums/ServerCodes';
import { isHttpError } from 'app-shared/utils/networking';

// Designer sends the files of the app to the assistant, and refuses when they are too large.
export const isAppTooLargeError = (error: unknown): boolean =>
  isHttpError(error) && error.response?.status === ServerCodes.TooLargeContent;

type StartAssistantWorkflowMutationArgs = { threadId: string; payload: FormData };

export const useStartAssistantWorkflowMutation = () => {
  const { startAssistantWorkflow } = useServicesContext();
  const { org, app } = useStudioEnvironmentParams();
  return useMutation({
    mutationFn: ({ threadId, payload }: StartAssistantWorkflowMutationArgs) =>
      startAssistantWorkflow(org, app, threadId, payload),
    // The chat explains that the app is too large for the assistant.
    meta: { hideDefaultError: isAppTooLargeError },
  });
};
