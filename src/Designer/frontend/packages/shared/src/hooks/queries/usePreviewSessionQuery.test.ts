import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, waitFor } from '@testing-library/react';
import { renderHookWithProviders } from '../../mocks/renderHookWithProviders';
import { usePreviewSessionQuery } from './usePreviewSessionQuery';
import { usePreviewParty } from '../usePreviewParty';
import { app, org } from '@designer/testing/testids';
import { applicationMetadata } from '../../mocks/mocks';

const firstSessionUrl = 'https://preview.example/first/';
const secondSessionUrl = 'https://preview.example/second/';
const minutes = (count: number): number => count * 60 * 1000;

const setVisibility = (visibilityState: DocumentVisibilityState): void => {
  Object.defineProperty(document, 'visibilityState', {
    value: visibilityState,
    configurable: true,
  });
  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });
};

const renderSessionQuery = () => {
  const startPreviewSession = vi
    .fn()
    .mockResolvedValueOnce({ url: firstSessionUrl })
    .mockResolvedValueOnce({ url: secondSessionUrl });
  const { result } = renderHookWithProviders(() => usePreviewSessionQuery(org, app), {
    queries: { startPreviewSession },
  });
  return { result, startPreviewSession };
};

describe('usePreviewSessionQuery', () => {
  afterEach(() => {
    localStorage.clear();
    vi.useRealTimers();
    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true });
  });

  it('starts a new session when the page shows again after being hidden for longer than the session may last', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    const { result, startPreviewSession } = renderSessionQuery();
    await waitFor(() => expect(result.current.data?.url).toBe(firstSessionUrl));

    setVisibility('hidden');
    vi.setSystemTime(Date.now() + minutes(21));
    setVisibility('visible');

    await waitFor(() => expect(result.current.data?.url).toBe(secondSessionUrl));
    expect(startPreviewSession).toHaveBeenCalledTimes(2);
  });

  it('starts a session for the party the user acts for, and a new one for another party', async () => {
    const startPreviewSession = vi
      .fn()
      .mockResolvedValueOnce({ url: firstSessionUrl })
      .mockResolvedValueOnce({ url: secondSessionUrl });
    const { result } = renderHookWithProviders(
      () => ({ session: usePreviewSessionQuery(org, app), party: usePreviewParty(org, app) }),
      { queries: { startPreviewSession } },
    );
    await waitFor(() => expect(result.current.session.data?.url).toBe(firstSessionUrl));

    act(() => result.current.party.setChoice('organization'));

    await waitFor(() => expect(result.current.session.data?.url).toBe(secondSessionUrl));
    expect(startPreviewSession).toHaveBeenNthCalledWith(1, org, app, 'person');
    expect(startPreviewSession).toHaveBeenNthCalledWith(2, org, app, 'organization');
  });

  it('starts the session for the chosen party, also one the app does not let start it', async () => {
    localStorage.setItem(`previewParty:${org}/${app}`, '"organization"');
    const startPreviewSession = vi.fn().mockResolvedValue({ url: firstSessionUrl });
    const getAppMetadata = vi.fn().mockResolvedValue({
      ...applicationMetadata,
      partyTypesAllowed: {
        bankruptcyEstate: false,
        organisation: false,
        person: true,
        subUnit: false,
      },
    });

    const { result } = renderHookWithProviders(() => usePreviewSessionQuery(org, app), {
      queries: { startPreviewSession, getAppMetadata },
    });

    await waitFor(() => expect(result.current.data?.url).toBe(firstSessionUrl));
    expect(startPreviewSession).toHaveBeenCalledTimes(1);
    expect(startPreviewSession).toHaveBeenCalledWith(org, app, 'organization');
  });

  it('keeps the session when the page was hidden for a shorter time', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    const { result, startPreviewSession } = renderSessionQuery();
    await waitFor(() => expect(result.current.data?.url).toBe(firstSessionUrl));

    setVisibility('hidden');
    vi.setSystemTime(Date.now() + minutes(19));
    setVisibility('visible');

    expect(result.current.data?.url).toBe(firstSessionUrl);
    expect(startPreviewSession).toHaveBeenCalledTimes(1);
  });
});
