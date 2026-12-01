import { screen, waitFor, within } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';

import { getFormBootstrapMock } from 'src/__mocks__/getFormBootstrapMock';
import { defaultMockDataElementId, getInstanceDataMock } from 'src/__mocks__/getInstanceDataMock';
import { defaultDataTypeMock } from 'src/__mocks__/getUiConfigMock';
import { createHttpErrorMock } from 'src/__mocks__/httpErrorMock';
import { Form } from 'src/components/form/Form';
import { useRefetchInitialValidations } from 'src/core/queries/backendValidation';
import { type BackendValidationIssue, BackendValidationSeverity } from 'src/features/validation';
import { useUpdateIncrementalValidations } from 'src/features/validation/backendValidation/useUpdateIncrementalValidations';
import { httpResponse, queryPromiseMock, renderWithInstanceAndLayout } from 'src/test/renderWithProviders';
import type { IDataModelMultiPatchResponse } from 'src/features/formData/types';

function makeIssue(field: string, text: string, source: string): BackendValidationIssue {
  return {
    customTextKey: text,
    field,
    dataElementId: defaultMockDataElementId,
    severity: BackendValidationSeverity.Error,
    source,
  };
}

const doProcessNext = queryPromiseMock('doProcessNext').mock;

function makeSaveResponse(
  data: object,
  validationIssues: IDataModelMultiPatchResponse['validationIssues'],
): IDataModelMultiPatchResponse {
  return {
    newDataModels: [{ dataElementId: defaultMockDataElementId, data }],
    validationIssues,
    instance: getInstanceDataMock((instance) => {
      instance.data[0].lastChanged = new Date().toISOString();
    }),
  };
}

function rejectProcessNext(validationIssues: BackendValidationIssue[]) {
  vi.mocked(doProcessNext).mockImplementationOnce(async () => {
    throw createHttpErrorMock(409, { validationIssues });
  });
}

// Saving attachment tags updates the validations from the validators that ran on that save
function SaveAttachmentTags() {
  const updateIncrementalValidations = useUpdateIncrementalValidations();
  return (
    <button
      onClick={() =>
        updateIncrementalValidations({
          AttachmentValidator: [makeIssue('Email', 'Missing attachment', 'AttachmentValidator')],
        })
      }
    >
      Save attachment tags
    </button>
  );
}

// Entering or leaving a subform fetches the validations again, without the validators that do not run on save
function RefetchValidations() {
  const refetchInitialValidations = useRefetchInitialValidations();
  return <button onClick={() => refetchInitialValidations()}>Refetch validations</button>;
}

describe('BackendValidation', () => {
  const render = async (initialIssues: BackendValidationIssue[] = []) =>
    await renderWithInstanceAndLayout({
      renderer: () => (
        <>
          <Form />
          <SaveAttachmentTags />
          <RefetchValidations />
        </>
      ),
      queries: {
        fetchFormBootstrapForInstance: async () =>
          getFormBootstrapMock((obj) => {
            obj.dataModels[defaultDataTypeMock].initialValidationIssues = initialIssues;
            obj.layouts = {
              FormLayout: {
                data: {
                  layout: [
                    {
                      id: 'phoneNumber',
                      type: 'Input',
                      textResourceBindings: { title: 'Phone number' },
                      dataModelBindings: { simpleBinding: { dataType: defaultDataTypeMock, field: 'PhoneNumber' } },
                    },
                    {
                      id: 'email',
                      type: 'Input',
                      textResourceBindings: { title: 'Email' },
                      dataModelBindings: { simpleBinding: { dataType: defaultDataTypeMock, field: 'Email' } },
                    },
                    {
                      id: 'submit',
                      type: 'Button',
                      textResourceBindings: { title: 'Submit' },
                    },
                  ],
                },
              },
            };
          }),
      },
      mutations: { doProcessNext },
    });

  it('keeps bootstrap field and component issues through unrelated saves and clears them when their validator runs', async () => {
    const user = userEvent.setup();
    const { mutations } = await render([
      makeIssue('PhoneNumber', 'Bootstrap field error', 'PhoneNumberValidator'),
      {
        ...makeIssue('PhoneNumber', 'Bootstrap component error', 'PhoneNumberValidator'),
        field: undefined,
        componentId: 'phoneNumber',
      },
    ]);
    await user.type(screen.getByRole('textbox', { name: 'Email' }), 'ola');
    await user.tab();
    await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1));
    mutations.doPatchMultipleFormData.resolve(
      httpResponse(makeSaveResponse({ Email: 'ola' }, [{ source: 'EmailValidator', issues: [] }])),
    );
    await user.click(screen.getByRole('button', { name: 'Save attachment tags' }));
    await screen.findAllByText('Missing attachment');
    expect(screen.getAllByText('Bootstrap field error')).toHaveLength(1);
    expect(screen.getAllByText('Bootstrap component error')).toHaveLength(1);

    await user.type(screen.getByRole('textbox', { name: 'Phone number' }), '12345678');
    await user.tab();
    await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(2));
    mutations.doPatchMultipleFormData.resolve(
      httpResponse(
        makeSaveResponse({ PhoneNumber: '12345678', Email: 'ola' }, [{ source: 'PhoneNumberValidator', issues: [] }]),
      ),
    );
    await waitFor(() => expect(screen.queryByText('Bootstrap field error')).not.toBeInTheDocument());
    expect(screen.queryByText('Bootstrap component error')).not.toBeInTheDocument();
  });

  it('should keep errors from a validator that did not run on the last save', async () => {
    const user = userEvent.setup();
    const { mutations } = await render();

    await user.type(screen.getByRole('textbox', { name: 'Phone number' }), '123');
    await user.tab();
    await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1));
    mutations.doPatchMultipleFormData.resolve(
      httpResponse(
        makeSaveResponse({ PhoneNumber: '123' }, [
          {
            source: 'PhoneNumberValidator',
            issues: [makeIssue('PhoneNumber', 'Invalid phone number', 'PhoneNumberValidator')],
          },
        ]),
      ),
    );
    await screen.findAllByText('Invalid phone number');

    // Only the email validator runs when the email changes
    await user.type(screen.getByRole('textbox', { name: 'Email' }), 'ola');
    await user.tab();
    await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(2));
    mutations.doPatchMultipleFormData.resolve(
      httpResponse(
        makeSaveResponse({ PhoneNumber: '123', Email: 'ola' }, [
          { source: 'EmailValidator', issues: [makeIssue('Email', 'Invalid email', 'EmailValidator')] },
        ]),
      ),
    );
    await screen.findAllByText('Invalid email');

    expect(screen.getAllByText('Invalid phone number')[0]).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Phone number' })).toBeInvalid();
  });

  it('should keep errors from earlier saves when attachment tags are saved', async () => {
    const user = userEvent.setup();
    const { mutations } = await render();

    await user.type(screen.getByRole('textbox', { name: 'Phone number' }), '123');
    await user.tab();
    await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1));
    mutations.doPatchMultipleFormData.resolve(
      httpResponse(
        makeSaveResponse({ PhoneNumber: '123' }, [
          {
            source: 'PhoneNumberValidator',
            issues: [makeIssue('PhoneNumber', 'Invalid phone number', 'PhoneNumberValidator')],
          },
        ]),
      ),
    );
    await screen.findAllByText('Invalid phone number');

    await user.click(screen.getByRole('button', { name: 'Save attachment tags' }));
    await screen.findAllByText('Missing attachment');

    expect(screen.getAllByText('Invalid phone number')[0]).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Phone number' })).toBeInvalid();
  });

  it('should remove errors from a validator that ran on the last save and found none', async () => {
    const user = userEvent.setup();
    const { mutations } = await render();

    await user.type(screen.getByRole('textbox', { name: 'Phone number' }), '123');
    await user.tab();
    await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1));
    mutations.doPatchMultipleFormData.resolve(
      httpResponse(
        makeSaveResponse({ PhoneNumber: '123' }, [
          {
            source: 'PhoneNumberValidator',
            issues: [makeIssue('PhoneNumber', 'Invalid phone number', 'PhoneNumberValidator')],
          },
        ]),
      ),
    );
    await screen.findAllByText('Invalid phone number');

    await user.type(screen.getByRole('textbox', { name: 'Phone number' }), '45678');
    await user.tab();
    await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(2));
    mutations.doPatchMultipleFormData.resolve(
      httpResponse(makeSaveResponse({ PhoneNumber: '12345678' }, [{ source: 'PhoneNumberValidator', issues: [] }])),
    );

    await waitFor(() => expect(screen.queryByText('Invalid phone number')).not.toBeInTheDocument());
    expect(screen.getByRole('textbox', { name: 'Phone number' })).toBeValid();
  });

  describe('issues from validators that do not run on save', () => {
    const submitAgainNote = 'Disse feilene blir først sjekket på nytt når du sender inn.';
    const defaultHeading = 'Du må rette disse feilene før du kan gå videre';
    const foundOnSubmitHeading = 'Disse feilene ble funnet da du sendte inn';
    const submitAgainMark = '(Sjekkes på nytt når du sender inn)';
    const markedInErrorReport = () => within(screen.getByTestId('ErrorReport')).queryAllByText(submitAgainMark);
    const rejectedIssues: BackendValidationIssue[] = [
      { ...makeIssue('PhoneNumber', 'Slow field error', 'SlowValidator'), noIncrementalUpdates: true },
      { ...makeIssue('PhoneNumber', 'Slow task error', 'SlowValidator'), field: undefined, noIncrementalUpdates: true },
      {
        ...makeIssue('PhoneNumber', 'Slow component error', 'SlowValidator'),
        field: undefined,
        componentId: 'phoneNumber',
        noIncrementalUpdates: true,
      },
      // Did not run on the save below, so it stays, and keeps the unbound errors shown
      { ...makeIssue('PhoneNumber', 'Fast task error', 'FastValidator'), field: undefined },
    ];

    async function submitRejectedThenSaveEmail(
      saveIssues: IDataModelMultiPatchResponse['validationIssues'] = [{ source: 'EmailValidator', issues: [] }],
    ) {
      const user = userEvent.setup();
      const rendered = await render();

      rejectProcessNext(rejectedIssues);
      await user.click(screen.getByRole('button', { name: 'Submit' }));
      await screen.findAllByText('Slow field error');

      await user.type(screen.getByRole('textbox', { name: 'Email' }), 'ola');
      await user.tab();
      await waitFor(() => expect(rendered.mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1));
      rendered.mutations.doPatchMultipleFormData.resolve(httpResponse(makeSaveResponse({ Email: 'ola' }, saveIssues)));

      return { user, ...rendered };
    }

    it('are not fetched again after a save', async () => {
      const { queries } = await submitRejectedThenSaveEmail();
      vi.mocked(queries.fetchBackendValidations).mockClear();

      // Long enough for a fetch debounced after the save to have started
      await new Promise((resolve) => setTimeout(resolve, 1500));
      expect(queries.fetchBackendValidations).not.toHaveBeenCalled();
    });

    it('are kept by the next save, each marked when other errors are shown too', async () => {
      await submitRejectedThenSaveEmail([
        { source: 'EmailValidator', issues: [makeIssue('Email', 'Invalid email', 'EmailValidator')] },
      ]);
      await screen.findAllByText('Invalid email');

      expect(screen.getAllByText('Slow field error').length).toBeGreaterThan(0);
      expect(screen.getAllByText('Slow task error').length).toBeGreaterThan(0);
      expect(screen.getAllByText('Slow component error').length).toBeGreaterThan(0);
      // Other errors need fixing before submit, so the usual heading stays, and each slow error is marked
      expect(screen.getByText(defaultHeading)).toBeInTheDocument();
      expect(screen.queryByText(submitAgainNote)).not.toBeInTheDocument();
      expect(markedInErrorReport()).toHaveLength(3);
      // Also on the field error and the component error, which both show on the phone number field
      expect(screen.getAllByText(submitAgainMark)).toHaveLength(5);
    });

    it('share one heading and note in the error report when all errors are checked again on submit', async () => {
      const user = userEvent.setup();
      await render();
      rejectProcessNext(rejectedIssues.filter((issue) => issue.noIncrementalUpdates));
      await user.click(screen.getByRole('button', { name: 'Submit' }));

      await screen.findByText(submitAgainNote);
      // The default heading would tell the user to correct errors they may already have corrected
      expect(screen.getByText(foundOnSubmitHeading)).toBeInTheDocument();
      expect(screen.queryByText(defaultHeading)).not.toBeInTheDocument();
      expect(markedInErrorReport()).toHaveLength(0);
      // Fields are still marked one by one
      expect(screen.getAllByText(submitAgainMark)).toHaveLength(2);
    });

    it('are kept when the other validators are fetched again', async () => {
      const user = userEvent.setup();
      const { queries } = await render();
      vi.mocked(queries.fetchBackendValidations).mockImplementation(async () => [
        makeIssue('Email', 'Refetched error', 'EmailValidator'),
      ]);
      rejectProcessNext(rejectedIssues);
      await user.click(screen.getByRole('button', { name: 'Submit' }));
      await screen.findAllByText('Slow field error');

      await user.click(screen.getByRole('button', { name: 'Refetch validations' }));

      await screen.findAllByText('Refetched error');
      expect(screen.getAllByText('Slow field error').length).toBeGreaterThan(0);
      expect(screen.getAllByText('Slow task error').length).toBeGreaterThan(0);
      expect(screen.queryByText('Fast task error')).not.toBeInTheDocument();
    });

    it('leave task errors to the validators that ran on the save', async () => {
      await submitRejectedThenSaveEmail([
        {
          source: 'EmailValidator',
          issues: [{ ...makeIssue('Email', 'New task error', 'EmailValidator'), field: undefined }],
        },
        { source: 'FastValidator', issues: [] },
      ]);

      await screen.findAllByText('New task error');
      expect(screen.queryByText('Fast task error')).not.toBeInTheDocument();
    });

    it('are removed when process/next no longer reports them', async () => {
      const { user } = await submitRejectedThenSaveEmail();

      rejectProcessNext(rejectedIssues.filter((issue) => !issue.noIncrementalUpdates));
      await user.click(screen.getByRole('button', { name: 'Submit' }));

      await waitFor(() => expect(screen.queryByText('Slow field error')).not.toBeInTheDocument());
      expect(screen.queryByText('Slow task error')).not.toBeInTheDocument();
      expect(screen.queryByText(submitAgainMark)).not.toBeInTheDocument();
      expect(screen.getAllByText('Fast task error').length).toBeGreaterThan(0);
    });
  });
});
