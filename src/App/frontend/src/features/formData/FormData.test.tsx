import { useEffect, useState } from 'react';
import { MemoryRouter, Route, Routes, useNavigate } from 'react-router';
import type { PropsWithChildren, ReactElement } from 'react';

import { act, screen, waitFor } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import dot from 'dot-object';
import type { JSONSchema7 } from 'json-schema';
import type { Mock } from 'vitest';

import { getApplicationMetadataMock } from 'src/__mocks__/getApplicationMetadataMock';
import { getDataModelBootstrapMock, getFormBootstrapMock } from 'src/__mocks__/getFormBootstrapMock';
import {
  defaultMockDataElementId,
  getInstanceDataMock,
  getInstanceWithProcessMock,
} from 'src/__mocks__/getInstanceDataMock';
import { getPartyMock } from 'src/__mocks__/getPartyMock';
import { defaultDataTypeMock, statelessDataTypeMock } from 'src/__mocks__/getUiConfigMock';
import { useInstanceDataQuery } from 'src/core/queries/instance';
import { FormStore } from 'src/features/form/FormContext';
import { FormProvider } from 'src/features/form/FormProvider';
import { GlobalFormDataReadersProvider } from 'src/features/formData/FormDataReaders';
import { FormDataWriteProxyProvider } from 'src/features/formData/FormDataWriteProxies';
import {
  ALTINN_ROW_ID,
  DEFAULT_DEBOUNCE_TIMEOUT,
  IDataModelMultiPatchRequest,
  IDataModelMultiPatchResponse,
} from 'src/features/formData/types';
import { useDataModelBindings } from 'src/features/formData/useDataModelBindings';
import { InstanceInformation } from 'src/layout/InstanceInformation/InstanceInformationComponent';
import {
  httpResponse,
  makeFormDataMethodProxies,
  renderWithInstanceAndLayout,
  renderWithMinimalProviders,
} from 'src/test/renderWithProviders';

interface DataModelFlat {
  'obj1.prop1': string;
  'obj1.prop2': string;
  'obj2.prop1': string;
  'obj3.prop1': number;
}

interface RenderCounts {
  ReaderObj1Prop1: number;
  ReaderObj1Prop2: number;
  ReaderObj2Prop1: number;

  WriterObj1Prop1: number;
  WriterObj1Prop2: number;
  WriterObj2Prop1: number;
}

interface Props {
  path: keyof DataModelFlat;
  countKey: keyof RenderCounts;
  renderCounts: RenderCounts;
}

function NavigateBackButton() {
  const navigate = useNavigate();
  return (
    <button
      onClick={() => {
        navigate('/');
      }}
    >
      Navigate back
    </button>
  );
}

const mockSchema: JSONSchema7 = {
  type: 'object',
  properties: {
    obj1: {
      type: 'object',
      properties: {
        prop1: {
          type: 'string',
        },
        prop2: {
          type: 'string',
        },
      },
    },
    obj2: {
      type: 'object',
      properties: {
        prop1: {
          type: 'string',
        },
      },
    },
    obj3: {
      type: 'object',
      properties: {
        prop1: {
          type: 'integer',
        },
      },
    },
  },
};

type MinimalRenderProps = Partial<Omit<Parameters<typeof renderWithInstanceAndLayout>[0], 'renderer'>>;
type RenderProps = MinimalRenderProps & { renderer: ReactElement };
async function statelessRender(props: RenderProps) {
  window.altinnAppGlobalData.applicationMetadata = getApplicationMetadataMock({
    onEntry: {
      show: 'stateless',
    },
  });
  const initialRenderRef = { current: true };
  const { mocks: formDataMethods, proxies: formDataProxies } = makeFormDataMethodProxies(initialRenderRef);
  return {
    formDataMethods,
    ...(await renderWithMinimalProviders({
      ...props,
      initialRenderRef,
      router: ({ children }: PropsWithChildren) => (
        <MemoryRouter>
          <Routes>
            <Route
              path='/'
              element={children}
            />
            <Route
              path='/different'
              element={
                <>
                  <div>something different</div>
                  <NavigateBackButton />
                </>
              }
            />
          </Routes>
        </MemoryRouter>
      ),
      renderer: () => (
        <GlobalFormDataReadersProvider>
          <FormDataWriteProxyProvider value={formDataProxies}>
            <FormProvider uiFolderOverride='stateless'>{props.renderer}</FormProvider>
          </FormDataWriteProxyProvider>
        </GlobalFormDataReadersProvider>
      ),
      queries: {
        ...props.queries,
        fetchFormBootstrapForStateless: async (...args) => {
          const obj = (await props.queries?.fetchFormBootstrapForStateless?.(...args)) ?? getFormBootstrapMock();
          if (!obj.dataModels[statelessDataTypeMock]) {
            obj.dataModels[statelessDataTypeMock] = getDataModelBootstrapMock();
          }
          obj.dataModels[statelessDataTypeMock].dataElementId = null;
          obj.dataModels[statelessDataTypeMock].schema = mockSchema;
          obj.layouts = {};
          return obj;
        },
      },
    })),
  };
}

async function statefulRender(props: RenderProps) {
  window.altinnAppGlobalData.applicationMetadata = getApplicationMetadataMock();
  return await renderWithInstanceAndLayout({
    ...props,
    alwaysRouteToChildren: true,
    queries: {
      ...props.queries,
      fetchFormBootstrapForInstance: async (...args) => {
        const defaults = getFormBootstrapMock();
        const obj = (await props.queries?.fetchFormBootstrapForInstance?.(...args)) ?? defaults;
        if (obj.dataModels[defaultDataTypeMock].schema === defaults.dataModels[defaultDataTypeMock].schema) {
          obj.dataModels[defaultDataTypeMock].schema = mockSchema;
        }
        obj.layouts = {};
        return obj;
      },
    },
  });
}

describe('FormData', () => {
  describe('batched effect writes', () => {
    function Writer({ field, value, enabled }: { field: string; value: string; enabled: boolean }) {
      const setValue = FormStore.data.useBatchedSetLeafValue();
      useEffect(() => {
        if (enabled) {
          return setValue({ reference: { dataType: defaultDataTypeMock, field }, newValue: value });
        }
      }, [enabled, field, setValue, value]);
      return null;
    }

    function Harness() {
      const [enabled, setEnabled] = useState(false);
      const store = FormStore.raw.useStore();
      const values = FormStore.data.useFreshBindings(
        {
          first: { dataType: defaultDataTypeMock, field: 'obj1.prop1' },
          second: { dataType: defaultDataTypeMock, field: 'obj1.prop2' },
        },
        'raw',
      );
      return (
        <>
          <button onClick={() => setEnabled(true)}>Run effects</button>
          <button
            onClick={() => {
              store.getState().data.setLeafValue({
                reference: { dataType: defaultDataTypeMock, field: 'obj1.prop1' },
                newValue: 'immediate',
              });
              expect(dot.pick('obj1.prop1', store.getState().data.models[defaultDataTypeMock].currentData)).toBe(
                'immediate',
              );
            }}
          >
            Write synchronously
          </button>
          <Writer
            field='obj1.prop1'
            value='first'
            enabled={enabled}
          />
          <Writer
            field='obj1.prop2'
            value='second'
            enabled={enabled}
          />
          <output>{JSON.stringify(values)}</output>
        </>
      );
    }

    it('shares one proxied multi-value write between independent effects and keeps ordinary writes synchronous', async () => {
      const { formDataMethods } = await statefulRender({ renderer: <Harness /> });
      await userEvent.click(screen.getByRole('button', { name: 'Run effects' }));
      await waitFor(() => expect(screen.getByRole('status')).toHaveTextContent('{"first":"first","second":"second"}'));
      expect(formDataMethods.setMultiLeafValues).toHaveBeenCalledTimes(1);
      expect(formDataMethods.setMultiLeafValues).toHaveBeenCalledWith({
        changes: [
          { reference: { dataType: defaultDataTypeMock, field: 'obj1.prop1' }, newValue: 'first' },
          { reference: { dataType: defaultDataTypeMock, field: 'obj1.prop2' }, newValue: 'second' },
        ],
      });
      await userEvent.click(screen.getByRole('button', { name: 'Write synchronously' }));
      expect(formDataMethods.setLeafValue).toHaveBeenCalledTimes(1);
      expect(formDataMethods.setMultiLeafValues).toHaveBeenCalledTimes(1);
    });

    it('keeps pending writes separate for different form stores', async () => {
      const first = await statefulRender({ renderer: <Harness /> });
      const second = await statefulRender({ renderer: <Harness /> });
      act(() => {
        screen.getAllByRole('button', { name: 'Run effects' }).forEach((button) => button.click());
      });
      await waitFor(() => {
        expect(first.formDataMethods.setMultiLeafValues).toHaveBeenCalledTimes(1);
        expect(second.formDataMethods.setMultiLeafValues).toHaveBeenCalledTimes(1);
      });
      const expected = {
        changes: [
          { reference: { dataType: defaultDataTypeMock, field: 'obj1.prop1' }, newValue: 'first' },
          { reference: { dataType: defaultDataTypeMock, field: 'obj1.prop2' }, newValue: 'second' },
        ],
      };
      expect(first.formDataMethods.setMultiLeafValues).toHaveBeenCalledWith(expected);
      expect(second.formDataMethods.setMultiLeafValues).toHaveBeenCalledWith(expected);
    });
  });

  describe('Rendering and re-rendering', () => {
    function RenderCountingReader({ path, countKey, renderCounts }: Props) {
      // eslint-disable-next-line react-hooks/immutability
      renderCounts[countKey]++;
      const {
        formData: { simpleBinding: value },
      } = useDataModelBindings({
        simpleBinding: { field: path, dataType: statelessDataTypeMock },
      });

      return <div data-testid={`reader-${path}`}>{value}</div>;
    }

    function RenderCountingWriter({ path, countKey, renderCounts }: Props) {
      // eslint-disable-next-line react-hooks/immutability
      renderCounts[countKey]++;
      const {
        formData: { simpleBinding: value },
        setValue,
      } = useDataModelBindings({
        simpleBinding: { field: path, dataType: statelessDataTypeMock },
      });

      return (
        <input
          data-testid={`writer-${path}`}
          value={value}
          onChange={(ev) => setValue('simpleBinding', ev.target.value)}
        />
      );
    }

    async function render(props: MinimalRenderProps = {}) {
      const renderCounts: RenderCounts = {
        ReaderObj1Prop1: 0,
        ReaderObj1Prop2: 0,
        ReaderObj2Prop1: 0,

        WriterObj1Prop1: 0,
        WriterObj1Prop2: 0,
        WriterObj2Prop1: 0,
      };

      const utils = await statelessRender({
        renderer: (
          <>
            <RenderCountingReader
              renderCounts={renderCounts}
              path='obj1.prop1'
              countKey='ReaderObj1Prop1'
            />
            <RenderCountingReader
              renderCounts={renderCounts}
              path='obj1.prop2'
              countKey='ReaderObj1Prop2'
            />
            <RenderCountingReader
              renderCounts={renderCounts}
              path='obj2.prop1'
              countKey='ReaderObj2Prop1'
            />
            <RenderCountingWriter
              renderCounts={renderCounts}
              path='obj1.prop1'
              countKey='WriterObj1Prop1'
            />
            <RenderCountingWriter
              renderCounts={renderCounts}
              path='obj1.prop2'
              countKey='WriterObj1Prop2'
            />
            <RenderCountingWriter
              renderCounts={renderCounts}
              path='obj2.prop1'
              countKey='WriterObj2Prop1'
            />
          </>
        ),
        ...props,
        queries: {
          ...props.queries,
          fetchFormBootstrapForStateless: async () =>
            getFormBootstrapMock((obj) => {
              obj.dataModels[statelessDataTypeMock] = getDataModelBootstrapMock();
              obj.dataModels[statelessDataTypeMock].initialData = {
                obj1: {
                  prop1: 'value1',
                  prop2: 'value2',
                },
                obj2: {
                  prop1: 'value3',
                },
              };
            }),
        },
      });

      return { ...utils, renderCounts };
    }

    it('Form state changes should not affect other components', async () => {
      const { renderCounts, formDataMethods } = await render();
      expect(screen.getAllByTestId(/^reader-/).length).toBe(3);
      expect(screen.getAllByTestId(/^writer-/).length).toBe(3);

      const initialRenders = { ...renderCounts };
      expect(initialRenders).toEqual({
        ReaderObj1Prop1: 1,
        ReaderObj1Prop2: 1,
        ReaderObj2Prop1: 1,

        WriterObj1Prop1: 1,
        WriterObj1Prop2: 1,
        WriterObj2Prop1: 1,
      });

      // Change a value
      await userEvent.type(screen.getByTestId('writer-obj1.prop1'), 'a');
      expect(formDataMethods.setLeafValue).toHaveBeenCalledTimes(1);
      expect(formDataMethods.setLeafValue).toHaveBeenCalledWith({
        reference: { field: 'obj1.prop1', dataType: statelessDataTypeMock },
        newValue: 'value1a',
      });

      expect(renderCounts).toEqual({
        ...initialRenders,
        ReaderObj1Prop1: 2,
        WriterObj1Prop1: 2,
      });
    });
  });

  function SimpleWriter({ path, dataType = statelessDataTypeMock }: { path: keyof DataModelFlat; dataType?: string }) {
    const {
      formData: { simpleBinding: value },
      setValue,
    } = useDataModelBindings({
      simpleBinding: { field: path, dataType },
    });

    return (
      <input
        data-testid={path}
        value={value}
        onChange={(ev) => setValue('simpleBinding', ev.target.value)}
      />
    );
  }

  function HasUnsavedChanges() {
    const hasUnsavedChanges = FormStore.data.useHasUnsavedChanges();
    return <div data-testid='hasUnsavedChanges'>{hasUnsavedChanges ? 'true' : 'false'}</div>;
  }

  describe('Locking', () => {
    beforeEach(() => {
      vi.spyOn(window, 'logWarn')
        .mockImplementation(() => {})
        .mockName(`window.logWarn`);
      vi.spyOn(window, 'logError')
        .mockImplementation(() => {})
        .mockName(`window.logError`);
    });

    afterEach(() => {
      vi.clearAllMocks();
    });

    function LockActionButton({ lockId, renderInfo }: { lockId: string; renderInfo: boolean }) {
      const lock = FormStore.data.useLocking(lockId);
      const { isLocked, lockedBy } = FormStore.data.useLockStatus();
      const [currentLock, setCurrentLock] = useState<Awaited<ReturnType<typeof lock>> | undefined>();

      return (
        <>
          {renderInfo && (
            <>
              <div data-testid='isLocked'>{isLocked ? 'true' : 'false'}</div>
              <div data-testid='lockedBy'>{lockedBy === undefined ? 'undefined' : lockedBy}</div>
            </>
          )}
          <button onClick={async () => setCurrentLock(await lock())}>Lock {lockId}</button>
          {currentLock && (
            <button
              onClick={() => {
                // Unlock with some pretend updated form data
                currentLock?.unlock({
                  updatedDataModels: { [defaultMockDataElementId]: { obj1: { prop1: 'new value' } } },
                  updatedValidationIssues: { obj1: [] },
                });
                setCurrentLock(undefined);
              }}
            >
              Unlock {lockId}
            </button>
          )}
        </>
      );
    }

    async function render(props: MinimalRenderProps = {}) {
      return statefulRender({
        renderer: (
          <>
            <SimpleWriter
              path='obj1.prop1'
              dataType={defaultDataTypeMock}
            />
            <SimpleWriter
              path='obj1.prop2'
              dataType={defaultDataTypeMock}
            />
            <SimpleWriter
              path='obj2.prop1'
              dataType={defaultDataTypeMock}
            />
            <LockActionButton
              lockId='myLockId'
              renderInfo={true}
            />
            <LockActionButton
              lockId='myOtherLockId'
              renderInfo={false}
            />
            <HasUnsavedChanges />
          </>
        ),
        ...props,
        queries: {
          ...props.queries,
          fetchFormBootstrapForInstance: async () => {
            const obj = getFormBootstrapMock();
            obj.dataModels[defaultDataTypeMock].initialData = {
              obj1: {
                prop1: 'value1',
              },
            };
            return obj;
          },
        },
      });
    }

    beforeAll(() => {
      vi.useFakeTimers();
    });

    afterAll(() => {
      vi.useRealTimers();
    });

    it('Locking should allow changes to the form data, but some values may be overwritten', async () => {
      const user = userEvent.setup({ delay: null });
      const { mutations } = await render();
      expect(screen.getAllByTestId(/^obj\d+.prop\d+$/).length).toBe(3);
      expect(screen.getByTestId('obj1.prop1')).toHaveValue('value1');

      // Lock the form
      await user.click(screen.getByRole('button', { name: 'Lock myLockId' }));
      await waitFor(() => expect(screen.getByTestId('isLocked')).toHaveTextContent('true'));

      // Change another value (this will be preserved)
      await user.type(screen.getByTestId('obj1.prop2'), 'b');
      expect(screen.getByTestId('obj1.prop2')).toHaveValue('b');

      // Locking prevents saving
      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(0);
      act(() => vi.advanceTimersByTime(5000));
      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(0);

      // Unlock the form
      await user.click(screen.getByRole('button', { name: 'Unlock myLockId' }));
      await waitFor(() => expect(screen.getByTestId('isLocked')).toHaveTextContent('false'));
      await waitFor(() => expect(screen.getByTestId('obj1.prop1')).toHaveValue('new value'));
      expect(screen.getByTestId('obj1.prop2')).toHaveValue('b');
      expect(screen.getByTestId('obj2.prop1')).toHaveValue('');

      // Saving is now allowed, so the form data we saved earlier is sent. The one value
      // we changed that was overwritten is now lost.
      act(() => vi.advanceTimersByTime(5000));
      await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1));

      const patchReq = (mutations.doPatchMultipleFormData.mock as Mock).mock.calls[0][1] as IDataModelMultiPatchRequest;
      expect(patchReq.patches[0].patch).toEqual([{ op: 'add', path: '/obj1/prop2', value: 'b' }]);
      expect(window.logError).toHaveBeenCalledTimes(0);
      expect(window.logWarn).toHaveBeenCalledTimes(0);
    });

    it('Locking will not trigger a save if no values have changed', async () => {
      const user = userEvent.setup({ delay: null });
      const { mutations } = await render();
      expect(screen.getAllByTestId(/^obj\d+.prop\d+$/).length).toBe(3);

      await user.click(screen.getByRole('button', { name: 'Lock myLockId' }));
      await waitFor(() => expect(screen.getByTestId('isLocked')).toHaveTextContent('true'));

      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(0);
      act(() => vi.advanceTimersByTime(5000));
      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(0);

      await user.click(await screen.findByRole('button', { name: 'Unlock myLockId' }));
      await waitFor(() => expect(screen.getByTestId('isLocked')).toHaveTextContent('false'));
      await waitFor(() => expect(screen.getByTestId('obj1.prop1')).toHaveValue('new value'));
      expect(screen.getByTestId('obj1.prop2')).toHaveValue('');
      expect(screen.getByTestId('obj2.prop1')).toHaveValue('');

      act(() => vi.advanceTimersByTime(5000));
      await waitFor(() => expect(screen.getByTestId('hasUnsavedChanges')).toHaveTextContent('false'));
      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(0);
      expect(window.logError).toHaveBeenCalledTimes(0);
      expect(window.logWarn).toHaveBeenCalledTimes(0);
    });

    it('Unsaved changes should be saved before locking', async () => {
      const user = userEvent.setup({ delay: null });
      const { mutations } = await render();

      // Change a value
      await user.type(screen.getByTestId('obj2.prop1'), 'a');
      expect(screen.getByTestId('obj2.prop1')).toHaveValue('a');
      expect(screen.getByTestId('hasUnsavedChanges')).toHaveTextContent('true');

      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(0);
      await user.click(screen.getByRole('button', { name: 'Lock myLockId' }));
      await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1));
      expect(screen.getByTestId('isLocked')).toHaveTextContent('false'); // The save has not finished yet

      const patchReq = (mutations.doPatchMultipleFormData.mock as Mock).mock.calls[0][1] as IDataModelMultiPatchRequest;
      expect(patchReq.patches[0].patch).toEqual([{ op: 'add', path: '/obj2', value: { prop1: 'a' } }]);

      const response: IDataModelMultiPatchResponse = {
        newDataModels: [
          {
            dataElementId: defaultMockDataElementId,
            data: {
              obj2: { prop1: 'a' },
            },
          },
        ],
        validationIssues: [],
        instance: getInstanceDataMock(),
      };
      mutations.doPatchMultipleFormData.resolve(httpResponse(response));
      await waitFor(() => expect(screen.getByTestId('isLocked')).toHaveTextContent('true'));
      expect(window.logError).toHaveBeenCalledTimes(0);
      expect(window.logWarn).toHaveBeenCalledTimes(0);
    });

    it('Locking should queue up when requested multiple times', async () => {
      const user = userEvent.setup({ delay: null });
      const { mutations } = await render();

      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(0);
      await user.click(screen.getByRole('button', { name: 'Lock myLockId' }));
      await waitFor(() => expect(screen.getByTestId('isLocked')).toHaveTextContent('true'));
      expect(screen.getByTestId('lockedBy')).toHaveTextContent('myLockId');
      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(0);
      expect(window.logError).toHaveBeenCalledTimes(0);
      expect(window.logWarn).toHaveBeenCalledTimes(0);

      // Try to lock another lock id (will wait for the first lock to finish)
      await user.click(screen.getByRole('button', { name: 'Lock myOtherLockId' }));
      await waitFor(() => expect(screen.getByTestId('isLocked')).toHaveTextContent('true'));
      await screen.findByRole('button', { name: 'Unlock myLockId' });
      expect(screen.getByTestId('lockedBy')).toHaveTextContent('myLockId');

      // The other lock id will be locked after the first one is unlocked, so it is still not acquired
      act(() => vi.advanceTimersByTime(5000));
      expect(screen.queryByRole('button', { name: 'Unlock myOtherLockId' })).not.toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Unlock myLockId' }));
      await waitFor(() => expect(screen.getByTestId('lockedBy')).toHaveTextContent('myOtherLockId'));

      await screen.findByRole('button', { name: 'Unlock myOtherLockId' });
      await user.click(screen.getByRole('button', { name: 'Unlock myOtherLockId' }));
      await waitFor(() => expect(screen.getByTestId('lockedBy')).toHaveTextContent('undefined'));
      expect(screen.getByTestId('isLocked')).toHaveTextContent('false');
    });

    it('When multiple locks are scheduled, form data should be saved in between locks', async () => {
      const user = userEvent.setup({ delay: null });
      const { mutations } = await render();

      await user.click(screen.getByRole('button', { name: 'Lock myLockId' }));
      await waitFor(() => expect(screen.getByTestId('isLocked')).toHaveTextContent('true'));
      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(0);

      // Schedule another lock that will be scheduled after the first one
      await user.click(screen.getByRole('button', { name: 'Lock myOtherLockId' }));
      expect(screen.getByTestId('lockedBy')).toHaveTextContent('myLockId');

      // Change a value
      await user.type(screen.getByTestId('obj2.prop1'), 'a');

      // Unlock the first lock
      await user.click(screen.getByRole('button', { name: 'Unlock myLockId' }));
      await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1));

      const response: IDataModelMultiPatchResponse = {
        newDataModels: [
          {
            dataElementId: defaultMockDataElementId,
            data: { obj2: { prop1: 'a' } },
          },
        ],
        validationIssues: [],
        instance: getInstanceDataMock(),
      };
      mutations.doPatchMultipleFormData.resolve(httpResponse(response));

      await waitFor(() => expect(screen.getByTestId('lockedBy')).toHaveTextContent('myOtherLockId'));
      await waitFor(() => expect(screen.getByTestId('isLocked')).toHaveTextContent('true'));
      await user.click(screen.getByRole('button', { name: 'Unlock myOtherLockId' }));
      await waitFor(() => expect(screen.getByTestId('lockedBy')).toHaveTextContent('undefined'));
      expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1);
    });
  });

  describe('Instance owner after a save', () => {
    // A save or an action answers with the raw instance, whose owner has no party. The party list masks the number,
    // so the sender must keep coming from the party the instance was loaded with.
    const fullSsn = '01017512345';
    const fullSender = `${fullSsn}-Ola Privatperson`;
    const savedAt = '2026-12-19T12:00:00.000Z';
    const savedInstance = () => getInstanceDataMock((instance) => (instance.lastChanged = savedAt));

    function LastChanged() {
      const lastChanged = useInstanceDataQuery({ select: (instance) => instance.lastChanged }).data;
      return <div data-testid='lastChanged'>{lastChanged}</div>;
    }

    function UserActionButton() {
      const lock = FormStore.data.useLocking('userAction');
      return (
        <button
          onClick={async () => {
            const { unlock } = await lock();
            unlock({ instance: savedInstance(), updatedDataModels: {}, updatedValidationIssues: {} });
          }}
        >
          Run user action
        </button>
      );
    }

    async function render() {
      return statefulRender({
        renderer: (
          <>
            <SimpleWriter
              path='obj2.prop1'
              dataType={defaultDataTypeMock}
            />
            <UserActionButton />
            <LastChanged />
            <InstanceInformation
              elements={{ dateSent: false, sender: true, receiver: false, referenceNumber: false }}
            />
          </>
        ),
        queries: {
          getInstance: async () => {
            const instance = getInstanceWithProcessMock();
            instance.instanceOwner.party = getPartyMock({ ssn: fullSsn });
            return instance;
          },
        },
      });
    }

    beforeAll(() => {
      vi.useFakeTimers();
    });

    afterAll(() => {
      vi.useRealTimers();
    });

    it('keeps the sender from the instance after a save', async () => {
      const user = userEvent.setup({ delay: null });
      const { mutations } = await render();
      expect(screen.getByText(fullSender)).toBeInTheDocument();

      await user.type(screen.getByTestId('obj2.prop1'), 'a');
      act(() => vi.advanceTimersByTime(5000));
      await waitFor(() => expect(mutations.doPatchMultipleFormData.mock).toHaveBeenCalledTimes(1));
      const response: IDataModelMultiPatchResponse = {
        newDataModels: [{ dataElementId: defaultMockDataElementId, data: { obj2: { prop1: 'a' } } }],
        validationIssues: [],
        instance: savedInstance(),
      };
      mutations.doPatchMultipleFormData.resolve(httpResponse(response));
      await waitFor(() => expect(screen.getByTestId('lastChanged')).toHaveTextContent(savedAt));

      expect(screen.getByText(fullSender)).toBeInTheDocument();
    });

    it('keeps the sender from the instance after a user action', async () => {
      const user = userEvent.setup({ delay: null });
      await render();
      expect(screen.getByText(fullSender)).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Run user action' }));
      await waitFor(() => expect(screen.getByTestId('lastChanged')).toHaveTextContent(savedAt));

      expect(screen.getByText(fullSender)).toBeInTheDocument();
    });
  });

  describe('Navigation and persistence', () => {
    function NavigationButton() {
      const navigate = useNavigate();
      return (
        <button
          onClick={() => {
            navigate('/different');
          }}
        >
          Navigate to a different page
        </button>
      );
    }

    async function render(props: MinimalRenderProps = {}) {
      return statelessRender({
        renderer: (
          <>
            <HasUnsavedChanges />
            <SimpleWriter path='obj1.prop1' />
            <SimpleWriter path='obj1.prop2' />
            <SimpleWriter path='obj2.prop1' />
            <NavigationButton />
          </>
        ),
        ...props,
        queries: {
          ...props.queries,
          fetchFormBootstrapForStateless: async () => {
            const obj = getFormBootstrapMock();
            obj.dataModels[statelessDataTypeMock] = getDataModelBootstrapMock();
            obj.dataModels[statelessDataTypeMock].initialData = {};
            return obj;
          },
        },
      });
    }

    beforeAll(() => {
      vi.useFakeTimers();
    });

    afterAll(() => {
      vi.useRealTimers();
    });

    it('Unsaved changes should be saved before navigating', async () => {
      const user = userEvent.setup({ delay: null });
      const { mutations } = await render();

      await user.type(screen.getByTestId('obj2.prop1'), 'a');
      expect(screen.getByTestId('obj2.prop1')).toHaveValue('a');
      expect(screen.getByTestId('hasUnsavedChanges')).toHaveTextContent('true');

      expect(mutations.doPostStatelessFormData.mock).toHaveBeenCalledTimes(0);
      await user.click(screen.getByRole('button', { name: 'Navigate to a different page' }));
      expect(mutations.doPostStatelessFormData.mock).toHaveBeenCalledTimes(1);

      const dataModel = (mutations.doPostStatelessFormData.mock as Mock).mock.calls[0][1];
      expect(dataModel).toEqual({
        obj2: { prop1: 'a' },
      });

      mutations.doPostStatelessFormData.resolve({});
      await screen.findByText('something different');
    });

    it('Navigating away and back again should restore the form data', async () => {
      const user = userEvent.setup({ delay: null });
      const { queries, mutations } = await render();

      await user.type(screen.getByTestId('obj2.prop1'), 'a');
      expect(screen.getByTestId('obj2.prop1')).toHaveValue('a');
      expect(screen.getByTestId('hasUnsavedChanges')).toHaveTextContent('true');

      expect(queries.fetchFormBootstrapForStateless).toHaveBeenCalledTimes(1);
      await user.click(screen.getByRole('button', { name: 'Navigate to a different page' }));
      await screen.findByText('something different');

      // We have to resolve the save operation, as otherwise 'hasUnsavedChanges' will be 'true' when we navigate back
      // as otherwise it would still be working on saving the form data (and form data is marked as unsaved until the
      // save operation is finished).
      expect(mutations.doPostStatelessFormData.mock).toHaveBeenCalledTimes(1);
      mutations.doPostStatelessFormData.resolve({});

      await user.click(screen.getByRole('button', { name: 'Navigate back' }));
      await screen.findByTestId('obj2.prop1');

      // We tried to cache the form data, however that broke back button functionality for some apps.
      // See this issue: https://github.com/Altinn/app-frontend-react/issues/2564
      expect(queries.fetchFormBootstrapForStateless).toHaveBeenCalledTimes(2);

      // Our mock fetchFormData returns an empty object, so the form data should be reset. Realistically, the form data
      // would be restored when fetching it from the server, as we asserted that it was saved before navigating away.
      expect(screen.getByTestId('obj2.prop1')).toHaveValue('');
      expect(screen.getByTestId('hasUnsavedChanges')).toHaveTextContent('false');
    });

    it('Navigating away and back again should keep using the same stateless prefill', async () => {
      const user = userEvent.setup({ delay: null });
      sessionStorage.setItem(
        'queryParams',
        JSON.stringify([
          {
            dataModelName: statelessDataTypeMock,
            appId: window.altinnAppGlobalData.applicationMetadata.id,
            prefillFields: {
              JobTitle: 'designer',
            },
            created: new Date().toISOString(),
          },
        ]),
      );

      const { queries } = await render();
      const fetchBootstrapMock = queries.fetchFormBootstrapForStateless;
      const fetchBootstrapCalls = fetchBootstrapMock.mock.calls;
      const firstPrefill = JSON.parse(fetchBootstrapCalls[0][0].prefill as string) as Record<
        string,
        Record<string, string>
      >;

      expect(queries.fetchFormBootstrapForStateless).toHaveBeenCalledTimes(1);
      expect(firstPrefill).toEqual({
        [statelessDataTypeMock]: { JobTitle: 'designer' },
      });

      await user.click(screen.getByRole('button', { name: 'Navigate to a different page' }));
      await screen.findByText('something different');

      await user.click(screen.getByRole('button', { name: 'Navigate back' }));
      await screen.findByTestId('obj2.prop1');
      const secondPrefill = JSON.parse(fetchBootstrapCalls[1][0].prefill as string) as Record<
        string,
        Record<string, string>
      >;

      expect(queries.fetchFormBootstrapForStateless).toHaveBeenCalledTimes(2);
      expect(secondPrefill).toEqual({
        [statelessDataTypeMock]: { JobTitle: 'designer' },
      });

      sessionStorage.removeItem('queryParams');
    });
  });

  describe('Invaid data', () => {
    function InvalidReadWrite({
      path,
      dataType = statelessDataTypeMock,
    }: {
      path: keyof DataModelFlat;
      dataType?: string;
    }) {
      const {
        formData: { simpleBinding: value },
        setValue,
      } = useDataModelBindings({
        simpleBinding: { field: path, dataType },
      });
      const validValue = dot.pick(path, FormStore.data.useDebounced(dataType));
      const invalidValue = dot.pick(path, FormStore.data.useInvalidDebounced(dataType));

      return (
        <>
          <input
            data-testid={path}
            value={value}
            onChange={(ev) => setValue('simpleBinding', ev.target.value)}
          />
          <input
            data-testid={`valid-${path}`}
            disabled
            value={validValue ?? ''}
          />
          <input
            data-testid={`invalid-${path}`}
            disabled
            value={invalidValue ?? ''}
          />
        </>
      );
    }

    async function render(props: MinimalRenderProps = {}) {
      return await statelessRender({
        renderer: <InvalidReadWrite path='obj3.prop1' />,
        ...props,
        queries: {
          ...props.queries,
          fetchFormBootstrapForStateless: async () =>
            getFormBootstrapMock((obj) => {
              obj.dataModels[statelessDataTypeMock] = getDataModelBootstrapMock();
              obj.dataModels[statelessDataTypeMock].initialData = {
                obj3: {
                  prop1: null,
                },
              };
            }),
        },
      });
    }

    it('Clearing an invalid value should remove invalid data', async () => {
      const user = userEvent.setup({ delay: null });
      await render();

      await user.type(screen.getByTestId('obj3.prop1'), '999');
      await waitFor(() => expect(screen.getByTestId('valid-obj3.prop1')).toHaveValue('999'));
      expect(screen.getByTestId('invalid-obj3.prop1')).toHaveValue('');

      await user.clear(screen.getByTestId('obj3.prop1'));
      await user.type(screen.getByTestId('obj3.prop1'), '999999999999999999999999999999');
      await waitFor(() => expect(screen.getByTestId('valid-obj3.prop1')).toHaveValue(''));
      expect(screen.getByTestId('invalid-obj3.prop1')).toHaveValue('999999999999999999999999999999');

      await user.clear(screen.getByTestId('obj3.prop1'));
      await waitFor(() => expect(screen.getByTestId('invalid-obj3.prop1')).toHaveValue(''));
      expect(screen.getByTestId('valid-obj3.prop1')).toHaveValue('');
    });
  });

  // Regression test for https://github.com/Altinn/app-frontend-react/issues/4053
  describe('List data model bindings regression, issue #4053', () => {
    const listSchema: JSONSchema7 = {
      type: 'object',
      properties: {
        designs: {
          type: 'array',
          items: {
            type: 'object',
            properties: {
              attachmentId: {
                type: 'array',
                items: { type: 'string' },
              },
            },
          },
        },
      },
    };

    function ListWriter() {
      const { formData, setValue } = useDataModelBindings(
        { list: { field: 'designs[0].attachmentId', dataType: defaultDataTypeMock } },
        DEFAULT_DEBOUNCE_TIMEOUT,
        'raw',
      );
      const list = (formData.list ?? []) as string[];

      return (
        <>
          <div data-testid='list-value'>{list.join(',')}</div>
          <button onClick={() => setValue('list', [...list].reverse())}>Update list</button>
        </>
      );
    }

    async function render() {
      return statefulRender({
        renderer: <ListWriter />,
        queries: {
          fetchFormBootstrapForInstance: async () =>
            getFormBootstrapMock((obj) => {
              obj.dataModels[defaultDataTypeMock].schema = listSchema;
              obj.dataModels[defaultDataTypeMock].initialData = {
                designs: [{ attachmentId: ['id-1', 'id-2'] }],
              };
            }),
        },
      });
    }

    it('writing a list binding that is already pre-populated with 2+ values should not throw', async () => {
      const user = userEvent.setup();
      await render();
      expect(screen.getByTestId('list-value')).toHaveTextContent('id-1,id-2');
      // This is what MaintainListDataModelBinding does on load when the order of the mapped
      // attachments differs from the order stored in the data model. Before the fix this throws
      // "Trying to redefine non-empty obj['attachmentId']".
      await user.click(screen.getByRole('button', { name: 'Update list' }));

      await waitFor(() => expect(screen.getByTestId('list-value')).toHaveTextContent('id-2,id-1'));
    });
  });

  describe('setLeafValueInList', () => {
    const rowsSchema: JSONSchema7 = {
      type: 'object',
      properties: {
        rows: {
          type: 'array',
          items: {
            type: 'object',
            properties: {
              [ALTINN_ROW_ID]: { type: 'string' },
              value: { type: 'string' },
            },
          },
        },
      },
    };

    function RowWriter() {
      const setLeafValueInList = FormStore.data.useSetLeafValueInList();
      const rows = FormStore.data.useCurrentPick({ field: 'rows', dataType: defaultDataTypeMock }) as
        { [ALTINN_ROW_ID]: string; value: string }[] | undefined;
      const setValueInRow = (rowId: string) =>
        setLeafValueInList({
          reference: { field: 'rows', dataType: defaultDataTypeMock },
          findRow: (row) => row[ALTINN_ROW_ID] === rowId,
          field: 'value',
          newValue: 'changed',
        });

      return (
        <>
          <div data-testid='rows'>{rows?.map((row) => `${row[ALTINN_ROW_ID]}=${row.value}`).join(',')}</div>
          <button onClick={() => setValueInRow('row2')}>Update row2</button>
          <button onClick={() => setValueInRow('missing')}>Update missing</button>
        </>
      );
    }

    async function render() {
      return statefulRender({
        renderer: <RowWriter />,
        queries: {
          fetchFormBootstrapForInstance: async () =>
            getFormBootstrapMock((bootstrap) => {
              bootstrap.dataModels[defaultDataTypeMock] = getDataModelBootstrapMock({
                schema: rowsSchema,
                initialData: {
                  rows: [
                    { [ALTINN_ROW_ID]: 'row1', value: 'one' },
                    { [ALTINN_ROW_ID]: 'row2', value: 'two' },
                  ],
                },
              });
            }),
        },
      });
    }

    it('should set the value in the row found by the callback', async () => {
      const user = userEvent.setup();
      await render();
      expect(screen.getByTestId('rows')).toHaveTextContent('row1=one,row2=two');

      await user.click(screen.getByRole('button', { name: 'Update row2' }));
      expect(screen.getByTestId('rows')).toHaveTextContent('row1=one,row2=changed');
    });

    it('should not change anything when no row matches', async () => {
      const user = userEvent.setup();
      await render();

      await user.click(screen.getByRole('button', { name: 'Update missing' }));
      expect(screen.getByTestId('rows')).toHaveTextContent('row1=one,row2=two');
    });
  });
});
