import { useRef, useState } from 'react';
import type { ChangeEvent, ReactElement } from 'react';
import {
  StudioAlert,
  StudioButton,
  StudioDetails,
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
import type { WorkflowFailureGroup } from 'admin/features/apps/types/workflows/WorkflowFailureGroup';
import { formatEngineErrorMessage } from 'admin/features/apps/utils/engineErrorMessage';
import type { ResumeGroupResult, ResumeScope } from 'admin/features/apps/utils/failureGroups';
import {
  DEFAULT_PER_MINUTE,
  PER_MINUTE_OPTIONS,
  TEST_BATCH_SIZE,
  failureGroupKey,
  failureGroupStepName,
} from 'admin/features/apps/utils/failureGroups';
import { formatDateAndTime } from 'admin/features/apps/utils/formatDateAndTime';
import { extractInstanceGuid } from 'admin/features/apps/utils/workflowHealth';

import classes from './WorkflowFailureGroups.module.css';

/** How long the groups are read more often after a resume, past the release of its last workflow. */
const WATCH_AFTER_RESUME_MS = 120_000;

const UNLIMITED_PACE = 'unlimited';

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
  const { data } = useWorkflowFailureGroupsQuery(org, environment, app, watchUntil);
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

  const handleResume = (group: WorkflowFailureGroup, scope: ResumeScope, perMinute?: number) => {
    if (!data) {
      return;
    }
    const stepName = failureGroupStepName(group);
    resume(
      { group, failedBefore: data.evaluatedAt, scope, perMinute },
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

  const pendingKey = isPending && variables ? failureGroupKey(variables.group) : undefined;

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
              const key = failureGroupKey(group);
              return (
                <StudioTable.Row key={key}>
                  <StudioTable.Cell>{failureGroupStepName(group)}</StudioTable.Cell>
                  <StudioTable.Cell>
                    <FailureCause group={group} />
                  </StudioTable.Cell>
                  <StudioTable.Cell>{group.count}</StudioTable.Cell>
                  <StudioTable.Cell>{formatDateAndTime(group.lastFailedAt)}</StudioTable.Cell>
                  <StudioTable.Cell>
                    <ExampleInstanceLink collectionKey={group.sampleCollectionKey} />
                  </StudioTable.Cell>
                  <StudioTable.Cell>
                    <ResumeGroupDialog
                      group={group}
                      evaluatedAt={data?.evaluatedAt}
                      isPending={pendingKey === key}
                      disabled={isPending}
                      onConfirm={(scope, perMinute) => handleResume(group, scope, perMinute)}
                    />
                  </StudioTable.Cell>
                </StudioTable.Row>
              );
            })}
          </StudioTable.Body>
        </StudioTable>
      )}
    </section>
  );
};

/**
 * The error the group shares, and the message of its newest failure. The error type and the message
 * are the app's own text, so they are shown as they came and set apart as technical output.
 */
const FailureCause = ({ group }: { group: WorkflowFailureGroup }): ReactElement => {
  const { t } = useTranslation();
  return (
    <div className={classes.cause}>
      <span>
        {group.errorType ? (
          <code className={classes.engineText}>{group.errorType}</code>
        ) : (
          t('admin.workflows.failure_groups.no_error_type')
        )}
        {group.httpStatusCode != null &&
          ` · ${t('admin.workflows.error.http_status', { status: group.httpStatusCode })}`}
      </span>
      {group.sampleMessage && (
        <StudioDetails data-size='sm'>
          <StudioDetails.Summary>
            {t('admin.workflows.failure_groups.show_message')}
          </StudioDetails.Summary>
          <StudioDetails.Content>
            <code className={`${classes.engineText} ${classes.message}`}>
              {formatEngineErrorMessage(group.sampleMessage)}
            </code>
          </StudioDetails.Content>
        </StudioDetails>
      )}
    </div>
  );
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
  group: WorkflowFailureGroup;
  /** When the groups were counted. Only workflows that failed before it are resumed. */
  evaluatedAt: string | undefined;
  /** This group is being resumed. */
  isPending: boolean;
  /** Another group is being resumed, so this one cannot be started. */
  disabled: boolean;
  onConfirm: (scope: ResumeScope, perMinute?: number) => void;
};

/**
 * Asks how much of the group to resume before anything is resumed. A group larger than a test
 * starts on the test, so resuming all of it at once is a choice the operator makes.
 */
const ResumeGroupDialog = ({
  group,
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

  const canTest = group.count > TEST_BATCH_SIZE;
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
        variant='secondary'
        disabled={isPending || disabled}
        onClick={handleOpen}
      >
        {isPending && <StudioSpinner aria-label={t('general.loading')} />}
        {t('admin.workflows.failure_groups.resume')}
      </StudioButton>
      <StudioDialog ref={dialogRef}>
        <StudioDialog.Block>
          <StudioHeading level={2} data-size='xs'>
            {t('admin.workflows.failure_groups.resume.heading')}
          </StudioHeading>
        </StudioDialog.Block>
        <StudioDialog.Block className={classes.dialogFields}>
          <StudioParagraph data-size='sm'>
            {t('admin.workflows.failure_groups.resume.description', {
              step: failureGroupStepName(group),
              time: formatDateAndTime(evaluatedAt),
            })}
          </StudioParagraph>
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
                {t('admin.workflows.failure_groups.resume.scope.all', { count: group.count })}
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
