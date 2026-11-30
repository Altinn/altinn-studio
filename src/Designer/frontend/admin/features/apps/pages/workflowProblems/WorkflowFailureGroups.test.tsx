import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { QueryClientProvider } from '@tanstack/react-query';
import type { QueryClient } from '@tanstack/react-query';
import { get, post } from 'app-shared/utils/networking';
import type * as Networking from 'app-shared/utils/networking';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { createHttpErrorMock } from 'app-shared/mocks/httpErrorMock';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import type { WorkflowFailureGroup } from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import type { PersistentItemStatus } from 'admin/features/apps/types/workflows/WorkflowStatus';
import { formatDateAndTime } from 'admin/features/apps/utils/formatDateAndTime';
import { WorkflowFailureGroups } from './WorkflowFailureGroups';

vi.mock('app-shared/utils/networking', async (importOriginal) => ({
  ...(await importOriginal<typeof Networking>()),
  get: vi.fn(),
  post: vi.fn(),
}));

const environment = 'at23';
const evaluatedAt = '2026-11-30T10:00:00Z';
const instanceGuid = '3a0e0f6e-4b1d-4a2a-9d31-6f8e2b7c1d55';
const basePath = `/designer/api/v1/admin/workflows/${org}/${environment}/${app}/workflows`;

const archiveGroup: WorkflowFailureGroup = {
  stepOperationId: 'ExecuteServiceTask: 2',
  stepLabels: { stepName: 'SendToArchive' },
  httpStatusCode: 500,
  errorType: 'System.NullReferenceException',
  count: 41,
  firstFailedAt: '2026-11-29T08:00:00Z',
  lastFailedAt: '2026-11-30T09:00:00Z',
  sampleMessage: 'AppCommand failed with server error: {"title":"System.NullReferenceException"}',
  sampleWorkflowId: 'aaaa1111-2222-4333-8444-555566667777',
  sampleCollectionKey: instanceGuid,
};

const smallGroup: WorkflowFailureGroup = {
  stepOperationId: 'EndTask: 0',
  stepLabels: {},
  httpStatusCode: null,
  errorType: null,
  count: 3,
  firstFailedAt: '2026-11-30T08:00:00Z',
  lastFailedAt: '2026-11-30T08:30:00Z',
  sampleWorkflowId: 'bbbb1111-2222-4333-8444-555566667777',
  sampleCollectionKey: 'batch/nightly',
};

const respondWithGroups = (
  groups: WorkflowFailureGroup[] | null,
  statusOf: (workflowId: string) => PersistentItemStatus = () => 'Enqueued',
) => {
  vi.mocked(get).mockImplementation(async (url: string) => {
    if (url.endsWith('/workflows/failures')) {
      return groups === null ? null : { evaluatedAt, groups };
    }
    const workflowId = url.slice(url.lastIndexOf('/') + 1);
    return { databaseId: workflowId, overallStatus: statusOf(workflowId), steps: [] };
  });
};

/** Opens the resume dialog of the one group the test renders. */
const openResumeDialog = (user: ReturnType<typeof userEvent.setup>) =>
  user.click(
    screen.getByRole('button', { name: textMock('admin.workflows.failure_groups.resume') }),
  );

const confirmButton = () =>
  screen.getByRole('button', {
    name: textMock('admin.workflows.failure_groups.resume.confirm'),
    hidden: true,
  });

const select = (labelKey: string) =>
  screen.queryByRole('combobox', { name: textMock(labelKey), hidden: true });

describe('WorkflowFailureGroups', () => {
  beforeEach(() => {
    vi.mocked(get).mockReset();
    vi.mocked(post).mockReset();
  });

  it('lists the causes with what the step is called, the error and how many it failed', async () => {
    respondWithGroups([archiveGroup, smallGroup]);
    renderFailureGroups();

    const row = within(await screen.findByRole('row', { name: /SendToArchive/ }));
    expect(row.getByText('System.NullReferenceException')).toBeInTheDocument();
    expect(
      row.getByText(textMock('admin.workflows.error.http_status', { status: 500 }), {
        exact: false,
      }),
    ).toBeInTheDocument();
    expect(row.getByRole('cell', { name: '41' })).toBeInTheDocument();
    expect(
      row.getByRole('link', { name: textMock('admin.workflows.failure_groups.example_link') }),
    ).toHaveAttribute('href', `/instances/${instanceGuid}`);

    const untyped = within(screen.getByRole('row', { name: /EndTask: 0/ }));
    expect(
      untyped.getByText(textMock('admin.workflows.failure_groups.no_error_type')),
    ).toBeInTheDocument();
    expect(untyped.queryByRole('link')).not.toBeInTheDocument();
  });

  it('shows nothing when no workflow has failed', async () => {
    respondWithGroups(null);
    renderFailureGroups();

    await waitFor(() => expect(get).toHaveBeenCalled());
    expect(screen.queryByRole('heading')).not.toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('shows nothing in an environment that lacks the read', async () => {
    vi.mocked(get).mockRejectedValue(createHttpErrorMock(404));
    renderFailureGroups();

    await waitFor(() => expect(get).toHaveBeenCalled());
    expect(screen.queryByRole('heading')).not.toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('resumes a few workflows as a test by default, and says how they ended', async () => {
    const user = userEvent.setup();
    const resumed = ['w1', 'w2', 'w3', 'w4', 'w5'];
    respondWithGroups([archiveGroup], (workflowId) =>
      workflowId === 'w5' ? 'Enqueued' : 'Completed',
    );
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed,
      cascadeResumed: [],
      lastReleaseAt: '2026-11-30T10:00:05Z',
      remaining: 36,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(confirmButton());

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(post).toHaveBeenCalledWith(`${basePath}/resume`, {
      stepOperationId: 'ExecuteServiceTask: 2',
      stepLabels: { stepName: 'SendToArchive' },
      httpStatusCode: 500,
      errorType: 'System.NullReferenceException',
      failedBefore: evaluatedAt,
      limit: 5,
    });

    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.test.outcome', {
          completed: 4,
          failed: 0,
          active: 1,
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        textMock('admin.workflows.failure_groups.result.test', {
          count: 5,
          step: 'SendToArchive',
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();
  });

  it('warns when a workflow of the test fails again', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup], (workflowId) =>
      workflowId === 'w1' ? 'Failed' : 'Completed',
    );
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: ['w1', 'w2'],
      cascadeResumed: [],
      remaining: 39,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(confirmButton());

    expect(
      await screen.findByText(textMock('admin.workflows.failure_groups.result.test.failed'), {
        exact: false,
      }),
    ).toBeInTheDocument();
  });

  it('resumes the whole group at the chosen pace when the operator asks for all of it', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup]);
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: Array.from({ length: 41 }, (_, index) => `w${index}`),
      cascadeResumed: [],
      lastReleaseAt: '2026-11-30T10:00:25Z',
      remaining: 0,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.selectOptions(select('admin.workflows.failure_groups.resume.scope'), 'all');
    await user.click(confirmButton());

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(post).toHaveBeenCalledWith(
      `${basePath}/resume`,
      expect.objectContaining({ failedBefore: evaluatedAt, limit: 1000, perMinute: 120 }),
    );
    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.all', {
          count: 41,
          step: 'SendToArchive',
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(get).not.toHaveBeenCalledWith(`${basePath}/w0`, expect.anything());
  });

  it('offers no test for a group that is no larger than one', async () => {
    const user = userEvent.setup();
    respondWithGroups([smallGroup]);
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: ['w1', 'w2', 'w3'],
      cascadeResumed: [],
      remaining: 0,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'EndTask: 0' });

    await openResumeDialog(user);
    expect(select('admin.workflows.failure_groups.resume.scope')).not.toBeInTheDocument();
    await user.selectOptions(select('admin.workflows.failure_groups.resume.pace'), 'unlimited');
    await user.click(confirmButton());

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    const request = vi.mocked(post).mock.calls[0][1] as Record<string, unknown>;
    expect(request).toMatchObject({
      stepOperationId: 'EndTask: 0',
      stepLabels: {},
      httpStatusCode: null,
      errorType: null,
      limit: 1000,
    });
    expect(request).not.toHaveProperty('perMinute');
  });

  it('says so when the resume fails, and keeps the groups', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup]);
    vi.mocked(post).mockRejectedValue(createHttpErrorMock(502));
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(confirmButton());

    expect(
      await screen.findByText(textMock('admin.workflows.failure_groups.resume.error')),
    ).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'SendToArchive' })).toBeInTheDocument();
  });

  it('tells the operator which failures the resume takes', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup]);
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);

    expect(
      screen.getByText(
        textMock('admin.workflows.failure_groups.resume.description', {
          step: 'SendToArchive',
          time: formatDateAndTime(evaluatedAt),
        }),
      ),
    ).toBeInTheDocument();
  });
});

const renderFailureGroups = (client: QueryClient = createQueryClientMock()) =>
  render(
    <MemoryRouter>
      <QueryClientProvider client={client}>
        <WorkflowFailureGroups org={org} environment={environment} app={app} />
      </QueryClientProvider>
    </MemoryRouter>,
  );
