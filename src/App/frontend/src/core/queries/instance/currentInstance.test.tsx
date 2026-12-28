import type { createMemoryRouter } from 'react-router';

import { act, screen, waitFor } from '@testing-library/react';

import { getInstanceWithProcessMock } from 'src/__mocks__/getInstanceDataMock';
import { getPartyMock } from 'src/__mocks__/getPartyMock';
import { useInstanceDataQuery, useOptimisticallyUpdateInstance } from 'src/core/queries/instance';
import { InstanceProvider } from 'src/features/instance/InstanceContext';
import { useInstanceOwnerParty } from 'src/features/party/PartiesProvider';
import { InstanceRouter, renderWithDefaultProviders } from 'src/test/renderWithProviders';
import type { IInstanceWithProcess } from 'src/core/api-client/instance.api';

const first = { partyId: 1, guid: '75154373-aed4-41f7-95b4-e5b5115c2edc', ownerName: 'First Owner' };
const second = { partyId: 2, guid: '85154373-aed4-41f7-95b4-e5b5115c2edd', ownerName: 'Second Owner' };

function getInstanceOf({ partyId, guid, ownerName }: typeof first): IInstanceWithProcess {
  const instance = getInstanceWithProcessMock();
  instance.id = `${partyId}/${guid}`;
  instance.instanceOwner = { partyId: String(partyId), party: getPartyMock({ partyId, name: ownerName }) };
  instance.lastChanged = 'not updated';
  return instance;
}

function CurrentInstance() {
  const { data } = useInstanceDataQuery();
  const owner = useInstanceOwnerParty();
  const updateInstance = useOptimisticallyUpdateInstance();
  return (
    <>
      <div data-testid='id'>{data?.id}</div>
      <div data-testid='owner'>{owner?.name}</div>
      <div data-testid='lastChanged'>{data?.lastChanged}</div>
      <button onClick={() => updateInstance((instance) => ({ ...instance, lastChanged: 'updated' }))}>Update</button>
    </>
  );
}

describe('the current instance after going from one instance to another', () => {
  async function openFirstThenSecond() {
    const routerRef: { current: ReturnType<typeof createMemoryRouter> | undefined } = { current: undefined };
    await renderWithDefaultProviders({
      renderer: () => (
        <InstanceProvider>
          <CurrentInstance />
        </InstanceProvider>
      ),
      router: ({ children }) => (
        <InstanceRouter
          routerRef={routerRef}
          instanceId={`${first.partyId}/${first.guid}`}
        >
          {children}
        </InstanceRouter>
      ),
      waitUntilLoaded: false,
      queries: {
        getInstance: async ({ instanceOwnerPartyId }) =>
          getInstanceOf(instanceOwnerPartyId === String(first.partyId) ? first : second),
      },
    });
    await waitFor(() => expect(screen.getByTestId('owner')).toHaveTextContent(first.ownerName));

    const goTo = async ({ partyId, guid }: typeof first) => {
      await act(async () => routerRef.current?.navigate(`/instance/${partyId}/${guid}/Task_1/FormLayout`));
      await waitFor(() => expect(screen.getByTestId('id')).toHaveTextContent(`${partyId}/${guid}`));
    };
    await goTo(second);
    return { goTo };
  }

  it('reads the owner of the instance in the URL', async () => {
    await openFirstThenSecond();

    expect(screen.getByTestId('owner')).toHaveTextContent(second.ownerName);
  });

  it('updates the instance in the URL, and leaves the other one alone', async () => {
    const { goTo } = await openFirstThenSecond();

    act(() => screen.getByRole('button', { name: 'Update' }).click());
    await waitFor(() => expect(screen.getByTestId('lastChanged')).toHaveTextContent(/^updated$/));

    await goTo(first);
    expect(screen.getByTestId('lastChanged')).toHaveTextContent('not updated');
  });
});
