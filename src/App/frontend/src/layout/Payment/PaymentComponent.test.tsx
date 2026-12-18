import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import { getInstanceWithProcessMock } from 'src/__mocks__/getInstanceDataMock';
import { paymentResponsePayload } from 'src/__mocks__/getPaymentPayloadMock';
import { createHttpErrorMock } from 'src/__mocks__/httpErrorMock';
import { PaymentInformationProvider } from 'src/core/queries/payment';
import { PaymentProvider } from 'src/features/payment/PaymentProvider';
import { PaymentStatus } from 'src/features/payment/types';
import { PaymentComponent } from 'src/layout/Payment/PaymentComponent';
import { renderGenericComponentTest } from 'src/test/renderWithProviders';
import type { RenderGenericComponentTestProps } from 'src/test/renderWithProviders';

const render = async ({ component, queries, mutations }: Partial<RenderGenericComponentTestProps<'Payment'>> = {}) =>
  await renderGenericComponentTest({
    type: 'Payment',
    queries,
    mutations,
    renderer: (props) => (
      <PaymentInformationProvider>
        <PaymentProvider>
          <PaymentComponent {...props} />
        </PaymentProvider>
      </PaymentInformationProvider>
    ),
    component: {
      textResourceBindings: { title: 'The payment title' },
      ...component,
    },
  });

const getPaymentInstance = async () =>
  getInstanceWithProcessMock((process) => {
    process.currentTask!.altinnTaskType = 'payment';
  });

describe('PaymentComponent', () => {
  it('offers only Next when Pay conflicts with a completed checkout', async () => {
    const user = userEvent.setup();
    vi.spyOn(window, 'logError').mockImplementation(() => {});
    let status = PaymentStatus.Created;
    await render({
      queries: {
        getInstance: getPaymentInstance,
        fetchPaymentInformationForTask: async () => ({ ...paymentResponsePayload, status }),
      },
      mutations: {
        doPerformAction: async () => {
          status = PaymentStatus.Paid;
          throw createHttpErrorMock(409, { error: { code: 'PaymentAlreadyCompleted' } });
        },
      },
    });

    await user.click(await screen.findByRole('button', { name: 'Betal' }));
    expect(await screen.findByRole('button', { name: 'Neste' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Betal' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Tilbake' })).not.toBeInTheDocument();
    expect(screen.queryByText(/Betalingen feilet/)).not.toBeInTheDocument();
  });

  it('refetches the instance when Pay conflicts, since another session may have moved the process on', async () => {
    const user = userEvent.setup();
    vi.spyOn(window, 'logError').mockImplementation(() => {});
    const getInstance = vi.fn(getPaymentInstance);
    await render({
      queries: {
        getInstance,
        fetchPaymentInformationForTask: async () => ({ ...paymentResponsePayload, status: PaymentStatus.Created }),
      },
      mutations: {
        doPerformAction: async () => {
          throw createHttpErrorMock(409, { title: 'Instance changed' });
        },
      },
    });

    const callsBeforePay = getInstance.mock.calls.length;
    await user.click(await screen.findByRole('button', { name: 'Betal' }));
    await waitFor(() => expect(getInstance.mock.calls.length).toBeGreaterThan(callsBeforePay));
  });

  it('offers Next when Back discovers payment has already completed', async () => {
    const user = userEvent.setup();
    const doProcessNext = vi
      .fn()
      .mockRejectedValueOnce(
        createHttpErrorMock(409, {
          validationIssues: [
            {
              code: 'PaymentAlreadyCompleted',
              source: 'PaymentTaskValidation',
              severity: 1,
              noIncrementalUpdates: true,
            },
          ],
        }),
      )
      .mockRejectedValue(createHttpErrorMock(409, { processNextState: 'retrying' }));
    await render({
      queries: {
        getInstance: getPaymentInstance,
        fetchPaymentInformationForTask: async () => ({
          ...paymentResponsePayload,
          status: doProcessNext.mock.calls.length ? PaymentStatus.Paid : PaymentStatus.Created,
        }),
      },
      mutations: { doProcessNext },
    });

    await user.click(await screen.findByRole('button', { name: 'Tilbake' }));
    const next = await screen.findByRole('button', { name: 'Neste' });
    expect(screen.queryByRole('button', { name: 'Betal' })).not.toBeInTheDocument();
    await user.click(next);
    await waitFor(() =>
      expect(doProcessNext).toHaveBeenLastCalledWith(expect.any(String), expect.any(String), 'confirm'),
    );
  });

  it.each([PaymentStatus.Cancelled, PaymentStatus.Failed])('allows retry and back after %s', async (status) => {
    await render({
      queries: {
        getInstance: getPaymentInstance,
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
