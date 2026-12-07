import { describe, expect, it, vi } from 'vitest';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type {
  ResumeFailedWorkflowsRequest,
  ResumeFailedWorkflowsResponse,
  WorkflowFailureGroup,
  WorkflowFailureMessageVariant,
} from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import type {
  PersistentItemStatus,
  WorkflowStatus,
} from 'admin/features/apps/types/workflows/WorkflowStatus';
import {
  MAX_RESUME_REQUEST_SIZE,
  TEST_BATCH_SIZE,
  failureErrorType,
  failureGroupKey,
  failureGroupMessageText,
  failureGroupStepName,
  failureGroupTask,
  hasSeveralMessages,
  resumeFailureGroup,
  resumeTargetCount,
  resumedWorkflowState,
  summarizeResumedWorkflows,
  variantMessageLead,
  variantMessageTexts,
} from './failureGroups';

const failedBefore = '2026-11-30T10:00:00Z';

const group = (extra: Partial<WorkflowFailureGroup> = {}): WorkflowFailureGroup => ({
  stepOperationId: 'ExecuteServiceTask: 2',
  stepLabels: { stepName: 'SendToArchive' },
  httpStatusCode: 500,
  errorType: 'System.NullReferenceException',
  count: 2400,
  firstFailedAt: '2026-11-29T08:00:00Z',
  lastFailedAt: '2026-11-30T09:00:00Z',
  sampleWorkflowId: 'aaaa1111-2222-4333-8444-555566667777',
  messageVariantCount: 1,
  messageVariants: [],
  ...extra,
});

const variant = (normalizedMessage: string, count = 3): WorkflowFailureMessageVariant => ({
  normalizedMessage,
  count,
  firstFailedAt: '2026-11-29T08:00:00Z',
  lastFailedAt: '2026-11-30T09:00:00Z',
  sampleWorkflowId: 'cccc1111-2222-4333-8444-555566667777',
});

const answer = (
  resumed: number,
  remaining: number,
  lastReleaseAt?: string,
): ResumeFailedWorkflowsResponse => ({
  resumedAt: '2026-11-30T10:00:05Z',
  resumed: Array.from({ length: resumed }, (_, index) => `workflow-${remaining}-${index}`),
  cascadeResumed: [],
  lastReleaseAt,
  remaining,
});

describe('failureGroupStepName', () => {
  it('names the step by the method it runs when the app libraries sent one', () => {
    expect(failureGroupStepName(group(), textMock)).toBe('SendToArchive');
  });

  it("names a pipeline step without a name by its position, as an instance's workflows do", () => {
    expect(failureGroupStepName(group({ stepLabels: {} }), textMock)).toBe(
      textMock('admin.workflows.step.position.stage', { number: 3 }),
    );
    expect(
      failureGroupStepName(
        group({ stepOperationId: 'EndTask: 0', stepLabels: { processNextElement: 'Form' } }),
        textMock,
        () => 'Utfylling',
      ),
    ).toBe(textMock('admin.workflows.step.position.task_end', { number: 1, task: 'Utfylling' }));
  });

  it('keeps the operation id of every other step', () => {
    expect(
      failureGroupStepName(
        group({ stepOperationId: 'OnTaskEndingHook', stepLabels: {} }),
        textMock,
      ),
    ).toBe('OnTaskEndingHook');
  });
});

describe('failureGroupTask', () => {
  it('is the process task the step ran for, when the labels say which', () => {
    expect(failureGroupTask(group({ stepLabels: { processNextElement: 'Form' } }))).toBe('Form');
    expect(failureGroupTask(group({ stepLabels: {} }))).toBeUndefined();
  });
});

describe('failureGroupKey', () => {
  it('tells apart groups that differ only in their labels, status or error type', () => {
    const keys = [
      group(),
      group({ stepLabels: { stepName: 'NotifyCaseworker' } }),
      group({ stepLabels: {} }),
      group({ httpStatusCode: null }),
      group({ errorType: null }),
    ].map((failureGroup) => failureGroupKey({ group: failureGroup }));

    expect(new Set(keys).size).toBe(keys.length);
  });

  it('does not depend on the order of the labels', () => {
    expect(failureGroupKey({ group: group({ stepLabels: { a: '1', b: '2' } }) })).toBe(
      failureGroupKey({ group: group({ stepLabels: { b: '2', a: '1' } }) }),
    );
  });

  it('tells a group, its variants and its variant without a message apart', () => {
    const keys = [
      { group: group() },
      { group: group(), variant: variant('Archive is down for *') },
      { group: group(), variant: variant('Signee list is empty') },
      { group: group(), variant: variant('') },
    ].map(failureGroupKey);

    expect(new Set(keys).size).toBe(keys.length);
  });
});

describe('resumeTargetCount', () => {
  it('counts the variant when the target is one, and otherwise the group', () => {
    expect(resumeTargetCount({ group: group() })).toBe(2400);
    expect(resumeTargetCount({ group: group(), variant: variant('Archive is down', 7) })).toBe(7);
  });
});

describe('variantMessageTexts', () => {
  const problem = (detail: string, extra = ''): string =>
    `AppCommand failed with client error UnprocessableEntity: {"title":"ServiceTaskFailedException","status":422,"detail":"${detail}"${extra}}`;

  it('lists each variant by the detail of its problem', () => {
    const mixed = group({
      messageVariantCount: 2,
      messageVariants: [
        variant(problem('Archive answered 503 for *')),
        variant(problem('Signee list is empty')),
      ],
    });

    expect(variantMessageTexts(mixed)).toEqual([
      'Archive answered 503 for *',
      'Signee list is empty',
    ]);
  });

  it('lists the whole messages when one of them has no detail', () => {
    const messages = [problem('Archive answered 503 for *'), 'Timed out after 30 seconds', ''];
    const mixed = group({
      messageVariantCount: 3,
      messageVariants: messages.map((m) => variant(m)),
    });

    expect(variantMessageTexts(mixed)).toEqual(messages);
  });

  it('lists the whole messages when two variants have the same detail', () => {
    const messages = [
      problem('Archive is down'),
      problem('Archive is down', ',"workflowFailureCode":"ARCHIVE"'),
    ];
    const mixed = group({
      messageVariantCount: 2,
      messageVariants: messages.map((m) => variant(m)),
    });

    expect(variantMessageTexts(mixed)).toEqual(messages);
  });
});

describe('variantMessageLead', () => {
  const problem = (detail: string): string =>
    `AppCommand failed with client error UnprocessableEntity: {"title":"ServiceTaskFailedException","status":422,"detail":"${detail}"}`;
  const withMessages = (messages: string[]): WorkflowFailureGroup =>
    group({
      messageVariantCount: messages.length,
      messageVariants: messages.map((m) => variant(m)),
    });

  it('is what the details all start with, up to their last shared colon', () => {
    const mixed = withMessages([
      problem(
        "Service task 'verify' failed: Cost centre lookup failed for *: registry answered 404.",
      ),
      problem("Service task 'verify' failed: Cost centre is closed."),
    ]);

    expect(variantMessageLead(mixed)).toBe("Service task 'verify' failed: ");
  });

  it('is empty when the details share no start that ends in a colon', () => {
    expect(
      variantMessageLead(withMessages([problem('Archive is down'), problem('Archive is full')])),
    ).toBe('');
  });

  it('is empty when a detail is nothing more than the shared start', () => {
    const mixed = withMessages([problem('Archive failed: '), problem('Archive failed: no room')]);

    expect(variantMessageLead(mixed)).toBe('');
  });

  it('is empty when the variants are listed with their whole messages', () => {
    const mixed = withMessages(['Step failed: timed out', 'Step failed: refused']);

    expect(variantMessageLead(mixed)).toBe('');
  });
});

describe('failureGroupMessageText', () => {
  it("is the detail of the app's problem", () => {
    const message =
      'AppCommand failed with client error UnprocessableEntity: {"title":"Not specified","status":422,"detail":"Could not read form data."}';

    expect(failureGroupMessageText(group({ messageVariants: [variant(message)] }))).toBe(
      'Could not read form data.',
    );
    expect(failureGroupMessageText(group({ sampleMessage: message }))).toBe(
      'Could not read form data.',
    );
  });

  it('is the message as it came when it is no problem with a detail', () => {
    expect(failureGroupMessageText(group({ sampleMessage: 'Timed out after 30 seconds' }))).toBe(
      'Timed out after 30 seconds',
    );
    expect(failureGroupMessageText(group())).toBeUndefined();
  });
});

describe('failureErrorType', () => {
  it('is the error type the failures have', () => {
    expect(failureErrorType(group().errorType)).toBe('System.NullReferenceException');
  });

  it('is nothing when the app libraries sent their placeholder for a failure without one', () => {
    expect(failureErrorType('Not specified')).toBeUndefined();
    expect(failureErrorType(null)).toBeUndefined();
  });
});

describe('hasSeveralMessages', () => {
  it('is true for a group whose failures have more than one message', () => {
    expect(hasSeveralMessages(group({ messageVariantCount: 1 }))).toBe(false);
    expect(hasSeveralMessages(group({ messageVariantCount: 2 }))).toBe(true);
  });
});

describe('resumeFailureGroup', () => {
  it('sends one request for a limit the engine takes at once, however many are left', async () => {
    const send = vi.fn().mockResolvedValue(answer(TEST_BATCH_SIZE, 2395));

    const result = await resumeFailureGroup(
      send,
      { group: group() },
      failedBefore,
      TEST_BATCH_SIZE,
    );

    expect(send).toHaveBeenCalledTimes(1);
    expect(send).toHaveBeenCalledWith({
      stepOperationId: 'ExecuteServiceTask: 2',
      stepLabels: { stepName: 'SendToArchive' },
      httpStatusCode: 500,
      errorType: 'System.NullReferenceException',
      failedBefore,
      limit: TEST_BATCH_SIZE,
    });
    expect(result.resumed).toHaveLength(TEST_BATCH_SIZE);
    expect(result.remaining).toBe(2395);
  });

  it('repeats the request until it has taken a limit larger than one request', async () => {
    const send = vi
      .fn<(request: ResumeFailedWorkflowsRequest) => Promise<ResumeFailedWorkflowsResponse>>()
      .mockResolvedValueOnce(answer(1000, 1400, '2026-11-30T10:08:20Z'))
      .mockResolvedValueOnce(answer(500, 900, '2026-11-30T10:12:30Z'));

    const result = await resumeFailureGroup(send, { group: group() }, failedBefore, 1500, 120);

    expect(send).toHaveBeenCalledTimes(2);
    const requests = send.mock.calls.map(([request]) => request);
    expect(requests.map((request) => request.limit)).toEqual([1000, 500]);
    expect(requests.map((request) => request.releaseAfter)).toEqual([
      undefined,
      '2026-11-30T10:08:20Z',
    ]);
    expect(result.resumed).toHaveLength(1500);
    expect(result.remaining).toBe(900);
  });

  it('repeats the request until nothing is left when no limit is given, each continuing the pace of the one before', async () => {
    const send = vi
      .fn<(request: ResumeFailedWorkflowsRequest) => Promise<ResumeFailedWorkflowsResponse>>()
      .mockResolvedValueOnce(answer(1000, 1400, '2026-11-30T10:08:20Z'))
      .mockResolvedValueOnce(answer(1000, 400, '2026-11-30T10:16:40Z'))
      .mockResolvedValueOnce(answer(400, 0, '2026-11-30T10:20:00Z'));

    const result = await resumeFailureGroup(send, { group: group() }, failedBefore, undefined, 120);

    expect(send).toHaveBeenCalledTimes(3);
    const requests = send.mock.calls.map(([request]) => request);
    expect(requests.map((request) => request.limit)).toEqual(
      Array.from({ length: 3 }, () => MAX_RESUME_REQUEST_SIZE),
    );
    expect(requests.map((request) => request.failedBefore)).toEqual(
      Array.from({ length: 3 }, () => failedBefore),
    );
    expect(requests.map((request) => request.perMinute)).toEqual([120, 120, 120]);
    expect(requests.map((request) => request.releaseAfter)).toEqual([
      undefined,
      '2026-11-30T10:08:20Z',
      '2026-11-30T10:16:40Z',
    ]);
    expect(result.resumed).toHaveLength(2400);
    expect(result.remaining).toBe(0);
    expect(result.lastReleaseAt).toBe('2026-11-30T10:20:00Z');
  });

  it('releases everything at once when no pace is given', async () => {
    const send = vi.fn().mockResolvedValue(answer(3, 0, '2026-11-30T10:00:05Z'));

    await resumeFailureGroup(send, { group: group() }, failedBefore);

    const request = send.mock.calls[0][0] as ResumeFailedWorkflowsRequest;
    expect(request.perMinute).toBeUndefined();
    expect(request.releaseAfter).toBeUndefined();
  });

  it('stops when a request resumes nothing, although workflows are left', async () => {
    const send = vi.fn().mockResolvedValueOnce(answer(10, 2)).mockResolvedValueOnce(answer(0, 2));

    const result = await resumeFailureGroup(send, { group: group() }, failedBefore, undefined, 120);

    expect(send).toHaveBeenCalledTimes(2);
    expect(result.resumed).toHaveLength(10);
    expect(result.remaining).toBe(2);
  });

  it('selects the failures that recorded no status, type or labels as such', async () => {
    const send = vi.fn().mockResolvedValue(answer(1, 0));

    await resumeFailureGroup(
      send,
      { group: group({ stepLabels: {}, httpStatusCode: undefined, errorType: undefined }) },
      failedBefore,
      1,
    );

    expect(send).toHaveBeenCalledWith(
      expect.objectContaining({ stepLabels: {}, httpStatusCode: null, errorType: null }),
    );
    expect(send.mock.calls[0][0]).not.toHaveProperty('normalizedMessage');
  });

  it('narrows every request to the variant when the target is one', async () => {
    const send = vi
      .fn()
      .mockResolvedValueOnce(answer(MAX_RESUME_REQUEST_SIZE, 200))
      .mockResolvedValueOnce(answer(200, 0));

    await resumeFailureGroup(
      send,
      { group: group(), variant: variant('Archive is down for *', 1200) },
      failedBefore,
    );

    expect(send).toHaveBeenCalledTimes(2);
    for (const [request] of send.mock.calls) {
      expect(request).toMatchObject({
        stepOperationId: 'ExecuteServiceTask: 2',
        normalizedMessage: 'Archive is down for *',
      });
    }
  });

  it('selects the failures without a message when the variant has none', async () => {
    const send = vi.fn().mockResolvedValue(answer(1, 0));

    await resumeFailureGroup(send, { group: group(), variant: variant('') }, failedBefore, 1);

    expect(send).toHaveBeenCalledWith(expect.objectContaining({ normalizedMessage: '' }));
  });
});

describe('resumedWorkflowState', () => {
  const workflow = (overallStatus: PersistentItemStatus) => ({ overallStatus }) as WorkflowStatus;

  it('says a workflow that ended without completing failed again', () => {
    expect(resumedWorkflowState(workflow('Failed'))).toBe('failed');
    expect(resumedWorkflowState(workflow('Canceled'))).toBe('failed');
    expect(resumedWorkflowState(workflow('Completed'))).toBe('completed');
  });

  it('says a workflow the engine still moves, or one not read yet, is active', () => {
    expect(resumedWorkflowState(workflow('Requeued'))).toBe('active');
    expect(resumedWorkflowState(undefined)).toBe('active');
    expect(resumedWorkflowState(null)).toBe('active');
  });
});

describe('summarizeResumedWorkflows', () => {
  const workflow = (overallStatus: PersistentItemStatus) => ({ overallStatus }) as WorkflowStatus;

  it('counts how the workflows ended, and an unread one as still under way', () => {
    expect(
      summarizeResumedWorkflows([
        workflow('Completed'),
        workflow('Completed'),
        workflow('Failed'),
        workflow('DependencyFailed'),
        workflow('Enqueued'),
        workflow('Requeued'),
        undefined,
        null,
      ]),
    ).toEqual({ completed: 2, failed: 2, active: 4 });
  });
});
