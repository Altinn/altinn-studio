import { describe, expect, it, vi } from 'vitest';
import type { Mock } from 'vitest';
import { act, render, screen, waitFor } from '@testing-library/react';
import { ProcessEditor } from './ProcessEditor';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import { TestAppRouter } from '@designer/testing/testRoutingUtils';
import { ServicesContextProvider } from 'app-shared/contexts/ServicesContext';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { useBpmnContext } from './contexts/BpmnContext';
import type { BpmnContextProvider } from './contexts/BpmnContext';
import type { BpmnApiContextProps, BpmnApiContextProvider } from './contexts/BpmnApiContext';
import type * as React from 'react';
import { createApiErrorMock } from 'app-shared/mocks/apiErrorMock';
import { ServerCodes } from 'app-shared/enums/ServerCodes';
import { toast } from 'react-toastify';
import { getMockBpmnElementForTask } from '../test/mocks/bpmnDetailsMock';
import { BpmnModelerInstance } from './utils/bpmnModeler/BpmnModelerInstance';
import type { TaskEvent } from './types/TaskEvent';
import type { Policy } from 'app-shared/types/Policy';

const mockBpmnXml: string = `<?xml version="1.0" encoding="UTF-8"?></xml>`;

const mockBpmnContextProps = vi.fn();
vi.mock('./contexts/BpmnContext', async () => {
  const actual = await vi.importActual<{ BpmnContextProvider: typeof BpmnContextProvider }>(
    './contexts/BpmnContext',
  );
  const { createElement } = await vi.importActual<typeof React>('react');
  return {
    ...actual,
    useBpmnContext: vi.fn(),
    BpmnContextProvider: (props: React.ComponentProps<typeof BpmnContextProvider>) => {
      mockBpmnContextProps(props);
      return createElement(actual.BpmnContextProvider, props);
    },
  };
});

vi.mock('./components/Canvas', () => ({
  Canvas: () => <div></div>,
}));

vi.mock('app-shared/utils/featureToggleUtils', () => ({
  shouldDisplayFeature: vi.fn().mockReturnValue(true),
}));

const mockBpmnApiContextProps = vi.fn();
vi.mock('./contexts/BpmnApiContext', async () => {
  const actual = await vi.importActual<{ BpmnApiContextProvider: typeof BpmnApiContextProvider }>(
    './contexts/BpmnApiContext',
  );
  const { createElement } = await vi.importActual<typeof React>('react');
  return {
    ...actual,
    BpmnApiContextProvider: (props: BpmnApiContextProps) => {
      mockBpmnApiContextProps(props);
      return createElement(actual.BpmnApiContextProvider, props);
    },
  };
});

vi.mock('react-toastify', async () => ({
  ...(await vi.importActual('react-toastify')),
  toast: { error: vi.fn() },
}));

describe('ProcessEditor', () => {
  it('shows a spinner while loading application metadata', () => {
    renderProcessEditor({ queryClient: createQueryClientMock() });

    expect(screen.getByLabelText(textMock('process_editor.loading'))).toBeInTheDocument();
  });

  it('shows a spinner while loading the policy', () => {
    renderProcessEditor({
      bpmnXml: mockBpmnXml,
      queryClient: queryClientWithAppData(),
      queries: { getAppPolicy: vi.fn(() => new Promise<Policy>(() => {})) },
    });

    expect(screen.getByLabelText(textMock('process_editor.loading'))).toBeInTheDocument();
  });

  it("protects a signing task's data types when the editor closes before the policy rule is saved", async () => {
    let saveRule: () => void = () => {};
    const addAppPolicyRule = vi.fn(
      () =>
        new Promise<void>((resolve) => {
          saveRule = resolve;
        }),
    );
    const signatureAccessRule = {
      ruleId: 'urn:altinn:resource:app_ttd_app:policyid:1:ruleid:service-owner@signature-access',
      description: '',
      subject: ['urn:altinn:org:[org]'],
      actions: ['signature-access'],
      resources: [['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]']],
    };
    let isRuleSaved = false;
    const getAppPolicy = vi.fn(() =>
      Promise.resolve<Policy>({
        requiredAuthenticationLevelOrg: '3',
        requiredAuthenticationLevelEndUser: '3',
        rules: isRuleSaved ? [signatureAccessRule] : [],
      }),
    );
    const getAppMetadata = vi.fn(() =>
      Promise.resolve({
        dataTypes: [{ id: 'signatureInformation-1234', taskIds: ['Task_1'] }],
      }),
    );
    const addDataTypeToAppMetadata = vi.fn(() => Promise.resolve());
    const requireActionOnDataType = vi.fn(() => Promise.resolve());
    (useBpmnContext as Mock).mockReturnValue({ bpmnDetails: null, isEditAllowed: true });
    const { unmount } = renderProcessEditor({
      bpmnXml: mockBpmnXml,
      queryClient: queryClientWithAppData(),
      queries: {
        addAppPolicyRule,
        addDataTypeToAppMetadata,
        getAppMetadata,
        getAppPolicy,
        requireActionOnDataType,
      },
      signatureAccessSupported: true,
    });
    await waitFor(() => expect(mockBpmnApiContextProps).toHaveBeenCalled());
    const { onProcessTaskAdd } = mockBpmnApiContextProps.mock.lastCall[0] as BpmnApiContextProps;

    act(() =>
      onProcessTaskAdd({
        taskType: 'signing',
        taskEvent: {
          element: { ...getMockBpmnElementForTask('signing'), id: 'Task_1' },
        } as TaskEvent,
      }),
    );
    await waitFor(() => expect(addAppPolicyRule).toHaveBeenCalled());
    expect(addDataTypeToAppMetadata).toHaveBeenCalledWith(
      org,
      app,
      expect.objectContaining({ dataTypeId: 'signatureInformation-1234', minCount: 1 }),
    );
    unmount();
    isRuleSaved = true;
    saveRule();

    await waitFor(() =>
      expect(requireActionOnDataType).toHaveBeenCalledWith(
        org,
        app,
        'signatureInformation-1234',
        'signature-access',
      ),
    );
    expect(BpmnModelerInstance.getExistingInstance()).toBeNull();
  });

  it('shows an error when the BPMN is missing', async () => {
    renderProcessEditor({ queryClient: queryClientWithAppData() });

    expect(
      await screen.findByRole('heading', {
        name: textMock('process_editor.fetch_bpmn_error_title'),
      }),
    ).toBeInTheDocument();
  });

  it('shows an error when the BPMN request fails', async () => {
    const getBpmnFile = vi.fn().mockRejectedValue(new Error('Not found'));

    renderProcessEditor({
      bpmnXml: undefined,
      queryClient: queryClientWithAppData(),
      queries: { getBpmnFile },
    });

    expect(
      await screen.findByRole('heading', {
        name: textMock('process_editor.fetch_bpmn_error_title'),
      }),
    ).toBeInTheDocument();
  });

  it('opens on the saved process, not on a cached copy', async () => {
    (useBpmnContext as Mock).mockReturnValue({ bpmnDetails: null });
    const savedXml = '<saved></saved>';
    const getBpmnFile = vi.fn().mockResolvedValue(savedXml);

    // The cached copy predates a change Studio made to the saved process, such as a deleted subform UI folder
    renderProcessEditor({
      bpmnXml: mockBpmnXml,
      queryClient: queryClientWithAppData(),
      queries: { getBpmnFile },
    });

    expect(screen.getByLabelText(textMock('process_editor.loading'))).toBeInTheDocument();
    await waitFor(() => expect(mockBpmnContextProps).toHaveBeenCalled());
    const openedXml = mockBpmnContextProps.mock.calls.map(([props]) => props.bpmnXml);
    expect(openedXml).not.toContain(mockBpmnXml);
    expect(openedXml).toContain(savedXml);
  });

  it('shows the empty configuration panel when no element is selected', async () => {
    (useBpmnContext as Mock).mockReturnValue({ bpmnDetails: null });

    renderProcessEditor({ bpmnXml: mockBpmnXml, queryClient: queryClientWithAppData() });

    expect(
      await screen.findByText(textMock('process_editor.configuration_panel_no_task_title')),
    ).toBeInTheDocument();
  });

  it('shows the end event configuration when an end event is selected', async () => {
    const queryClient = queryClientWithAppData({ dataTypes: [{ id: 'dataType1' }] });
    (useBpmnContext as Mock).mockReturnValue({
      bpmnDetails: { type: 'bpmn:EndEvent' },
    });

    renderProcessEditor({ bpmnXml: mockBpmnXml, queryClient });

    expect(
      await screen.findByText(textMock('process_editor.configuration_panel_end_event')),
    ).toBeInTheDocument();
  });
  describe('saveBpmn', () => {
    it('resolves when the process definition is saved', async () => {
      const { saveBpmn } = await renderProcessEditorAndGetProps({
        updateBpmnXml: vi.fn().mockResolvedValue(undefined),
      });
      await act(() => expect(saveBpmn('<xml></xml>')).resolves.toBeUndefined());
    });

    it('rejects and shows an error when saving the process definition fails', async () => {
      const { saveBpmn } = await renderProcessEditorAndGetProps({
        updateBpmnXml: vi.fn().mockRejectedValue(createApiErrorMock(ServerCodes.BadRequest)),
      });
      await act(() => expect(saveBpmn('<xml></xml>')).rejects.toEqual(expect.anything()));
      expect(toast.error).toHaveBeenCalledWith(textMock('process_editor.save_bpmn_xml_error'));
    });
  });

  describe('getSavedBpmn', () => {
    it('fetches the process definition from the server', async () => {
      const savedXml = '<saved></saved>';
      const getBpmnFile = vi.fn().mockResolvedValue(savedXml);
      const { getSavedBpmn } = await renderProcessEditorAndGetProps({ getBpmnFile });
      getBpmnFile.mockClear();

      let result: string;
      await act(async () => {
        result = await getSavedBpmn();
      });

      expect(getBpmnFile).toHaveBeenCalledTimes(1);
      expect(result).toBe(savedXml);
    });
  });
});

const queryClientWithAppData = (appMetadata: unknown = []) => {
  const queryClient = createQueryClientMock();
  queryClient.setQueryData([QueryKey.AppMetadata, org, app], appMetadata);
  return queryClient;
};

const renderProcessEditorAndGetProps = async (
  queries: Record<string, Mock>,
): Promise<BpmnApiContextProps> => {
  (useBpmnContext as Mock).mockReturnValue({ bpmnDetails: null, isEditAllowed: true });
  renderProcessEditor({ bpmnXml: mockBpmnXml, queryClient: queryClientWithAppData(), queries });
  await waitFor(() => expect(mockBpmnApiContextProps).toHaveBeenCalled());
  return mockBpmnApiContextProps.mock.lastCall[0] as BpmnApiContextProps;
};

const renderProcessEditor = ({
  bpmnXml = null,
  queryClient = createQueryClientMock(),
  queries = {},
  signatureAccessSupported = false,
}: {
  bpmnXml?: string | null;
  queryClient?: ReturnType<typeof createQueryClientMock>;
  queries?: Record<string, Mock>;
  signatureAccessSupported?: boolean;
} = {}) => {
  // The cached copy, and by default also the saved process the editor fetches when it opens
  queryClient.setQueryData([QueryKey.FetchBpmn, org, app], bpmnXml);
  const getBpmnFile = vi.fn().mockResolvedValue(bpmnXml);
  return render(
    <TestAppRouter>
      <ServicesContextProvider
        {...queriesMock}
        getBpmnFile={getBpmnFile}
        {...queries}
        client={queryClient}
      >
        <ProcessEditor signatureAccessSupported={signatureAccessSupported} />
      </ServicesContextProvider>
    </TestAppRouter>,
  );
};
