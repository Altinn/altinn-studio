import { useMutation, useQueryClient } from '@tanstack/react-query';
import type { HttpError } from '@studio/http-client';

import { useAppMutations } from 'src/core/queries/AppQueriesProvider';
import { mutationResult } from 'src/core/queries/mutationResult';
import {
  OrderDetailsProvider,
  useOrderDetails,
  useRefetchOrderDetails,
} from 'src/core/queries/payment/OrderDetailsProvider';
import { paymentQueryKeys } from 'src/core/queries/payment/payment.queries';
import { PaymentInformationProvider, usePaymentInformation } from 'src/core/queries/payment/PaymentInformationProvider';
import { useCurrentLanguage } from 'src/features/language/LanguageProvider';

export function useInvalidatePaymentInformation(instanceId?: string) {
  const queryClient = useQueryClient();
  return () => queryClient.invalidateQueries({ queryKey: paymentQueryKeys.informationForInstance(instanceId) });
}

export const usePerformPayActionMutation = (partyId?: string, instanceGuid?: string) => {
  const refreshPayment = useInvalidatePaymentInformation(`${partyId}/${instanceGuid}`);
  const { doPerformAction } = useAppMutations();
  const selectedLanguage = useCurrentLanguage();
  const mutation = useMutation({
    mutationKey: ['performPayAction', partyId, instanceGuid],
    mutationFn: async () => {
      if (partyId && instanceGuid) {
        return await doPerformAction(partyId, instanceGuid, { action: 'pay' }, selectedLanguage);
      }
    },
    onError: (error: HttpError) => {
      window.logError('Error performing pay action', error);
      if (error.response?.status === 409) {
        return refreshPayment();
      }
    },
    onSuccess: (data) => {
      if (data?.redirectUrl) {
        window.location.assign(data.redirectUrl);
      } else {
        return refreshPayment();
      }
    },
  });
  return mutationResult(mutation);
};

export {
  PaymentInformationProvider,
  usePaymentInformation,
  OrderDetailsProvider,
  useOrderDetails,
  useRefetchOrderDetails,
};
