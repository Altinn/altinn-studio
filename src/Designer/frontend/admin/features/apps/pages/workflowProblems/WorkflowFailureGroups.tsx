import { Fragment, useId, useRef, useState } from 'react';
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
  StudioTextfield,
  StudioValidationMessage,
} from '@designer/components';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { useWorkflowFailureGroupsQuery } from 'admin/features/apps/hooks/queries/useWorkflowFailureGroupsQuery';
import { useResumeFailedWorkflowsMutation } from 'admin/features/apps/hooks/mutations/useResumeFailedWorkflowsMutation';
import type { TaskNameOf } from 'admin/features/apps/hooks/useTaskNames';
import { useTaskNames } from 'admin/features/apps/hooks/useTaskNames';
import type { WorkflowFailureGroup } from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import type { ResumeTarget } from 'admin/features/apps/utils/failureGroups';
import {
  DEFAULT_PER_MINUTE,
  PER_MINUTE_OPTIONS,
  TEST_BATCH_SIZE,
  failureGroupKey,
  failureGroupMessageText,
  failureGroupStepName,
  failureGroupTask,
  fitsReleaseWindow,
  hasSeveralMessages,
  resumeTargetCount,
  variantMessageLead,
  variantMessageTexts,
} from 'admin/features/apps/utils/failureGroups';
import { formatDateAndTime } from 'admin/features/apps/utils/formatDateAndTime';
import { extractInstanceGuid } from 'admin/features/apps/utils/workflowHealth';

import type { ResumeRun } from './ResumeRunResult';
import { ResumeRunResult } from './ResumeRunResult';
import { FailureErrorKind } from './FailureErrorKind';

import classes from './WorkflowFailureGroups.module.css';

/** How long the groups are read more often after a resume, past the release of its last workflow. */
const WATCH_AFTER_RESUME_MS = 120_000;

const UNLIMITED_PACE = 'unlimited';

/** The operator asked for all of the target, however many that is when the groups are read again. */
const ALL = 'all';

const COLUMN_COUNT = 6;

/** How many of a group's messages are listed before the operator asks for all of them. */
const LISTED_VARIANTS = 5;

/**
 * Counts the runs of the whole page, not of one mounted view. What is read of a run is cached under
 * its id, and the cache outlives the view when the operator leaves the tab and comes back.
 */
let runCount = 0;

export type WorkflowFailureGroupsProps = {
  org: string;
  environment: string;
  app: string;
};

/**
 * The app's failed workflows by cause, so that an operator who has fixed a bug in the app can
 * resume the workflows that bug failed, and only those: a few first as a test, then as many as
 * they ask for.
 *
 * Two bugs can fail the same step with the same error type. A group whose failures have more than
 * one message lists them under it, and each message can be resumed on its own.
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
  const [fullyListedGroups, setFullyListedGroups] = useState<string[]>([]);
  const { data } = useWorkflowFailureGroupsQuery(org, environment, app, watchUntil);
  const taskNameOf = useTaskNames(org, environment, app);
  const {
    mutate: resume,
    isPending,
    variables,
  } = useResumeFailedWorkflowsMutation(org, environment, app);

  const groups = data?.groups ?? [];
  if (!groups.length && !lastRun) {
    return null;
  }

  const handleResume = (target: ResumeTarget, limit?: number, perMinute?: number) => {
    if (!data) {
      return;
    }
    const stepName = failureGroupStepName(target.group, t, taskNameOf);
    resume(
      { target, failedBefore: data.evaluatedAt, limit, perMinute },
      {
        onSuccess: (result) => {
          const now = Date.now();
          const lastRelease = result.lastReleaseAt ? new Date(result.lastReleaseAt).getTime() : 0;
          runCount += 1;
          setLastRun({
            id: runCount,
            stepName,
            partial: limit !== undefined,
            result,
            releasesLater: lastRelease > now,
          });
          setWatchUntil(Math.max(lastRelease || 0, now) + WATCH_AFTER_RESUME_MS);
        },
      },
    );
  };

  const pendingKey = isPending && variables ? failureGroupKey(variables.target) : undefined;

  const toggleFullList = (key: string) =>
    setFullyListedGroups((listed) =>
      listed.includes(key) ? listed.filter((listedKey) => listedKey !== key) : [...listed, key],
    );

  const renderResumeDialog = (target: ResumeTarget, variantText?: string) => (
    <ResumeGroupDialog
      target={target}
      buttonVariant={target.variant ? 'tertiary' : 'secondary'}
      buttonText={
        !target.variant && hasSeveralMessages(target.group)
          ? t('admin.workflows.failure_groups.resume.whole_group')
          : t('admin.workflows.failure_groups.resume')
      }
      stepName={failureGroupStepName(target.group, t, taskNameOf)}
      variantText={variantText}
      evaluatedAt={data?.evaluatedAt}
      isPending={pendingKey === failureGroupKey(target)}
      disabled={isPending}
      onConfirm={(limit, perMinute) => handleResume(target, limit, perMinute)}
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
              const variants = hasSeveralMessages(group) ? group.messageVariants : [];
              const isFullyListed = fullyListedGroups.includes(key);
              const listed = isFullyListed ? variants : variants.slice(0, LISTED_VARIANTS);
              const variantTexts = variantMessageTexts(group);
              const lead = variantMessageLead(group);
              return (
                <Fragment key={key}>
                  <StudioTable.Row>
                    <StudioTable.Cell>
                      <FailedStep group={group} taskNameOf={taskNameOf} />
                    </StudioTable.Cell>
                    <StudioTable.Cell>
                      <FailureCause group={group} />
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
                  {listed.map((variant, index) => (
                    <StudioTable.Row
                      key={failureGroupKey({ group, variant })}
                      className={classes.variantRow}
                    >
                      <StudioTable.Cell />
                      <StudioTable.Cell className={classes.variantMessage}>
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
                  {variants.length > LISTED_VARIANTS && (
                    <StudioTable.Row className={classes.variantRow}>
                      <StudioTable.Cell />
                      <StudioTable.Cell colSpan={COLUMN_COUNT - 1}>
                        <StudioButton
                          data-size='sm'
                          variant='tertiary'
                          aria-expanded={isFullyListed}
                          onClick={() => toggleFullList(key)}
                        >
                          {isFullyListed
                            ? t('admin.workflows.failure_groups.variants.show_fewer')
                            : t('admin.workflows.failure_groups.variants.show_all', {
                                count: variants.length,
                              })}
                        </StudioButton>
                      </StudioTable.Cell>
                    </StudioTable.Row>
                  )}
                  {listed.length === variants.length &&
                    group.messageVariantCount > variants.length &&
                    variants.length > 0 && (
                      <StudioTable.Row className={classes.variantRow}>
                        <StudioTable.Cell />
                        <StudioTable.Cell colSpan={COLUMN_COUNT - 1}>
                          {t('admin.workflows.failure_groups.variants.truncated', {
                            shown: variants.length,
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

/**
 * The error the group shares, and under it the message when its failures have one. A group with
 * several messages says what they all start with; the rows under it list them, since each of them
 * may be a cause of its own. The error type and the messages are the app's own text, shown as they
 * came.
 */
const FailureCause = ({ group }: { group: WorkflowFailureGroup }): ReactElement => {
  const severalMessages = hasSeveralMessages(group);
  const messageText = severalMessages
    ? variantMessageLead(group).replace(/:\s*$/, '')
    : failureGroupMessageText(group);
  return (
    <div className={classes.cause}>
      <FailureErrorKind errorType={group.errorType} httpStatusCode={group.httpStatusCode} />
      {messageText && <span className={classes.message}>{messageText}</span>}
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
  buttonText: string;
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
  /** Without a limit, all of the target is resumed. */
  onConfirm: (limit?: number, perMinute?: number) => void;
};

/**
 * Says what will be resumed and asks how many of them, before anything is resumed. It proposes a
 * few, so resuming more of a target than a test is a choice the operator makes. More than a test
 * is released at a pace.
 */
const ResumeGroupDialog = ({
  target,
  buttonVariant,
  buttonText,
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
  const amountHintId = useId();
  const [chosenAmount, setChosenAmount] = useState<string>();
  const [pace, setPace] = useState<string>(String(DEFAULT_PER_MINUTE));

  const { group, variant } = target;
  const count = resumeTargetCount(target);
  const amountText =
    chosenAmount === ALL
      ? String(count)
      : (chosenAmount ?? String(Math.min(count, TEST_BATCH_SIZE)));
  const amount = /^\d+$/.test(amountText) ? Number(amountText) : undefined;
  const isValidAmount = amount !== undefined && amount >= 1 && amount <= count;
  const isPaced = isValidAmount && amount > TEST_BATCH_SIZE;
  const perMinute = isPaced && pace !== UNLIMITED_PACE ? Number(pace) : undefined;
  const takesTooLong = perMinute !== undefined && !fitsReleaseWindow(amount ?? 0, perMinute);
  const canConfirm = isValidAmount && !takesTooLong;

  // Cancel takes the focus, as in ConfirmActionDialog: confirming has to be a deliberate move.
  const handleOpen = () => {
    setChosenAmount(undefined);
    dialogRef.current?.showModal();
    cancelRef.current?.focus();
  };

  const handleConfirm = () => {
    if (!canConfirm) {
      return;
    }
    dialogRef.current?.close();
    onConfirm(amount < count ? amount : undefined, perMinute);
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
        {buttonText}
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
          <StudioParagraph data-size='sm'>
            {t('admin.workflows.failure_groups.resume.dependents')}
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
          {count > 1 && (
            <div className={classes.dialogAmount}>
              <div className={classes.dialogAmountRow}>
                <StudioTextfield
                  type='number'
                  min={1}
                  max={count}
                  step={1}
                  label={t('admin.workflows.failure_groups.resume.scope')}
                  value={amountText}
                  onChange={(event: ChangeEvent<HTMLInputElement>) =>
                    setChosenAmount(event.target.value)
                  }
                  aria-invalid={!isValidAmount || undefined}
                  aria-describedby={amountHintId}
                />
                <StudioButton
                  variant='secondary'
                  disabled={amount === count}
                  onClick={() => setChosenAmount(ALL)}
                >
                  {t('admin.workflows.failure_groups.resume.scope.all', { count })}
                </StudioButton>
              </div>
              {isValidAmount ? (
                <StudioParagraph id={amountHintId} data-size='sm' className={classes.dialogHint}>
                  {t('admin.workflows.failure_groups.resume.scope.description')}
                </StudioParagraph>
              ) : (
                <StudioValidationMessage id={amountHintId} data-size='sm'>
                  {t('admin.workflows.failure_groups.resume.scope.error', { count })}
                </StudioValidationMessage>
              )}
            </div>
          )}
          {isPaced && (
            <StudioSelect
              label={t('admin.workflows.failure_groups.resume.pace')}
              value={pace}
              onChange={(event: ChangeEvent<HTMLSelectElement>) => setPace(event.target.value)}
              error={takesTooLong && t('admin.workflows.failure_groups.resume.pace.too_slow')}
            >
              {PER_MINUTE_OPTIONS.map((option) => (
                <StudioSelect.Option key={option} value={String(option)}>
                  {t('admin.workflows.failure_groups.resume.pace.per_minute', { count: option })}
                </StudioSelect.Option>
              ))}
              <StudioSelect.Option value={UNLIMITED_PACE}>
                {t('admin.workflows.failure_groups.resume.pace.unlimited')}
              </StudioSelect.Option>
            </StudioSelect>
          )}
        </StudioDialog.Block>
        <StudioDialog.Block className={classes.dialogActions}>
          <StudioButton data-size='sm' disabled={!canConfirm} onClick={handleConfirm}>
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
