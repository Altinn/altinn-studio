import { Fragment, useRef, useState } from 'react';
import type { ChangeEvent, ReactElement } from 'react';
import {
  StudioAlert,
  StudioButton,
  StudioDialog,
  StudioHeading,
  StudioParagraph,
  StudioSelect,
  StudioSpinner,
  StudioTable,
} from '@designer/components';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useWorkflowFailureGroupsQuery } from 'admin/features/apps/hooks/queries/useWorkflowFailureGroupsQuery';
import { useResumedWorkflowsOutcomeQuery } from 'admin/features/apps/hooks/queries/useResumedWorkflowsOutcomeQuery';
import { useResumeFailedWorkflowsMutation } from 'admin/features/apps/hooks/mutations/useResumeFailedWorkflowsMutation';
import type { TaskNameOf } from 'admin/features/apps/hooks/useTaskNames';
import { useTaskNames } from 'admin/features/apps/hooks/useTaskNames';
import type { WorkflowFailureGroup } from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import type {
  ResumeGroupResult,
  ResumeScope,
  ResumeTarget,
} from 'admin/features/apps/utils/failureGroups';
import {
  DEFAULT_PER_MINUTE,
  PER_MINUTE_OPTIONS,
  TEST_BATCH_SIZE,
  failureGroupErrorType,
  failureGroupKey,
  failureGroupMessageText,
  failureGroupStepName,
  failureGroupTask,
  hasSeveralMessages,
  resumeTargetCount,
  variantMessageLead,
  variantMessageTexts,
} from 'admin/features/apps/utils/failureGroups';
import { formatDateAndTime } from 'admin/features/apps/utils/formatDateAndTime';
import { extractInstanceGuid } from 'admin/features/apps/utils/workflowHealth';

import classes from './WorkflowFailureGroups.module.css';

/** How long the groups are read more often after a resume, past the release of its last workflow. */
const WATCH_AFTER_RESUME_MS = 120_000;

const UNLIMITED_PACE = 'unlimited';

const COLUMN_COUNT = 6;

export type WorkflowFailureGroupsProps = {
  org: string;
  environment: string;
  app: string;
};

type ResumeRun = {
  stepName: string;
  scope: ResumeScope;
  result: ResumeGroupResult;
  /** The engine was still to release the last workflow when it answered. */
  releasesLater: boolean;
};

/**
 * The app's failed workflows by cause, so that an operator who has fixed a bug in the app can
 * resume the workflows that bug failed, and only those: a few first as a test, then the rest.
 *
 * Two bugs can fail the same step with the same error type. A group whose failures have more than
 * one message can be opened, and each message resumed on its own.
 *
 * Shows nothing when no workflow has failed, and nothing when the read fails. The engine and the
 * gateway roll out per cluster, so an environment can lack the read, and the list of instances
 * below this view already says when the engine cannot be reached.
 */
export const WorkflowFailureGroups = ({
  org,
  environment,
  app,
}: WorkflowFailureGroupsProps): ReactElement | null => {
  const { t } = useTranslation();
  const [watchUntil, setWatchUntil] = useState<number>();
  const [lastRun, setLastRun] = useState<ResumeRun>();
  const [openGroups, setOpenGroups] = useState<string[]>([]);
  const { data } = useWorkflowFailureGroupsQuery(org, environment, app, watchUntil);
  const taskNameOf = useTaskNames(org, environment, app);
  const {
    mutate: resume,
    isPending,
    isError,
    variables,
  } = useResumeFailedWorkflowsMutation(org, environment, app);

  const groups = data?.groups ?? [];
  if (!groups.length && !lastRun && !isError) {
    return null;
  }

  const handleResume = (target: ResumeTarget, scope: ResumeScope, perMinute?: number) => {
    if (!data) {
      return;
    }
    const stepName = failureGroupStepName(target.group, t, taskNameOf);
    resume(
      { target, failedBefore: data.evaluatedAt, scope, perMinute },
      {
        onSuccess: (result) => {
          const now = Date.now();
          const lastRelease = result.lastReleaseAt ? new Date(result.lastReleaseAt).getTime() : 0;
          setLastRun({ stepName, scope, result, releasesLater: lastRelease > now });
          setWatchUntil(Math.max(lastRelease || 0, now) + WATCH_AFTER_RESUME_MS);
        },
      },
    );
  };

  const pendingKey = isPending && variables ? failureGroupKey(variables.target) : undefined;

  const toggleGroup = (key: string) =>
    setOpenGroups((open) =>
      open.includes(key) ? open.filter((openKey) => openKey !== key) : [...open, key],
    );

  const renderResumeDialog = (target: ResumeTarget, variantText?: string) => (
    <ResumeGroupDialog
      target={target}
      buttonVariant={target.variant ? 'tertiary' : 'secondary'}
      stepName={failureGroupStepName(target.group, t, taskNameOf)}
      variantText={variantText}
      evaluatedAt={data?.evaluatedAt}
      isPending={pendingKey === failureGroupKey(target)}
      disabled={isPending}
      onConfirm={(scope, perMinute) => handleResume(target, scope, perMinute)}
    />
  );

  return (
    <section className={classes.container}>
      <StudioHeading level={3} data-size='xs'>
        {t('admin.workflows.failure_groups.title')}
      </StudioHeading>
      <StudioParagraph data-size='sm'>
        {t('admin.workflows.failure_groups.description')}
      </StudioParagraph>
      {isError && (
        <StudioAlert data-color='danger' data-size='sm'>
          {t('admin.workflows.failure_groups.resume.error')}
        </StudioAlert>
      )}
      {lastRun && <ResumeRunResult org={org} environment={environment} app={app} run={lastRun} />}
      {groups.length > 0 && (
        <StudioTable>
          <StudioTable.Head>
            <StudioTable.Row>
              <StudioTable.Cell>{t('admin.workflows.failure_groups.column.step')}</StudioTable.Cell>
              <StudioTable.Cell>
                {t('admin.workflows.failure_groups.column.error')}
              </StudioTable.Cell>
              <StudioTable.Cell>
                {t('admin.workflows.failure_groups.column.count')}
              </StudioTable.Cell>
              <StudioTable.Cell>
                {t('admin.workflows.failure_groups.column.last_failed')}
              </StudioTable.Cell>
              <StudioTable.Cell>
                {t('admin.workflows.failure_groups.column.example')}
              </StudioTable.Cell>
              <StudioTable.Cell />
            </StudioTable.Row>
          </StudioTable.Head>
          <StudioTable.Body>
            {groups.map((group) => {
              const key = failureGroupKey({ group });
              const isOpen = hasSeveralMessages(group) && openGroups.includes(key);
              const variantTexts = variantMessageTexts(group);
              const lead = variantMessageLead(group);
              return (
                <Fragment key={key}>
                  <StudioTable.Row>
                    <StudioTable.Cell>
                      <FailedStep group={group} taskNameOf={taskNameOf} />
                    </StudioTable.Cell>
                    <StudioTable.Cell>
                      <FailureCause
                        group={group}
                        isOpen={isOpen}
                        onToggle={() => toggleGroup(key)}
                      />
                    </StudioTable.Cell>
                    <StudioTable.Cell>{group.count}</StudioTable.Cell>
                    <StudioTable.Cell className={classes.oneLine}>
                      {formatDateAndTime(group.lastFailedAt)}
                    </StudioTable.Cell>
                    <StudioTable.Cell className={classes.oneLine}>
                      <ExampleInstanceLink collectionKey={group.sampleCollectionKey} />
                    </StudioTable.Cell>
                    <StudioTable.Cell className={classes.oneLine}>
                      {renderResumeDialog({ group })}
                    </StudioTable.Cell>
                  </StudioTable.Row>
                  {isOpen &&
                    group.messageVariants.map((variant, index) => (
                      <StudioTable.Row
                        key={failureGroupKey({ group, variant })}
                        className={classes.variantRow}
                      >
                        <StudioTable.Cell />
                        <StudioTable.Cell>
                          <VariantMessage text={variantTexts[index].slice(lead.length)} />
                        </StudioTable.Cell>
                        <StudioTable.Cell>{variant.count}</StudioTable.Cell>
                        <StudioTable.Cell className={classes.oneLine}>
                          {formatDateAndTime(variant.lastFailedAt)}
                        </StudioTable.Cell>
                        <StudioTable.Cell className={classes.oneLine}>
                          <ExampleInstanceLink collectionKey={variant.sampleCollectionKey} />
                        </StudioTable.Cell>
                        <StudioTable.Cell className={classes.oneLine}>
                          {renderResumeDialog({ group, variant }, variantTexts[index])}
                        </StudioTable.Cell>
                      </StudioTable.Row>
                    ))}
                  {isOpen && group.messageVariantCount > group.messageVariants.length && (
                    <StudioTable.Row className={classes.variantRow}>
                      <StudioTable.Cell />
                      <StudioTable.Cell colSpan={COLUMN_COUNT - 1}>
                        {t('admin.workflows.failure_groups.variants.truncated', {
                          shown: group.messageVariants.length,
                          total: group.messageVariantCount,
                        })}
                      </StudioTable.Cell>
                    </StudioTable.Row>
                  )}
                </Fragment>
              );
            })}
          </StudioTable.Body>
        </StudioTable>
      )}
    </section>
  );
};

type FailedStepProps = { group: WorkflowFailureGroup; taskNameOf: TaskNameOf };

/**
 * The step that failed, and under it the process task it ran for, unless the step's name already
 * says which.
 */
const FailedStep = ({ group, taskNameOf }: FailedStepProps): ReactElement => {
  const { t } = useTranslation();
  const stepName = failureGroupStepName(group, t, taskNameOf);
  const taskId = failureGroupTask(group);
  const taskName = taskId === undefined ? undefined : taskNameOf(taskId);
  return (
    <div className={classes.cause}>
      <span>{stepName}</span>
      {taskName !== undefined && !stepName.includes(taskName) && (
        <span className={classes.task}>
          {t('admin.workflows.failure_groups.task', { task: taskName })}
        </span>
      )}
    </div>
  );
};

type FailureCauseProps = {
  group: WorkflowFailureGroup;
  /** The group's message variants are listed below it. */
  isOpen: boolean;
  onToggle: () => void;
};

/**
 * The error the group shares, and under it the message when its failures have one. A group with
 * several messages says what they all start with, and offers to list them, since each of them may
 * be a cause of its own. The error type and the messages are the app's own text, shown as they came.
 */
const FailureCause = ({ group, isOpen, onToggle }: FailureCauseProps): ReactElement => {
  const { t } = useTranslation();
  const severalMessages = hasSeveralMessages(group);
  const errorType = failureGroupErrorType(group);
  const httpStatus =
    group.httpStatusCode == null
      ? undefined
      : t('admin.workflows.error.http_status', { status: group.httpStatusCode });
  const messageText = severalMessages
    ? variantMessageLead(group).replace(/:\s*$/, '')
    : failureGroupMessageText(group);
  return (
    <div className={classes.cause}>
      <span className={classes.errorKind}>
        {errorType && <code className={classes.engineText}>{errorType}</code>}
        {errorType && httpStatus && ' · '}
        {httpStatus}
        {!errorType && !httpStatus && t('admin.workflows.failure_groups.no_error_type')}
      </span>
      {messageText && <span className={classes.message}>{messageText}</span>}
      {severalMessages && (
        <StudioButton
          data-size='sm'
          variant='tertiary'
          aria-expanded={isOpen}
          className={classes.variantToggle}
          onClick={onToggle}
        >
          {isOpen
            ? t('admin.workflows.failure_groups.variants.hide')
            : t('admin.workflows.failure_groups.variants.show', {
                count: group.messageVariantCount,
              })}
        </StudioButton>
      )}
    </div>
  );
};

/** A variant's message, with an asterisk where its failures differ. */
const VariantMessage = ({ text }: { text: string }): ReactElement => {
  const { t } = useTranslation();
  if (!text) {
    return <span>{t('admin.workflows.failure_groups.variants.no_message')}</span>;
  }
  return <span className={classes.message}>{text}</span>;
};

/** The newest failure's instance, when the engine's collection key is an instance id. */
const ExampleInstanceLink = ({
  collectionKey,
}: {
  collectionKey: string | null | undefined;
}): ReactElement => {
  const { t } = useTranslation();
  const instanceGuid = extractInstanceGuid(collectionKey ?? undefined);
  if (instanceGuid === undefined) {
    return <span>-</span>;
  }
  return (
    <Link to={`instances/${instanceGuid}`}>{t('admin.workflows.failure_groups.example_link')}</Link>
  );
};

type ResumeGroupDialogProps = {
  target: ResumeTarget;
  /** How much the button that opens the dialog stands out in the table. */
  buttonVariant: 'secondary' | 'tertiary';
  /** What the failed step is called in the table. */
  stepName: string;
  /** What the target's message variant is listed as, when the target is one. */
  variantText?: string;
  /** When the groups were counted. Only workflows that failed before it are resumed. */
  evaluatedAt: string | undefined;
  /** This target is being resumed. */
  isPending: boolean;
  /** Another one is being resumed, so this one cannot be started. */
  disabled: boolean;
  onConfirm: (scope: ResumeScope, perMinute?: number) => void;
};

/**
 * Says what will be resumed and asks how much of it, before anything is resumed. A target larger
 * than a test starts on the test, so resuming all of it at once is a choice the operator makes.
 */
const ResumeGroupDialog = ({
  target,
  buttonVariant,
  stepName,
  variantText,
  evaluatedAt,
  isPending,
  disabled,
  onConfirm,
}: ResumeGroupDialogProps): ReactElement => {
  const { t } = useTranslation();
  const dialogRef = useRef<HTMLDialogElement | null>(null);
  const cancelRef = useRef<HTMLButtonElement | null>(null);
  const [chosenScope, setChosenScope] = useState<ResumeScope>('test');
  const [pace, setPace] = useState<string>(String(DEFAULT_PER_MINUTE));

  const { group, variant } = target;
  const count = resumeTargetCount(target);
  const canTest = count > TEST_BATCH_SIZE;
  const scope: ResumeScope = canTest ? chosenScope : 'all';

  // Cancel takes the focus, as in ConfirmActionDialog: confirming has to be a deliberate move.
  const handleOpen = () => {
    dialogRef.current?.showModal();
    cancelRef.current?.focus();
  };

  const handleConfirm = () => {
    dialogRef.current?.close();
    onConfirm(scope, scope === 'all' && pace !== UNLIMITED_PACE ? Number(pace) : undefined);
  };

  return (
    <>
      <StudioButton
        data-size='sm'
        variant={buttonVariant}
        disabled={isPending || disabled}
        onClick={handleOpen}
      >
        {isPending && <StudioSpinner aria-label={t('general.loading')} />}
        {t('admin.workflows.failure_groups.resume')}
      </StudioButton>
      <StudioDialog ref={dialogRef} className={classes.dialog}>
        <StudioDialog.Block>
          <StudioHeading level={2} data-size='xs'>
            {t('admin.workflows.failure_groups.resume.heading')}
          </StudioHeading>
        </StudioDialog.Block>
        <StudioDialog.Block className={classes.dialogFields}>
          <StudioParagraph data-size='sm'>
            {t('admin.workflows.failure_groups.resume.description', {
              step: stepName,
              time: formatDateAndTime(evaluatedAt),
            })}
          </StudioParagraph>
          {variant && (
            <>
              <StudioParagraph data-size='sm'>
                {t('admin.workflows.failure_groups.resume.variant')}
              </StudioParagraph>
              <VariantMessage text={variantText ?? variant.normalizedMessage} />
            </>
          )}
          {!variant && hasSeveralMessages(group) && (
            <StudioAlert data-color='warning' data-size='sm'>
              {t('admin.workflows.failure_groups.resume.mixed', {
                count: group.messageVariantCount,
              })}
            </StudioAlert>
          )}
          {canTest && (
            <StudioSelect
              label={t('admin.workflows.failure_groups.resume.scope')}
              value={chosenScope}
              onChange={(event: ChangeEvent<HTMLSelectElement>) =>
                setChosenScope(event.target.value as ResumeScope)
              }
            >
              <StudioSelect.Option value='test'>
                {t('admin.workflows.failure_groups.resume.scope.test', { count: TEST_BATCH_SIZE })}
              </StudioSelect.Option>
              <StudioSelect.Option value='all'>
                {t('admin.workflows.failure_groups.resume.scope.all', { count })}
              </StudioSelect.Option>
            </StudioSelect>
          )}
          {scope === 'all' && (
            <StudioSelect
              label={t('admin.workflows.failure_groups.resume.pace')}
              value={pace}
              onChange={(event: ChangeEvent<HTMLSelectElement>) => setPace(event.target.value)}
            >
              {PER_MINUTE_OPTIONS.map((perMinute) => (
                <StudioSelect.Option key={perMinute} value={String(perMinute)}>
                  {t('admin.workflows.failure_groups.resume.pace.per_minute', { count: perMinute })}
                </StudioSelect.Option>
              ))}
              <StudioSelect.Option value={UNLIMITED_PACE}>
                {t('admin.workflows.failure_groups.resume.pace.unlimited')}
              </StudioSelect.Option>
            </StudioSelect>
          )}
        </StudioDialog.Block>
        <StudioDialog.Block className={classes.dialogActions}>
          <StudioButton data-size='sm' onClick={handleConfirm}>
            {t('admin.workflows.failure_groups.resume.confirm')}
          </StudioButton>
          <StudioButton
            ref={cancelRef}
            data-size='sm'
            variant='tertiary'
            onClick={() => dialogRef.current?.close()}
          >
            {t('general.cancel')}
          </StudioButton>
        </StudioDialog.Block>
      </StudioDialog>
    </>
  );
};

type ResumeRunResultProps = WorkflowFailureGroupsProps & { run: ResumeRun };

/** What the last resume did. A test also says how its workflows have ended so far. */
const ResumeRunResult = ({ org, environment, app, run }: ResumeRunResultProps): ReactElement => {
  const { t } = useTranslation();
  const { stepName, scope, result, releasesLater } = run;
  const count = result.resumed.length;

  if (count === 0) {
    return (
      <StudioAlert data-color='info' data-size='sm'>
        {t('admin.workflows.failure_groups.result.none', { step: stepName })}
      </StudioAlert>
    );
  }
  if (scope === 'test') {
    return (
      <TestRunResult
        org={org}
        environment={environment}
        app={app}
        stepName={stepName}
        workflowIds={result.resumed}
      />
    );
  }

  return (
    <StudioAlert data-color={result.remaining > 0 ? 'warning' : 'success'} data-size='sm'>
      {[
        t('admin.workflows.failure_groups.result.all', { count, step: stepName }),
        releasesLater
          ? t('admin.workflows.failure_groups.result.last_release', {
              time: formatDateAndTime(result.lastReleaseAt),
            })
          : undefined,
        result.remaining > 0
          ? t('admin.workflows.failure_groups.result.remaining', { count: result.remaining })
          : undefined,
      ]
        .filter(Boolean)
        .join(' ')}
    </StudioAlert>
  );
};

type TestRunResultProps = WorkflowFailureGroupsProps & {
  stepName: string;
  workflowIds: string[];
};

const TestRunResult = ({
  org,
  environment,
  app,
  stepName,
  workflowIds,
}: TestRunResultProps): ReactElement => {
  const { t } = useTranslation();
  const outcome = useResumedWorkflowsOutcomeQuery(org, environment, app, workflowIds);
  const settled = outcome.active === 0;

  let color = 'info';
  let verdict: string | undefined;
  if (outcome.failed > 0) {
    color = 'danger';
    verdict = t('admin.workflows.failure_groups.result.test.failed');
  } else if (settled) {
    color = 'success';
    verdict = t('admin.workflows.failure_groups.result.test.succeeded');
  }

  return (
    <StudioAlert data-color={color} data-size='sm'>
      {[
        t('admin.workflows.failure_groups.result.test', {
          count: workflowIds.length,
          step: stepName,
        }),
        t('admin.workflows.failure_groups.result.test.outcome', outcome),
        verdict,
      ]
        .filter(Boolean)
        .join(' ')}
    </StudioAlert>
  );
};
