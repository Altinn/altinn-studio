import { useCallback } from 'react';

import { Button } from '@app/form-component';
import { Expressions } from '@app/layout-contract/generated/expressions.generated';
import { Alert } from '@digdir/designsystemet-react';

import { useInstanceDataQuery } from 'src/core/queries/instance';
import { usePaymentInformation } from 'src/core/queries/payment';
import { useIsAnyProcessing } from 'src/core/queries/processing';
import { usePollingWithBackoff } from 'src/core/queries/usePollingWithBackoff';
import { useOptimisticallyUpdateProcess, useProcessQuery } from 'src/features/instance/useProcessQuery';
import { Lang } from 'src/features/language/Lang';
import { useLanguage } from 'src/features/language/useLanguage';
import { usePayment } from 'src/features/payment/PaymentProvider';
import { PaymentStatus } from 'src/features/payment/types';
import { useProcessNext } from 'src/features/process/useProcessNext';
import { useIsSubformPage } from 'src/hooks/navigation';
import { useNavigateToTask } from 'src/hooks/useNavigatePage';
import { ComponentStructureWrapper } from 'src/layout/ComponentStructureWrapper';
import classes from 'src/layout/Payment/PaymentComponent.module.css';
import { PaymentDetailsTable } from 'src/layout/PaymentDetails/PaymentDetailsTable';
import { TaskKeys } from 'src/routesBuilder';
import { useComponentConfig } from 'src/utils/layout/hooks';
import { useEvalOptionalText } from 'src/utils/layout/useEvalExpression';
import type { PropsFromGenericComponent } from 'src/layout';

export const PaymentComponent = ({ baseComponentId }: PropsFromGenericComponent<'Payment'>) => {
  const { langAsString } = useLanguage();
  const { mutate: processConfirm, isPending: isConfirming } = useProcessNext({ action: 'confirm' });
  const { mutate: processReject, isPending: isRejecting } = useProcessNext({ action: 'reject' });
  const isAnyProcessing = useIsAnyProcessing();
  const paymentInfo = usePaymentInformation();
  const { performPayment, paymentError } = usePayment();
  const config = useComponentConfig(baseComponentId, 'Payment');
  const title = useEvalOptionalText(config.textResourceBindings?.title, Expressions.Payment.textResourceBindings.title);
  const description = useEvalOptionalText(
    config.textResourceBindings?.description,
    Expressions.Payment.textResourceBindings.description,
  );
  const help = useEvalOptionalText(config.textResourceBindings?.help, Expressions.Payment.textResourceBindings.help);

  const { data: process, refetch: reFetchProcessData } = useProcessQuery();
  const navigateToTask = useNavigateToTask();
  const optimisticallyUpdateProcess = useOptimisticallyUpdateProcess();
  const reFetchInstanceData = useInstanceDataQuery({ enabled: false }).refetch;
  if (useIsSubformPage()) {
    throw new Error('Cannot use PaymentComponent in a subform');
  }
  const canRetry =
    paymentInfo?.status === PaymentStatus.Created ||
    paymentInfo?.status === PaymentStatus.Cancelled ||
    paymentInfo?.status === PaymentStatus.Failed ||
    !!paymentError;
  const disabled = isAnyProcessing || isConfirming || isRejecting;
  const navigateBasedOnProcess = useCallback(
    async (shouldConfirmIfNoNavigate: boolean) => {
      if (!(paymentInfo?.status === PaymentStatus.Paid || paymentInfo?.status === PaymentStatus.Skipped)) {
        return;
      }
      const result = await reFetchProcessData();
      if (!result.data) {
        return;
      }
      let navigateTo: undefined | string;
      if (result.data.ended) {
        navigateTo = TaskKeys.ProcessEnd;
      } else if (
        result.data.currentTask?.elementId &&
        result.data.currentTask.elementId !== process?.currentTask?.elementId
      ) {
        navigateTo = result.data.currentTask.elementId;
      }
      if (navigateTo) {
        optimisticallyUpdateProcess(result.data);
        await reFetchInstanceData();
        navigateToTask(navigateTo);
      } else if (shouldConfirmIfNoNavigate) {
        processConfirm();
      }
    },
    [
      reFetchProcessData,
      paymentInfo?.status,
      process?.currentTask?.elementId,
      optimisticallyUpdateProcess,
      reFetchInstanceData,
      navigateToTask,
      processConfirm,
    ],
  );
  const handleNextClick = async () => {
    await navigateBasedOnProcess(true);
  };
  const goToCurrentTask = useCallback(async () => {
    await navigateBasedOnProcess(false);
  }, [navigateBasedOnProcess]);
  usePollingWithBackoff(goToCurrentTask);
  return (
    <ComponentStructureWrapper baseComponentId={baseComponentId}>
      <div className={classes.paymentContainer}>
        <PaymentDetailsTable
          orderDetails={paymentInfo?.orderDetails}
          tableTitle={title}
          description={description}
          help={help}
        />
        <div className={classes.alertContainer}>
          {(paymentInfo?.status === PaymentStatus.Failed || paymentError) && (
            <Alert data-color='warning'>
              <Lang id='payment.alert.failed' />
            </Alert>
          )}
          {paymentInfo?.status === PaymentStatus.Paid && (
            <Alert data-color='info'>
              <Lang id='payment.alert.paid' />
            </Alert>
          )}
        </div>
        <div className={classes.buttonContainer}>
          {canRetry && (
            <>
              <Button
                variant='secondary'
                disabled={disabled}
                isLoading={isRejecting}
                loadingLabel={langAsString('general.loading')}
                onClick={() => processReject()}
              >
                <Lang id='general.back' />
              </Button>
              <Button
                color='success'
                disabled={disabled}
                onClick={performPayment}
              >
                <Lang id='payment.pay' />
              </Button>
            </>
          )}
          {(paymentInfo?.status === PaymentStatus.Paid || paymentInfo?.status === PaymentStatus.Skipped) && (
            <Button
              variant='secondary'
              disabled={disabled}
              isLoading={isConfirming}
              loadingLabel={langAsString('general.loading')}
              onClick={handleNextClick}
            >
              <Lang id='general.next' />
            </Button>
          )}
        </div>
      </div>
    </ComponentStructureWrapper>
  );
};
