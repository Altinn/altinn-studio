import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClientProvider } from '@tanstack/react-query';
import type { QueryClient } from '@tanstack/react-query';
import { get } from 'app-shared/utils/networking';
import type * as Networking from 'app-shared/utils/networking';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import { OrgContext } from 'admin/contexts/OrgContext';
import { workflowCounts } from 'admin/testing/workflowCounts';
import { InstancesSection } from './InstancesSection';

vi.mock('app-shared/utils/networking', async (importOriginal) => ({
  ...(await importOriginal<typeof Networking>()),
  get: vi.fn(),
}));

const environment = 'at23';
const orgMock = { username: org, full_name: 'Test Org', avatar_url: '', id: 1 };
const instanceGuid = '3a0e0f6e-4b1d-4a2a-9d31-6f8e2b7c1d55';
const failingGuid = '8b1d4f2c-9e77-4a55-b0aa-1c2d3e4f5061';

const collectionsUrl = (url: string) => url.includes('/collections');
const discoveryUrl = (url: string) => collectionsUrl(url) && url.includes('failures=');
const workflowEngineUrl = (url: string) => url.includes('/workflows/');
const failureGroupsUrl = (url: string) => url.endsWith('/workflows/failures');

/** The app libraries' version the running app reports; `null` for an app that does not answer. */
type MockOptions = { appLibVersion?: string | null };

const mockRequests = ({ appLibVersion = '9.0.0.175' }: MockOptions = {}) => {
  vi.mocked(get).mockImplementation(async (url: string) => {
    if (url.includes('/application-metadata')) {
      if (appLibVersion === null) {
        throw new Error('The app did not answer');
      }
      return { id: `${org}/${app}`, org, altinnNugetVersion: appLibVersion };
    }
    if (discoveryUrl(url)) {
      return {
        data: [
          {
            key: failingGuid,
            namespace: `${org}/${app}`,
            createdAt: '2026-08-01T10:00:00Z',
            workflowCounts: workflowCounts({ primary: { failed: 1 } }),
          },
        ],
        pageSize: 25,
        totalCount: 1,
      };
    }
    if (collectionsUrl(url)) {
      return null;
    }
    if (failureGroupsUrl(url)) {
      return {
        evaluatedAt: '2026-11-30T10:00:00Z',
        groups: [
          {
            stepOperationId: 'ExecuteServiceTask: 2',
            stepLabels: { stepName: 'SendToArchive' },
            httpStatusCode: 500,
            errorType: 'System.NullReferenceException',
            count: 1,
            firstFailedAt: '2026-11-30T09:00:00Z',
            lastFailedAt: '2026-11-30T09:00:00Z',
            sampleWorkflowId: 'aaaa1111-2222-4333-8444-555566667777',
            sampleCollectionKey: failingGuid,
            messageVariantCount: 1,
            messageVariants: [],
          },
        ],
      };
    }
    if (url.includes('/process-metadata')) {
      return [];
    }
    return { instances: [{ id: instanceGuid, org, app, isRead: true }] };
  });
};

const problemsTab = () =>
  screen.getByRole('tab', { name: textMock('admin.workflows.problems.title') });

const requestedUrls = () => vi.mocked(get).mock.calls.map(([url]) => url as string);

describe('InstancesSection', () => {
  it('shows an app on app libraries before v9 its instances alone, and asks the engine nothing', async () => {
    mockRequests({ appLibVersion: '8.5.1.0' });
    renderInstancesSection();

    expect(await screen.findByRole('link', { name: instanceGuid })).toBeInTheDocument();
    expect(screen.queryByRole('tab')).not.toBeInTheDocument();
    expect(screen.queryByText(textMock('admin.workflows.health'))).not.toBeInTheDocument();
    expect(requestedUrls().filter(workflowEngineUrl)).toHaveLength(0);
  });

  it('shows an app that cannot tell its app libraries as one before v9', async () => {
    mockRequests({ appLibVersion: null });
    renderInstancesSection();

    expect(await screen.findByRole('link', { name: instanceGuid })).toBeInTheDocument();
    expect(screen.queryByRole('tab')).not.toBeInTheDocument();
    expect(requestedUrls().filter(workflowEngineUrl)).toHaveLength(0);
  });

  it('shows the Storage instance list first and asks the engine for nothing but health', async () => {
    mockRequests();
    renderInstancesSection();

    expect(await screen.findByRole('link', { name: instanceGuid })).toBeInTheDocument();
    expect(problemsTab()).toBeInTheDocument();
    expect(requestedUrls().some(discoveryUrl)).toBe(false);
    expect(requestedUrls().some(failureGroupsUrl)).toBe(false);
  });

  it('runs the discovery read only once the problems view is selected', async () => {
    const user = userEvent.setup();
    mockRequests();
    renderInstancesSection();

    await screen.findByRole('link', { name: instanceGuid });
    await user.click(problemsTab());

    expect(await screen.findByRole('link', { name: failingGuid })).toBeInTheDocument();
    expect(await screen.findByRole('cell', { name: 'SendToArchive' })).toBeInTheDocument();
    await waitFor(() =>
      expect(
        vi
          .mocked(get)
          .mock.calls.map(([url]) => url as string)
          .filter(discoveryUrl),
      ).toHaveLength(1),
    );
  });
});

const renderInstancesSection = (client: QueryClient = createQueryClientMock()) =>
  render(
    <MemoryRouter initialEntries={[`/${org}/apps/${environment}/${app}`]}>
      <OrgContext.Provider value={orgMock}>
        <QueryClientProvider client={client}>
          <Routes>
            <Route
              path=':owner/apps/:environment/:app'
              element={<InstancesSection org={org} environment={environment} app={app} />}
            />
          </Routes>
        </QueryClientProvider>
      </OrgContext.Provider>
    </MemoryRouter>,
  );
