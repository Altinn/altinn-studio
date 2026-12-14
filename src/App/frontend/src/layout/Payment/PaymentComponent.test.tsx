import { screen } from '@testing-library/react';

import { getInstanceWithProcessMock } from 'src/__mocks__/getInstanceDataMock';
import { paymentResponsePayload } from 'src/__mocks__/getPaymentPayloadMock';
import { PaymentInformationProvider } from 'src/core/queries/payment';
import { PaymentContext } from 'src/features/payment/PaymentProvider';
import { PaymentStatus } from 'src/features/payment/types';
import { PaymentComponent } from 'src/layout/Payment/PaymentComponent';
import { renderGenericComponentTest } from 'src/test/renderWithProviders';
import type { RenderGenericComponentTestProps } from 'src/test/renderWithProviders';

const render = async ({ component, queries }: Partial<RenderGenericComponentTestProps<'Payment'>> = {}) =>
  await renderGenericComponentTest({
    type: 'Payment',
    queries,
    renderer: (props) => (
      <PaymentContext.Provider value={{ performPayment: () => {}, paymentError: null }}>
        <PaymentInformationProvider>
          <PaymentComponent {...props} />
        </PaymentInformationProvider>
      </PaymentContext.Provider>
    ),
    component: {
      textResourceBindings: { title: 'The payment title' },
      ...component,
    },
  });

describe('PaymentComponent', () => {
  it.each([PaymentStatus.Cancelled, PaymentStatus.Failed])('allows retry and back after %s', async (status) => {
    await render({
      queries: {
        getInstance: async () =>
          getInstanceWithProcessMock((process) => {
            process.currentTask!.altinnTaskType = 'payment';
          }),
        fetchPaymentInformationForTask: async () => ({ ...paymentResponsePayload, status }),
      },
    });
    expect(await screen.findByRole('button', { name: 'Tilbake' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Betal' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Neste' })).not.toBeInTheDocument();
  });

  it('should render the title and a help text button when a help text is set', async () => {
    await render({
      component: {
        textResourceBindings: { title: 'The payment title', help: 'this is the help text' },
      },
    });

    expect(screen.getByText('The payment title')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Hjelp/i })).toBeInTheDocument();
  });
});
