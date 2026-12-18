import { beforeEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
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
  messageVariantCount: 1,
  messageVariants: [],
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
  messageVariantCount: 1,
  messageVariants: [],
};

const archiveDown = 'Archive answered 503 for instance */*';
const emptySigneeList = 'Signee list is empty';
const variantInstanceGuid = '7c1d5a0e-0f6e-4b1d-9d31-3a0e2b7c6f8e';

const mixedGroup: WorkflowFailureGroup = {
  ...archiveGroup,
  messageVariantCount: 2,
  messageVariants: [
    {
      normalizedMessage: archiveDown,
      count: 38,
      firstFailedAt: '2026-11-29T08:00:00Z',
      lastFailedAt: '2026-11-30T09:00:00Z',
      sampleWorkflowId: 'aaaa1111-2222-4333-8444-555566667777',
      sampleCollectionKey: variantInstanceGuid,
    },
    {
      normalizedMessage: emptySigneeList,
      count: 3,
      firstFailedAt: '2026-11-30T07:00:00Z',
      lastFailedAt: '2026-11-30T07:30:00Z',
      sampleWorkflowId: 'dddd1111-2222-4333-8444-555566667777',
    },
  ],
};

const respondWithGroups = (
  groups: WorkflowFailureGroup[] | null,
  statusOf: (workflowId: string) => PersistentItemStatus = () => 'Enqueued',
  instanceOf: (workflowId: string) => string | undefined = () => undefined,
) => {
  vi.mocked(get).mockImplementation(async (url: string) => {
    if (url.endsWith('/workflows/failures')) {
      return groups === null ? null : { evaluatedAt, groups };
    }
    if (url.endsWith('/process-metadata')) {
      return [{ id: 'Form', name: 'Utfylling', dataTypeTags: [] }];
    }
    const workflowId = url.slice(url.lastIndexOf('/') + 1);
    return {
      databaseId: workflowId,
      collectionKey: instanceOf(workflowId),
      overallStatus: statusOf(workflowId),
      steps: [],
    };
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

const amountField = () =>
  screen.getByRole('spinbutton', {
    name: textMock('admin.workflows.failure_groups.resume.scope'),
    hidden: true,
  });

const allButton = (count: number) =>
  screen.getByRole('button', {
    name: textMock('admin.workflows.failure_groups.resume.scope.all', { count }),
    hidden: true,
  });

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

  it('shows the message of a group whose failures have the same one, and no placeholder error type', async () => {
    respondWithGroups([
      {
        ...smallGroup,
        httpStatusCode: 422,
        errorType: 'Not specified',
        sampleMessage:
          'AppCommand failed with client error UnprocessableEntity: {"title":"Not specified","status":422,"detail":"Could not read form data."}',
      },
    ]);
    renderFailureGroups();

    const row = within(await screen.findByRole('row', { name: /EndTask: 0/ }));
    expect(row.getByText('Could not read form data.')).toBeInTheDocument();
    expect(
      row.getByText(textMock('admin.workflows.error.http_status', { status: 422 })),
    ).toBeInTheDocument();
    expect(row.queryByText(/Not specified/)).not.toBeInTheDocument();
    expect(row.queryByText(/AppCommand failed/)).not.toBeInTheDocument();
  });

  it('says once what the messages of a group all start with', async () => {
    const user = userEvent.setup();
    const problem = (detail: string): string =>
      `AppCommand failed with client error UnprocessableEntity: {"title":"ServiceTaskFailedException","status":422,"detail":"${detail}"}`;
    respondWithGroups([
      {
        ...mixedGroup,
        messageVariants: [
          {
            ...mixedGroup.messageVariants[0],
            normalizedMessage: problem(
              "Service task 'verify' failed: Cost centre lookup failed for *",
            ),
          },
          {
            ...mixedGroup.messageVariants[1],
            normalizedMessage: problem("Service task 'verify' failed: The registry is closed"),
          },
        ],
      },
    ]);
    renderFailureGroups();
    const groupRow = within(await screen.findByRole('row', { name: /SendToArchive/ }));
    expect(groupRow.getByText("Service task 'verify' failed")).toBeInTheDocument();

    const row = within(screen.getByRole('row', { name: /^Cost centre lookup failed for \*/ }));
    await user.click(
      row.getByRole('button', { name: textMock('admin.workflows.failure_groups.resume') }),
    );
    expect(
      within(screen.getByRole('dialog')).getByText(
        "Service task 'verify' failed: Cost centre lookup failed for *",
      ),
    ).toBeInTheDocument();
  });

  it('says which process task the failed step ran for, by the name the app gives the task', async () => {
    respondWithGroups([
      {
        ...smallGroup,
        stepOperationId: 'OnTaskEndingHook',
        stepLabels: { processNextElement: 'Form' },
      },
    ]);
    renderFailureGroups();

    const row = within(await screen.findByRole('row', { name: /OnTaskEndingHook/ }));
    expect(
      await row.findByText(textMock('admin.workflows.failure_groups.task', { task: 'Utfylling' })),
    ).toBeInTheDocument();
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
    expect(amountField()).toHaveValue(5);
    expect(select('admin.workflows.failure_groups.resume.pace')).not.toBeInTheDocument();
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
        textMock('admin.workflows.failure_groups.result.outcome', {
          completed: 4,
          failed: 0,
          active: 1,
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        textMock('admin.workflows.failure_groups.result.queued', {
          count: 5,
          step: 'SendToArchive',
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('admin.workflows.failure_groups.result.rest', { count: 36 }), {
        exact: false,
      }),
    ).toBeInTheDocument();
  });

  it('resumes the number of workflows the operator asks for, at the chosen pace', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup], () => 'Completed');
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: Array.from({ length: 20 }, (_, index) => `w${index}`),
      cascadeResumed: [],
      lastReleaseAt: '2026-11-30T10:00:15Z',
      remaining: 21,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.clear(amountField());
    await user.type(amountField(), '20');
    await user.selectOptions(select('admin.workflows.failure_groups.resume.pace'), '30');
    await user.click(confirmButton());

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(post).toHaveBeenCalledWith(
      `${basePath}/resume`,
      expect.objectContaining({ failedBefore: evaluatedAt, limit: 20, perMinute: 30 }),
    );
    expect(
      await screen.findByText(textMock('admin.workflows.failure_groups.result.rest.succeeded'), {
        exact: false,
      }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('admin.workflows.failure_groups.result.rest', { count: 21 }), {
        exact: false,
      }),
    ).toBeInTheDocument();
  });

  it('does not resume a number of workflows the group does not hold', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup]);
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    for (const amount of ['42', '0', '']) {
      await user.clear(amountField());
      if (amount) {
        await user.type(amountField(), amount);
      }
      expect(
        screen.getByText(
          textMock('admin.workflows.failure_groups.resume.scope.error', { count: 41 }),
        ),
      ).toBeInTheDocument();
      expect(confirmButton()).toBeDisabled();
    }

    await user.type(amountField(), '41');
    expect(confirmButton()).toBeEnabled();
    expect(post).not.toHaveBeenCalled();
  });

  it('proposes a few again when the dialog is opened again', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup]);
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(allButton(41));
    expect(amountField()).toHaveValue(41);
    await user.click(
      screen.getByRole('button', { name: textMock('general.cancel'), hidden: true }),
    );

    await openResumeDialog(user);
    expect(amountField()).toHaveValue(5);
  });

  it('warns when a workflow fails again while a rest is left', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup], (workflowId) =>
      workflowId === 'w1' ? 'Failed' : 'Completed',
    );
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: ['w1', 'w2', 'w3', 'w4', 'w5'],
      cascadeResumed: [],
      remaining: 36,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(confirmButton());

    expect(
      await screen.findByText(textMock('admin.workflows.failure_groups.result.rest.failed'), {
        exact: false,
      }),
    ).toBeInTheDocument();
  });

  it('resumes the whole group at the chosen pace when the operator asks for all of it, and follows each workflow', async () => {
    const user = userEvent.setup();
    const statuses: Record<string, PersistentItemStatus> = { w0: 'Enqueued', w7: 'Failed' };
    respondWithGroups(
      [archiveGroup],
      (workflowId) => statuses[workflowId] ?? 'Completed',
      (workflowId) => (workflowId === 'w7' ? variantInstanceGuid : undefined),
    );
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
    await user.click(allButton(41));
    await user.click(confirmButton());

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(post).toHaveBeenCalledWith(
      `${basePath}/resume`,
      expect.objectContaining({ failedBefore: evaluatedAt, limit: 1000, perMinute: 120 }),
    );
    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.queued', {
          count: 41,
          step: 'SendToArchive',
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.outcome', {
          completed: 39,
          failed: 1,
          active: 1,
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();

    const list = within(
      screen.getByRole('region', {
        name: textMock('admin.workflows.failure_groups.result.list.label'),
      }),
    );
    const rows = list.getAllByRole('row').slice(1);
    expect(rows).toHaveLength(41);
    const failedAgain = within(rows[0]);
    expect(failedAgain.getByRole('link', { name: variantInstanceGuid })).toHaveAttribute(
      'href',
      `/instances/${variantInstanceGuid}`,
    );
    expect(failedAgain.getByText(textMock('admin.workflows.status.failed'))).toBeInTheDocument();
    expect(
      within(rows[1]).getByText(textMock('admin.workflows.status.enqueued')),
    ).toBeInTheDocument();
  });

  it('does not follow each workflow of a resume larger than the panel reads one by one', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup]);
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: Array.from({ length: 101 }, (_, index) => `w${index}`),
      cascadeResumed: [],
      remaining: 0,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(allButton(41));
    await user.click(confirmButton());

    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.not_followed', { max: 100 }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
    expect(get).not.toHaveBeenCalledWith(`${basePath}/w0`, expect.anything());
  });

  it('proposes all of a group that is no larger than a test, and releases them at once', async () => {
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
    expect(amountField()).toHaveValue(3);
    expect(select('admin.workflows.failure_groups.resume.pace')).not.toBeInTheDocument();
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

  it('says it does not know whether anything was resumed when the answer never arrived, and keeps the groups', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup]);
    vi.mocked(post).mockRejectedValue(createHttpErrorMock(502));
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(confirmButton());

    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.stopped.unknown', { count: 5 }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('admin.workflows.failure_groups.result.stopped.advice'), {
        exact: false,
      }),
    ).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: 'SendToArchive' })).toBeInTheDocument();
  });

  it('says nothing was resumed when the engine refused the request', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup]);
    vi.mocked(post).mockRejectedValue(createHttpErrorMock(400));
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(confirmButton());

    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.stopped.refused', { count: 5 }),
        { exact: false },
      ),
    ).toBeInTheDocument();
  });

  it('says how many were resumed before a later request of the run failed', async () => {
    const user = userEvent.setup();
    respondWithGroups([{ ...archiveGroup, count: 2100 }]);
    vi.mocked(post)
      .mockResolvedValueOnce({
        resumedAt: '2026-11-30T10:00:05Z',
        resumed: Array.from({ length: 1000 }, (_, index) => `w${index}`),
        cascadeResumed: [],
        remaining: 1100,
      })
      .mockRejectedValueOnce(createHttpErrorMock(502));
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(allButton(2100));
    await user.click(confirmButton());

    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.queued', {
          count: 1000,
          step: 'SendToArchive',
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(post).toHaveBeenCalledTimes(2);
    expect(
      screen.getByText(
        textMock('admin.workflows.failure_groups.result.stopped.unknown', { count: 1000 }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByText(textMock('admin.workflows.failure_groups.result.remaining'), {
        exact: false,
      }),
    ).not.toBeInTheDocument();
  });

  it('follows the workflows the engine resumed because they depend on a resumed one', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup], (workflowId) =>
      workflowId === 'dependent' ? 'Failed' : 'Completed',
    );
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: ['parent'],
      cascadeResumed: ['dependent'],
      remaining: 40,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    expect(
      screen.getByText(textMock('admin.workflows.failure_groups.resume.dependents')),
    ).toBeInTheDocument();
    await user.clear(amountField());
    await user.type(amountField(), '1');
    await user.click(confirmButton());

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(post).toHaveBeenCalledWith(`${basePath}/resume`, expect.objectContaining({ limit: 1 }));
    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.outcome', {
          completed: 1,
          failed: 1,
          active: 0,
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('admin.workflows.failure_groups.result.dependents', { count: 1 }), {
        exact: false,
      }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('admin.workflows.failure_groups.result.rest.failed'), {
        exact: false,
      }),
    ).toBeInTheDocument();

    const list = within(
      screen.getByRole('region', {
        name: textMock('admin.workflows.failure_groups.result.list.label'),
      }),
    );
    const failedAgain = within(list.getAllByRole('row')[1]);
    expect(failedAgain.getByText('dependent')).toBeInTheDocument();
    expect(
      failedAgain.getByText(textMock('admin.workflows.failure_groups.result.list.dependent')),
    ).toBeInTheDocument();
  });

  it('does not follow each workflow when the dependents take the resume past what the panel reads', async () => {
    const user = userEvent.setup();
    respondWithGroups([archiveGroup]);
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: Array.from({ length: 41 }, (_, index) => `w${index}`),
      cascadeResumed: Array.from({ length: 60 }, (_, index) => `d${index}`),
      remaining: 0,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(allButton(41));
    await user.click(confirmButton());

    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.dependents', { count: 60 }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
  });

  it('reads a workflow anew when the next run resumes it again', async () => {
    const user = userEvent.setup();
    let status: PersistentItemStatus = 'Failed';
    respondWithGroups([{ ...smallGroup, count: 1 }], () => status);
    const answer = { resumed: ['w1'], cascadeResumed: [], remaining: 0 };
    vi.mocked(post)
      .mockResolvedValueOnce({ ...answer, resumedAt: '2026-11-30T10:00:05Z' })
      .mockImplementationOnce(async () => {
        status = 'Completed';
        return { ...answer, resumedAt: '2026-11-30T10:00:25Z' };
      });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'EndTask: 0' });
    const outcome = (completed: number, failed: number) =>
      textMock('admin.workflows.failure_groups.result.outcome', { completed, failed, active: 0 });

    await openResumeDialog(user);
    await user.click(confirmButton());
    await screen.findByText(outcome(0, 1), { exact: false });

    await openResumeDialog(user);
    await user.click(confirmButton());

    expect(await screen.findByText(outcome(1, 0), { exact: false })).toBeInTheDocument();
    expect(post).toHaveBeenCalledTimes(2);
  });

  it('reads a workflow anew when it is resumed again after the operator left the view and came back', async () => {
    const user = userEvent.setup();
    const client = createQueryClientMock();
    let status: PersistentItemStatus = 'Failed';
    respondWithGroups([{ ...smallGroup, count: 1 }], () => status);
    const answer = { resumed: ['w1'], cascadeResumed: [], remaining: 0 };
    vi.mocked(post)
      .mockResolvedValueOnce({ ...answer, resumedAt: '2026-11-30T10:00:05Z' })
      .mockImplementationOnce(async () => {
        status = 'Completed';
        return { ...answer, resumedAt: '2026-11-30T10:00:25Z' };
      });
    const outcome = (completed: number, failed: number) =>
      textMock('admin.workflows.failure_groups.result.outcome', { completed, failed, active: 0 });

    const { unmount } = renderFailureGroups(client);
    await screen.findByRole('cell', { name: 'EndTask: 0' });
    await openResumeDialog(user);
    await user.click(confirmButton());
    await screen.findByText(outcome(0, 1), { exact: false });
    unmount();

    renderFailureGroups(client);
    await screen.findByRole('cell', { name: 'EndTask: 0' });
    await openResumeDialog(user);
    await user.click(confirmButton());

    expect(await screen.findByText(outcome(1, 0), { exact: false })).toBeInTheDocument();
  });

  it('says the status is unknown, with what it was last read as, when a later read fails', async () => {
    const user = userEvent.setup();
    const client = createQueryClientMock();
    respondWithGroups([{ ...smallGroup, count: 1 }], () => 'Processing');
    const read = vi.mocked(get).getMockImplementation()!;
    let isLost = false;
    vi.mocked(get).mockImplementation((url, options) =>
      isLost && url.endsWith('/w1') ? Promise.reject(createHttpErrorMock(502)) : read(url, options),
    );
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: ['w1'],
      cascadeResumed: [],
      remaining: 0,
    });
    const outcome = (active: number) =>
      textMock('admin.workflows.failure_groups.result.outcome', {
        completed: 0,
        failed: 0,
        active,
      });
    renderFailureGroups(client);
    await screen.findByRole('cell', { name: 'EndTask: 0' });
    await openResumeDialog(user);
    await user.click(confirmButton());
    await screen.findByText(outcome(1), { exact: false });

    isLost = true;
    await act(() =>
      client.invalidateQueries({ predicate: ({ queryKey }) => queryKey.includes('w1') }),
    );

    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.unknown', { count: 1 }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(screen.getByText(outcome(0), { exact: false })).toBeInTheDocument();
    const row = within(
      within(
        screen.getByRole('region', {
          name: textMock('admin.workflows.failure_groups.result.list.label'),
        }),
      ).getAllByRole('row')[1],
    );
    expect(
      row.getByText(textMock('admin.workflows.failure_groups.result.list.unknown')),
    ).toBeInTheDocument();
    expect(
      row.getByText(textMock('admin.workflows.failure_groups.result.list.last_known')),
    ).toBeInTheDocument();
    expect(row.getByText(textMock('admin.workflows.status.processing'))).toBeInTheDocument();

    isLost = false;
    await act(() =>
      client.invalidateQueries({ predicate: ({ queryKey }) => queryKey.includes('w1') }),
    );
    expect(await screen.findByText(outcome(1), { exact: false })).toBeInTheDocument();
  });

  it('says the status is unknown, and not that the workflow is underway, when it cannot be read', async () => {
    const user = userEvent.setup();
    respondWithGroups([{ ...smallGroup, count: 1 }]);
    const read = vi.mocked(get).getMockImplementation()!;
    vi.mocked(get).mockImplementation((url, options) =>
      url.endsWith('/w1') ? Promise.reject(createHttpErrorMock(502)) : read(url, options),
    );
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: ['w1'],
      cascadeResumed: [],
      remaining: 0,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'EndTask: 0' });

    await openResumeDialog(user);
    await user.click(confirmButton());

    expect(
      await screen.findByText(
        textMock('admin.workflows.failure_groups.result.unknown', { count: 1 }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        textMock('admin.workflows.failure_groups.result.outcome', {
          completed: 0,
          failed: 0,
          active: 0,
        }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('admin.workflows.failure_groups.result.list.unknown')),
    ).toBeInTheDocument();
  });

  it('does not let the operator start a paced run the engine would refuse partway', async () => {
    const user = userEvent.setup();
    respondWithGroups([{ ...archiveGroup, count: 44001 }]);
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    await openResumeDialog(user);
    await user.click(allButton(44001));
    expect(confirmButton()).toBeEnabled();

    await user.selectOptions(select('admin.workflows.failure_groups.resume.pace'), '30');
    expect(
      screen.getByText(textMock('admin.workflows.failure_groups.resume.pace.too_slow')),
    ).toBeInTheDocument();
    expect(confirmButton()).toBeDisabled();

    await user.selectOptions(select('admin.workflows.failure_groups.resume.pace'), 'unlimited');
    expect(confirmButton()).toBeEnabled();
    expect(post).not.toHaveBeenCalled();
  });

  it('lists the messages of a group that has several under it', async () => {
    respondWithGroups([mixedGroup]);
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    const largest = within(screen.getByRole('row', { name: /Archive answered 503/ }));
    expect(largest.getByRole('cell', { name: '38' })).toBeInTheDocument();
    expect(
      largest.getByRole('link', { name: textMock('admin.workflows.failure_groups.example_link') }),
    ).toHaveAttribute('href', `/instances/${variantInstanceGuid}`);
    const smallest = within(screen.getByRole('row', { name: /Signee list is empty/ }));
    expect(smallest.getByRole('cell', { name: '3' })).toBeInTheDocument();
    expect(
      screen.queryByText(textMock('admin.workflows.failure_groups.variants.truncated'), {
        exact: false,
      }),
    ).not.toBeInTheDocument();
  });

  it('lists the largest messages of a group with many, and the rest when the operator asks', async () => {
    const user = userEvent.setup();
    const messages = Array.from({ length: 7 }, (_, index) => `Archive rejected field ${index}`);
    respondWithGroups([
      {
        ...mixedGroup,
        messageVariantCount: 7,
        messageVariants: messages.map((normalizedMessage) => ({
          ...mixedGroup.messageVariants[0],
          normalizedMessage,
        })),
      },
    ]);
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    expect(screen.getByRole('row', { name: /Archive rejected field 4/ })).toBeInTheDocument();
    expect(screen.queryByRole('row', { name: /Archive rejected field 5/ })).not.toBeInTheDocument();

    await user.click(
      screen.getByRole('button', {
        name: textMock('admin.workflows.failure_groups.variants.show_all', { count: 7 }),
      }),
    );
    expect(screen.getByRole('row', { name: /Archive rejected field 6/ })).toBeInTheDocument();

    await user.click(
      screen.getByRole('button', {
        name: textMock('admin.workflows.failure_groups.variants.show_fewer'),
      }),
    );
    expect(screen.queryByRole('row', { name: /Archive rejected field 6/ })).not.toBeInTheDocument();
  });

  it("lists a message that is the app's problem details by its detail, in the table and in the dialog", async () => {
    const user = userEvent.setup();
    const problem = (detail: string): string =>
      `AppCommand failed with client error UnprocessableEntity: {"title":"ServiceTaskFailedException","status":422,"detail":"${detail}","nonRetryable":true}`;
    respondWithGroups([
      {
        ...mixedGroup,
        messageVariants: [
          {
            ...mixedGroup.messageVariants[0],
            normalizedMessage: problem('Cost centre lookup failed for *'),
          },
          {
            ...mixedGroup.messageVariants[1],
            normalizedMessage: problem('The registry is closed'),
          },
        ],
      },
    ]);
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    expect(screen.queryByText(/AppCommand failed/)).not.toBeInTheDocument();
    const row = within(screen.getByRole('row', { name: /^Cost centre lookup failed for \*/ }));
    await user.click(
      row.getByRole('button', { name: textMock('admin.workflows.failure_groups.resume') }),
    );
    expect(
      within(screen.getByRole('dialog')).getByText('Cost centre lookup failed for *'),
    ).toBeInTheDocument();
  });

  it('says so when the engine returned only the largest of the messages', async () => {
    respondWithGroups([{ ...mixedGroup, messageVariantCount: 57 }]);
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    expect(
      screen.getByText(
        textMock('admin.workflows.failure_groups.variants.truncated', { shown: 2, total: 57 }),
      ),
    ).toBeInTheDocument();
  });

  it('resumes only the failures with the message the operator picked', async () => {
    const user = userEvent.setup();
    respondWithGroups([mixedGroup]);
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: ['w1', 'w2', 'w3'],
      cascadeResumed: [],
      remaining: 0,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    const smallest = within(screen.getByRole('row', { name: /Signee list is empty/ }));
    await user.click(
      smallest.getByRole('button', { name: textMock('admin.workflows.failure_groups.resume') }),
    );
    const dialog = within(smallest.getByRole('dialog', { hidden: true }));
    expect(
      dialog.getByText(textMock('admin.workflows.failure_groups.resume.variant')),
    ).toBeInTheDocument();
    expect(dialog.getByText(emptySigneeList)).toBeInTheDocument();
    expect(
      dialog.getByRole('spinbutton', {
        name: textMock('admin.workflows.failure_groups.resume.scope'),
        hidden: true,
      }),
    ).toHaveValue(3);
    await user.click(
      dialog.getByRole('button', {
        name: textMock('admin.workflows.failure_groups.resume.confirm'),
        hidden: true,
      }),
    );

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(post).toHaveBeenCalledWith(
      `${basePath}/resume`,
      expect.objectContaining({
        stepOperationId: 'ExecuteServiceTask: 2',
        stepLabels: { stepName: 'SendToArchive' },
        httpStatusCode: 500,
        errorType: 'System.NullReferenceException',
        normalizedMessage: emptySigneeList,
        failedBefore: evaluatedAt,
        limit: 1000,
      }),
    );
  });

  it('warns before resuming a whole group whose failures have several messages', async () => {
    const user = userEvent.setup();
    respondWithGroups([mixedGroup]);
    vi.mocked(post).mockResolvedValue({
      resumedAt: '2026-11-30T10:00:05Z',
      resumed: ['w1', 'w2', 'w3', 'w4', 'w5'],
      cascadeResumed: [],
      remaining: 36,
    });
    renderFailureGroups();
    await screen.findByRole('cell', { name: 'SendToArchive' });

    const groupRow = within(screen.getByRole('row', { name: /SendToArchive/ }));
    await user.click(
      groupRow.getByRole('button', {
        name: textMock('admin.workflows.failure_groups.resume.whole_group'),
      }),
    );
    const dialog = within(groupRow.getByRole('dialog', { hidden: true }));

    expect(
      dialog.getByText(textMock('admin.workflows.failure_groups.resume.mixed', { count: 2 })),
    ).toBeInTheDocument();

    await user.click(
      dialog.getByRole('button', {
        name: textMock('admin.workflows.failure_groups.resume.confirm'),
        hidden: true,
      }),
    );
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1));
    expect(vi.mocked(post).mock.calls[0][1]).not.toHaveProperty('normalizedMessage');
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
