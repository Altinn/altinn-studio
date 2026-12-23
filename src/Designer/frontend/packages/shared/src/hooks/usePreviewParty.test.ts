import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, waitFor } from '@testing-library/react';
import { renderHookWithProviders } from '../mocks/renderHookWithProviders';
import { usePreviewParty, usePreviewShowsForm } from './usePreviewParty';
import { app, org } from '@designer/testing/testids';
import { applicationMetadata } from '../mocks/mocks';
import type { PartyTypesAllowed } from '../types/ApplicationMetadata';

const storageKey = `previewParty:${org}/${app}`;

const allowing = (partyTypesAllowed: Partial<PartyTypesAllowed>) =>
  vi.fn().mockResolvedValue({
    ...applicationMetadata,
    partyTypesAllowed: {
      bankruptcyEstate: false,
      organisation: false,
      person: false,
      subUnit: false,
      ...partyTypesAllowed,
    },
  });

const renderPreviewParty = (getAppMetadata = allowing({})) =>
  renderHookWithProviders(
    () => ({ party: usePreviewParty(org, app), showsForm: usePreviewShowsForm(org, app) }),
    { queries: { getAppMetadata } },
  );

describe('usePreviewParty', () => {
  afterEach(() => {
    localStorage.clear();
  });

  it('acts automatically for the person, until the developer chooses, in an app any party may start', async () => {
    const { result } = renderPreviewParty();

    await waitFor(() => expect(result.current.party.isPending).toBe(false));
    expect(result.current.party.choice).toBe('automatic');
    expect(result.current.party.party).toBe('person');
    expect(result.current.showsForm).toBe(true);
  });

  it.each([
    [{ organisation: true }, 'organization'],
    [{ subUnit: true }, 'subunit'],
    [{ bankruptcyEstate: true }, 'bankruptcyEstate'],
    [{ organisation: true, person: true }, 'person'],
  ])(
    'acts automatically for the first party the app lets start it, when the app allows %j',
    async (partyTypesAllowed, party) => {
      const { result } = renderPreviewParty(allowing(partyTypesAllowed));

      await waitFor(() => expect(result.current.party.isPending).toBe(false));
      expect(result.current.party.automaticParty).toBe(party);
      expect(result.current.party.party).toBe(party);
      expect(result.current.showsForm).toBe(true);
    },
  );

  it('acts for the chosen party, and tells that the app does not let it start the app', async () => {
    localStorage.setItem(storageKey, '"organization"');

    const { result } = renderPreviewParty(allowing({ person: true }));

    expect(result.current.showsForm).toBeUndefined();
    await waitFor(() => expect(result.current.party.isPending).toBe(false));
    expect(result.current.party.choice).toBe('organization');
    expect(result.current.party.party).toBe('organization');
    expect(result.current.party.isAllowed('person')).toBe(true);
    expect(result.current.party.isAllowed('organization')).toBe(false);
    expect(result.current.showsForm).toBe(false);
  });

  it('lets a bankruptcy estate start an app that allows organizations, as a main unit', async () => {
    const { result } = renderPreviewParty(allowing({ organisation: true }));

    await waitFor(() => expect(result.current.party.isPending).toBe(false));
    expect(result.current.party.isAllowed('bankruptcyEstate')).toBe(true);
    expect(result.current.party.isAllowed('subunit')).toBe(false);
  });

  it('keeps a choice for each app', () => {
    localStorage.setItem(`previewParty:${org}/another-app`, '"organization"');

    const { result } = renderPreviewParty();

    expect(result.current.party.choice).toBe('automatic');
  });

  it('acts automatically when the browser has kept something else', () => {
    localStorage.setItem(storageKey, '"selfIdentified"');

    const { result } = renderPreviewParty();

    expect(result.current.party.choice).toBe('automatic');
  });

  it('keeps the choice for this browser, and forgets it when the developer goes back to automatic', async () => {
    const { result } = renderPreviewParty();

    act(() => result.current.party.setChoice('subunit'));

    await waitFor(() => expect(result.current.party.party).toBe('subunit'));
    expect(localStorage.getItem(storageKey)).toBe('"subunit"');

    act(() => result.current.party.setChoice('automatic'));

    await waitFor(() => expect(result.current.party.choice).toBe('automatic'));
    expect(localStorage.getItem(storageKey)).toBeNull();
  });

  it('uses the choice on this page when the browser cannot store it', async () => {
    const { result } = renderPreviewParty();
    vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('Full', 'QuotaExceededError');
    });

    act(() => {
      expect(() => result.current.party.setChoice('organization')).toThrow();
    });

    await waitFor(() => expect(result.current.party.party).toBe('organization'));
    vi.restoreAllMocks();
  });
});
