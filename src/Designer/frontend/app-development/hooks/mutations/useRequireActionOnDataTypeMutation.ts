import { useMutation } from '@tanstack/react-query';
import { useServicesContext } from 'app-shared/contexts/ServicesContext';
import type { HttpError } from 'app-shared/utils/networking';
import { ServerCodes } from 'app-shared/enums/ServerCodes';

type RequireActionOnDataTypePayload = {
  dataTypeId: string;
  action: string;
};

export const useRequireActionOnDataTypeMutation = (org: string, app: string) => {
  const { requireActionOnDataType } = useServicesContext();

  return useMutation({
    mutationFn: ({ dataTypeId, action }: RequireActionOnDataTypePayload) =>
      requireActionOnDataType(org, app, dataTypeId, action),
    meta: {
      // The data type is gone when its task was removed in the meantime.
      hideDefaultError: (error: HttpError) => error?.response?.status === ServerCodes.NotFound,
    },
  });
};
