import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClientProvider } from '@tanstack/react-query';
import type { QueryClient } from '@tanstack/react-query';
import { get } from 'app-shared/utils/networking';
import type * as Networking from 'app-shared/utils/networking';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import { OrgContext } from 'admin/contexts/OrgContext';
import { workflowCounts } from 'admin/testing/workflowCounts';
import { WorkflowProblems } from './WorkflowProblems';
import { createHttpErrorMock } from 'app-shared/mocks/httpErrorMock';

vi.mock('app-shared/utils/networking', async (importOriginal) => ({
  ...(await importOriginal<typeof Networking>()),
  get: vi.fn(),
}));

const environment = 'at23';
const envTitle = `${textMock('general.test_environment_alt').toLowerCase()} ${environment.toUpperCase()}`;
const orgMock = { username: org, full_name: 'Test Org', avatar_url: '', id: 1 };

const firstPageKey = '3a0e0f6e-4b1d-4a2a-9d31-6f8e2b7c1d55';
const secondPageKey = '8b1d4f2c-9e77-4a55-b0aa-1c2d3e4f5061';
const cursor = 'opaque-cursor';

const collection = (key: string) => ({
  key,
  namespace: `${org}/${app}`,
  createdAt: '2026-08-01T10:00:00Z',
  updatedAt: '2026-08-02T11:00:00Z',
  workflowCounts: workflowCounts({
    total: 6,
    primary: { failed: 2 },
    auxiliary: { active: 1, failed: 3 },
  }),
});

const page = (key: string, nextCursor: string | null) => ({
  data: [collection(key)],
  pageSize: 25,
  totalCount: 2,
  nextCursor,
});

const respondWith = (handler: (url: string) => unknown) => {
  vi.mocked(get).mockImplementation(async (url: string) => handler(url));
};

describe('WorkflowProblems', () => {
  it('lists failing instances from the discovery read with the counts that matter', async () => {
    respondWith(() => page(firstPageKey, null));
    renderWorkflowProblems();

    const link = await screen.findByRole('link', { name: firstPageKey });
    expect(link).toHaveAttribute('href', expect.stringContaining(`instances/${firstPageKey}`));
    const row = screen.getByRole('row', { name: new RegExp(firstPageKey) });
    const states = within(row).getAllByRole('listitem');
    expect(states.map((state) => state.textContent)).toEqual([
      textMock('admin.workflows.health.failed') +
        textMock('admin.workflows.problems.status.workflows', { count: 2 }),
      textMock('admin.workflows.health.auxiliary_workflow_failed') +
        textMock('admin.workflows.problems.status.workflows', { count: 3 }),
      textMock('admin.workflows.health.active'),
    ]);
    expect(
      screen.getByText(textMock('admin.workflows.problems.total', { total: 2 })),
    ).toBeInTheDocument();

    const requestedUrls = vi.mocked(get).mock.calls.map(([url]) => url as string);
    expect(requestedUrls.find((url) => url.includes('/collections'))).toContain('failures=Any');
  });

  it('says what the newest failure of each instance is, as the failure groups say it', async () => {
    const detail = "Service task 'archive' failed: the archive is closed";
    respondWith(() => ({
      ...page(firstPageKey, null),
      data: [
        {
          ...collection(firstPageKey),
          latestFailure: {
            workflowId: '0f2f7f0b-5b0c-4c58-8a52-2f0c7f6f1a10',
            failedAt: '2026-08-02T11:00:00Z',
            stepOperationId: 'SavePdf',
            stepLabels: {},
            httpStatusCode: 422,
            errorType: 'ServiceTaskFailedException',
            message: `AppCommand failed with client error UnprocessableEntity: ${JSON.stringify({ title: 'ServiceTaskFailedException', status: 422, detail })}`,
          },
        },
        collection(secondPageKey),
      ],
    }));
    renderWorkflowProblems();

    await screen.findByRole('link', { name: firstPageKey });
    const failing = screen.getByRole('row', { name: new RegExp(firstPageKey) });
    expect(
      screen.getByText(textMock('admin.workflows.problems.latest_failure')),
    ).toBeInTheDocument();
    expect(within(failing).getByText('ServiceTaskFailedException')).toBeInTheDocument();
    expect(
      within(failing).getByText(textMock('admin.workflows.error.http_status', { status: 422 }), {
        exact: false,
      }),
    ).toBeInTheDocument();
    expect(within(failing).getByText(detail)).toBeInTheDocument();
    expect(within(failing).queryByText(/AppCommand failed/)).not.toBeInTheDocument();

    const withoutFailure = screen.getByRole('row', { name: new RegExp(secondPageKey) });
    expect(within(withoutFailure).getAllByRole('cell')[1]).toHaveTextContent(/^-$/);
  });

  it('pages with the engine cursor, which is separate from the instance list pager', async () => {
    const user = userEvent.setup();
    respondWith((url) =>
      url.includes(`cursor=${cursor}`) ? page(secondPageKey, null) : page(firstPageKey, cursor),
    );
    renderWorkflowProblems();

    await screen.findByRole('link', { name: firstPageKey });
    await user.click(
      screen.getByRole('button', { name: textMock('admin.workflows.problems.fetch_more') }),
    );

    expect(await screen.findByRole('link', { name: secondPageKey })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: firstPageKey })).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: textMock('admin.workflows.problems.fetch_more') }),
    ).not.toBeInTheDocument();
  });

  it('keeps the loaded rows when loading more of them fails', async () => {
    const user = userEvent.setup();
    respondWith((url) =>
      url.includes(`cursor=${cursor}`)
        ? Promise.reject(createHttpErrorMock())
        : page(firstPageKey, cursor),
    );
    renderWorkflowProblems();

    await screen.findByRole('link', { name: firstPageKey });
    await user.click(
      screen.getByRole('button', { name: textMock('admin.workflows.problems.fetch_more') }),
    );

    expect(
      await screen.findByText(textMock('admin.workflows.problems.fetch_more_error')),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: firstPageKey })).toBeInTheDocument();
    expect(screen.queryByText(textMock('general.page_error_title'))).not.toBeInTheDocument();
  });

  it('narrows the discovery filter to a single failure kind', async () => {
    const user = userEvent.setup();
    respondWith(() => page(firstPageKey, null));
    renderWorkflowProblems();

    await screen.findByRole('link', { name: firstPageKey });
    await user.selectOptions(screen.getByRole('combobox'), JSON.stringify('Auxiliary'));

    await waitFor(() =>
      expect(
        vi
          .mocked(get)
          .mock.calls.map(([url]) => url as string)
          .some((url) => url.includes('failures=Auxiliary')),
      ).toBe(true),
    );
  });

  it('shows a collection key that is not an instance id as plain text, not as a dead link', async () => {
    const notAnInstanceKey = 'batch/nightly-cleanup';
    respondWith(() => page(notAnInstanceKey, null));
    renderWorkflowProblems();

    expect(await screen.findByRole('cell', { name: notAnInstanceKey })).toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });

  it('reports an empty discovery answer as nothing to fix', async () => {
    respondWith(() => null);
    renderWorkflowProblems();

    expect(
      await screen.findByText(textMock('admin.workflows.problems.no_results')),
    ).toBeInTheDocument();
  });

  it('reports an unreachable engine as unavailable rather than an error', async () => {
    const error = createHttpErrorMock(502, {
      type: 'urn:altinn:studio:gateway:workflow-engine-unavailable',
    });
    respondWith(() => Promise.reject(error));
    renderWorkflowProblems();

    expect(
      await screen.findByText(textMock('admin.workflows.unavailable', { envTitle })),
    ).toBeInTheDocument();
    expect(screen.queryByText(textMock('general.page_error_title'))).not.toBeInTheDocument();
  });

  it('falls back to the generic error state for a real failure', async () => {
    respondWith(() => Promise.reject(createHttpErrorMock()));
    renderWorkflowProblems();

    expect(await screen.findByText(textMock('general.page_error_title'))).toBeInTheDocument();
  });
});

const renderWorkflowProblems = (client: QueryClient = createQueryClientMock()) =>
  render(
    <MemoryRouter>
      <OrgContext.Provider value={orgMock}>
        <QueryClientProvider client={client}>
          <WorkflowProblems org={org} environment={environment} app={app} />
        </QueryClientProvider>
      </OrgContext.Provider>
    </MemoryRouter>,
  );
