import { toast } from 'react-toastify';
import type { createMemoryRouter } from 'react-router';

import { act, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import { getFormBootstrapMock } from 'src/__mocks__/getFormBootstrapMock';
import { defaultMockDataElementId, getInstanceWithProcessMock } from 'src/__mocks__/getInstanceDataMock';
import { defaultDataTypeMock } from 'src/__mocks__/getUiConfigMock';
import { createHttpErrorMock } from 'src/__mocks__/httpErrorMock';
import { Form } from 'src/components/form/Form';
import { ProcessWrapper } from 'src/components/process/ProcessWrapper';
import { InstanceProvider } from 'src/features/instance/InstanceContext';
import { useProcessNextOutsideFormProvider } from 'src/features/process/useProcessNext';
import { type BackendValidationIssue, BackendValidationSeverity } from 'src/features/validation';
import { InstanceRouter, renderWithDefaultProviders, renderWithInstanceAndLayout } from 'src/test/renderWithProviders';
import type { IInstanceWithProcess } from 'src/core/api-client/instance.api';
import type { AppMutations } from 'src/core/queries/types';
import type { IProcessWorkflow } from 'src/types/shared';

const doProcessNext = vi.fn<AppMutations['doProcessNext']>();

vi.mock('react-toastify', async () => {
  const actual = await vi.importActual<typeof import('react-toastify')>('react-toastify');
  return { ...actual, toast: Object.assign(vi.fn(), actual.toast) };
});

function getInstanceWithWorkflow(workflow?: IProcessWorkflow): IInstanceWithProcess {
  const instance = getInstanceWithProcessMock();
  instance.process.workflow = workflow;
  return instance;
}

function SubmitProbe() {
  const processNext = useProcessNextOutsideFormProvider();
  return (
    <button
      type='button'
      onClick={() => processNext.mutate()}
    >
      submit-probe
    </button>
  );
}

// setupTests makes window.logError throw, so unhandled workflow failures also fail these tests.
async function renderFailingProcessNext(
  errorBody: Record<string, unknown>,
  status: number,
  after?: IProcessWorkflow,
  query?: string,
) {
  let transitionAttempted = false;
  vi.mocked(doProcessNext).mockImplementation(async () => {
    transitionAttempted = true;
    throw createHttpErrorMock(status, errorBody);
  });

  await renderWithInstanceAndLayout({
    renderer: () => (
      <ProcessWrapper>
        <SubmitProbe />
      </ProcessWrapper>
    ),
    query,
    queries: { getInstance: async () => getInstanceWithWorkflow(transitionAttempted ? after : undefined) },
    mutations: { doProcessNext },
  });
}

describe('useProcessNext workflow error convergence', () => {
  beforeEach(() => {
    vi.mocked(doProcessNext).mockReset();
    vi.mocked(toast).mockClear();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('a 500 with workflowFailure is swallowed and converges on the failed screen', async () => {
    const user = userEvent.setup();
    await renderFailingProcessNext(
      {
        title: 'Something went wrong while moving to the next task.',
        detail: 'A workflow step failed while performing the process action.',
        workflowFailure: { kind: 'stepFailed', retryAction: 'resumeWorkflow' },
        processStateChanged: false,
      },
      500,
      { status: 'failed', targetTask: 'Task_2', failure: { kind: 'stepFailed' } },
    );

    await user.click(screen.getByRole('button', { name: 'submit-probe' }));

    expect(await screen.findByRole('heading', { name: /noe gikk galt/i })).toBeInTheDocument();
    expect(screen.getByText('Vis detaljer om feilen').closest('summary')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /prøv igjen/i })).not.toBeInTheDocument();
    expect(doProcessNext).toHaveBeenCalledTimes(1);
  });

  it('a 504 timeout with workflowFailure is swallowed and converges on the advancing screen', async () => {
    const user = userEvent.setup();
    await renderFailingProcessNext(
      {
        title: 'Something went wrong while moving to the next task.',
        detail: 'Timeout while waiting for workflows to complete.',
        workflowFailure: { kind: 'timeout' },
      },
      504,
      { status: 'processing', targetTask: 'Task_2' },
    );

    await user.click(screen.getByRole('button', { name: 'submit-probe' }));

    await waitFor(() => expect(screen.getByTestId('loader')).toHaveAttribute('data-reason', 'workflow-processing'));
    expect(screen.queryByRole('button', { name: /prøv igjen/i })).not.toBeInTheDocument();
  });

  it('a 409 while the task is still processing converges on the processing screen without an error', async () => {
    const user = userEvent.setup();
    await renderFailingProcessNext(
      {
        title: 'Task is still being processed.',
        detail: 'The current task is still being processed by the workflow engine.',
        processNextState: 'retrying',
      },
      409,
      { status: 'processing', targetTask: 'Task_2' },
    );

    await user.click(screen.getByRole('button', { name: 'submit-probe' }));

    await waitFor(() => expect(screen.getByTestId('loader')).toHaveAttribute('data-reason', 'workflow-processing'));
    expect(toast).not.toHaveBeenCalled();
  });

  it('a server error shows the localized retry message instead of its detail', async () => {
    vi.spyOn(window, 'logError').mockImplementation(() => {});
    const user = userEvent.setup();
    await renderFailingProcessNext(
      {
        title: 'The process could not move on from the current task.',
        detail: 'Could not decide where the process goes next.',
      },
      500,
      { status: 'idle' },
    );

    await user.click(screen.getByRole('button', { name: 'submit-probe' }));

    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({ props: { id: 'process_error.submit_error_please_retry' } }),
        expect.objectContaining({ type: 'error' }),
      ),
    );
    expect(screen.getByRole('button', { name: 'submit-probe' })).toBeInTheDocument();
  });

  it('a 409 for a concurrent transition shows its localized message instead of its detail', async () => {
    vi.spyOn(window, 'logError').mockImplementation(() => {});
    const user = userEvent.setup();
    await renderFailingProcessNext(
      {
        title: 'Concurrent process transition attempt.',
        detail: 'Another process transition was submitted from the same instance version.',
        processNextState: 'concurrentTransition',
      },
      409,
      { status: 'idle' },
    );

    await user.click(screen.getByRole('button', { name: 'submit-probe' }));

    await waitFor(() =>
      expect(toast).toHaveBeenCalledWith(
        expect.objectContaining({ props: { id: 'process_error.concurrent_transition' } }),
        expect.objectContaining({ type: 'error' }),
      ),
    );
  });

  it('a bodiless timeout uses the refetched processing state instead of showing a toast', async () => {
    vi.spyOn(window, 'logError').mockImplementation(() => {});
    const user = userEvent.setup();
    await renderFailingProcessNext({}, 504, { status: 'processing', targetTask: 'Task_2' });

    await user.click(screen.getByRole('button', { name: 'submit-probe' }));

    await waitFor(() => expect(screen.getByTestId('loader')).toHaveAttribute('data-reason', 'workflow-processing'));
    expect(toast).not.toHaveBeenCalled();
  });

  it('keeps the timeout toast in PDF mode where processing does not replace the form', async () => {
    vi.spyOn(window, 'logError').mockImplementation(() => {});
    const user = userEvent.setup();
    await renderFailingProcessNext({}, 504, { status: 'processing', targetTask: 'Task_2' }, 'pdf=1');

    await user.click(screen.getByRole('button', { name: 'submit-probe' }));

    await waitFor(() => expect(toast).toHaveBeenCalledTimes(1));
    expect(screen.queryByTestId('loader')).not.toBeInTheDocument();
  });
});

type RouterRef = { current: ReturnType<typeof createMemoryRouter> | undefined };
type ProcessNextResponse = Awaited<ReturnType<typeof doProcessNext>>;

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

function getSettledOnTask2(): IInstanceWithProcess {
  const instance = getInstanceWithProcessMock();
  instance.process.processTasks = [
    { altinnTaskType: 'data', elementId: 'Task_1' },
    { altinnTaskType: 'data', elementId: 'Task_2' },
  ];
  instance.process.currentTask!.elementId = 'Task_2';
  instance.process.currentTask!.name = 'Task_2';
  instance.process.workflow = { status: 'idle' };
  return instance;
}

function processNextResponse(data: IInstanceWithProcess): ProcessNextResponse {
  return {
    data,
    status: 200,
    headers: new Headers(),
  };
}

async function renderPendingProcessNext() {
  const pending = deferred<ProcessNextResponse>();
  let requestStarted = false;
  vi.mocked(doProcessNext).mockImplementation(() => {
    requestStarted = true;
    return pending.promise;
  });

  const routerRef: RouterRef = { current: undefined };
  await renderWithDefaultProviders({
    renderer: () => (
      <InstanceProvider>
        <ProcessWrapper>
          <SubmitProbe />
        </ProcessWrapper>
      </InstanceProvider>
    ),
    router: ({ children }) => <InstanceRouter routerRef={routerRef}>{children}</InstanceRouter>,
    waitUntilLoaded: false,
    queries: {
      getInstance: async () =>
        getInstanceWithWorkflow(requestStarted ? { status: 'processing', targetTask: 'Task_2' } : undefined),
    },
    mutations: { doProcessNext },
  });

  expect(await screen.findByRole('button', { name: 'submit-probe' })).toBeInTheDocument();
  return { pending, routerRef };
}

describe('useProcessNext while the request is pending', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.mocked(doProcessNext).mockReset();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('keeps the button visible until polling observes server-side processing', async () => {
    const { pending, routerRef } = await renderPendingProcessNext();

    act(() => screen.getByRole('button', { name: 'submit-probe' }).click());
    expect(screen.getByRole('button', { name: 'submit-probe' })).toBeInTheDocument();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(1_000);
    });
    await waitFor(() => expect(screen.getByTestId('loader')).toHaveAttribute('data-reason', 'workflow-processing'));
    expect(screen.queryByRole('button', { name: 'submit-probe' })).not.toBeInTheDocument();

    await act(async () => {
      pending.resolve(processNextResponse(getSettledOnTask2()));
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(routerRef.current!.state.location.pathname).toContain('/Task_2');
  });
});

describe('useProcessNext when a sign is refused', () => {
  // From a validator that does not run on save, so only the process/next response has it
  const issue: BackendValidationIssue = {
    customTextKey: 'Email error found on submit',
    field: 'Email',
    dataElementId: defaultMockDataElementId,
    severity: BackendValidationSeverity.Error,
    source: 'SlowValidator',
    noIncrementalUpdates: true,
  };

  beforeEach(() => {
    vi.mocked(doProcessNext).mockReset();
    vi.mocked(toast).mockClear();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  async function renderAndSubmit(action: 'sign' | 'confirm', error: ReturnType<typeof createHttpErrorMock>) {
    vi.mocked(doProcessNext).mockImplementation(async () => {
      throw error;
    });
    const user = userEvent.setup();
    const fetchFormBootstrapForInstance = vi.fn(async () =>
      getFormBootstrapMock((obj) => {
        const firstFetch = fetchFormBootstrapForInstance.mock.calls.length === 1;
        obj.dataModels[defaultDataTypeMock].initialData = {
          Email: firstFetch ? 'as the browser holds it' : 'as Storage holds it',
        };
        obj.layouts = {
          FormLayout: {
            data: {
              layout: [
                {
                  id: 'email',
                  type: 'Input',
                  textResourceBindings: { title: 'Email' },
                  dataModelBindings: { simpleBinding: { dataType: defaultDataTypeMock, field: 'Email' } },
                },
                {
                  id: 'submit',
                  type: 'ActionButton',
                  action,
                  buttonStyle: 'primary',
                  textResourceBindings: { title: 'Submit' },
                },
              ],
            },
          },
        };
      }),
    );

    await renderWithInstanceAndLayout({
      renderer: () => <Form />,
      queries: {
        getInstance: async () => {
          const instance = getInstanceWithProcessMock();
          instance.process.currentTask!.userActions = [{ id: action, authorized: true, type: 'ProcessAction' }];
          return instance;
        },
        fetchFormBootstrapForInstance,
      },
      mutations: { doProcessNext },
    });

    await user.click(screen.getByRole('button', { name: 'Submit' }));
    return { fetchFormBootstrapForInstance };
  }

  const refusedByValidation = () => createHttpErrorMock(409, { validationIssues: [issue] });

  // A sign of the task's own form data removes row ids and hidden data in Storage before validation, so the issues are
  // about the form data as Storage holds it, not as the browser does.
  it('loads the form again after validation refuses it, and shows the issues on it', async () => {
    const { fetchFormBootstrapForInstance } = await renderAndSubmit('sign', refusedByValidation());

    expect(await screen.findAllByText('Email error found on submit')).not.toHaveLength(0);
    expect(fetchFormBootstrapForInstance).toHaveBeenCalledTimes(2);
    expect(screen.getByRole('textbox', { name: 'Email' })).toHaveValue('as Storage holds it');
    expect(screen.getByRole('textbox', { name: 'Email' })).toBeInvalid();
  });

  it('keeps the form as it is when validation refuses another action', async () => {
    const { fetchFormBootstrapForInstance } = await renderAndSubmit('confirm', refusedByValidation());

    expect(await screen.findAllByText('Email error found on submit')).not.toHaveLength(0);
    expect(fetchFormBootstrapForInstance).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('textbox', { name: 'Email' })).toHaveValue('as the browser holds it');
    expect(screen.getByRole('textbox', { name: 'Email' })).toBeInvalid();
  });

  // The removal is saved before the sign, so a sign that then fails for another reason, such as a refused signature on
  // behalf of someone, leaves Storage holding other form data than the browser too.
  it.each([
    { action: 'sign', fetches: 2, email: 'as Storage holds it' },
    { action: 'confirm', fetches: 1, email: 'as the browser holds it' },
  ] as const)(
    'after a $action that fails otherwise, shows the error on the form $email',
    async ({ action, fetches, email }) => {
      vi.spyOn(window, 'logError').mockImplementation(() => {});
      const { fetchFormBootstrapForInstance } = await renderAndSubmit(action, createHttpErrorMock(500, {}));

      await waitFor(() =>
        expect(toast).toHaveBeenCalledWith(
          expect.objectContaining({ props: { id: 'process_error.submit_error_please_retry' } }),
          expect.objectContaining({ type: 'error' }),
        ),
      );
      expect(fetchFormBootstrapForInstance).toHaveBeenCalledTimes(fetches);
      await waitFor(() => expect(screen.getByRole('textbox', { name: 'Email' })).toHaveValue(email));
    },
  );
});
