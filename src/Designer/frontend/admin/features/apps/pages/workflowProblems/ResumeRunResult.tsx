import type { ReactElement } from 'react';
import { StudioAlert, StudioSpinner, StudioTable } from '@designer/components';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { WorkflowStatusTag } from 'admin/features/apps/components/WorkflowStatusTag/WorkflowStatusTag';
import { useResumedWorkflowsQuery } from 'admin/features/apps/hooks/queries/useResumedWorkflowsQuery';
import type {
  ResumeGroupResult,
  ResumedWorkflowRead,
  ResumedWorkflowsOutcome,
} from 'admin/features/apps/utils/failureGroups';
import {
  MAX_FOLLOWED_WORKFLOWS,
  resumedWorkflowState,
} from 'admin/features/apps/utils/failureGroups';
import { formatDateAndTime } from 'admin/features/apps/utils/formatDateAndTime';
import { extractInstanceGuid } from 'admin/features/apps/utils/workflowHealth';

import classes from './WorkflowFailureGroups.module.css';

export type ResumeRun = {
  /** Tells this run from the ones before it. */
  id: number;
  stepName: string;
  /** The operator asked for fewer workflows than the target held. */
  partial: boolean;
  result: ResumeGroupResult;
  /** The engine was still to release the last workflow when it answered. */
  releasesLater: boolean;
};

export type ResumeRunResultProps = {
  org: string;
  environment: string;
  app: string;
  run: ResumeRun;
};

/**
 * What the last resume did. A resume of a limited number of workflows is followed: how many have
 * ended and how, and each workflow with where it stands. A larger one only says how many it put
 * back in the queue.
 *
 * A run that ended on a failed request says so, after what the requests before it did.
 */
export const ResumeRunResult = ({
  org,
  environment,
  app,
  run,
}: ResumeRunResultProps): ReactElement => {
  const { t } = useTranslation();
  const { stepName, result } = run;
  const count = result.resumed.length;

  if (count === 0) {
    return result.stopped ? (
      <StudioAlert data-color='danger' data-size='sm'>
        {stoppedSentences(run, t).join(' ')}
      </StudioAlert>
    ) : (
      <StudioAlert data-color='info' data-size='sm'>
        {t('admin.workflows.failure_groups.result.none', { step: stepName })}
      </StudioAlert>
    );
  }
  if (count + result.dependents.length > MAX_FOLLOWED_WORKFLOWS) {
    return (
      <StudioAlert data-color={unfollowedRunColor(run)} data-size='sm'>
        {[
          ...queuedSentences(run, t),
          ...stoppedSentences(run, t),
          remainingSentence(run, t),
          t('admin.workflows.failure_groups.result.not_followed', { max: MAX_FOLLOWED_WORKFLOWS }),
        ]
          .filter(Boolean)
          .join(' ')}
      </StudioAlert>
    );
  }
  return <FollowedRunResult org={org} environment={environment} app={app} run={run} />;
};

type Translate = ReturnType<typeof useTranslation>['t'];

/** How many workflows the resume put back in the queue, and when the last starts. */
function queuedSentences({ stepName, result, releasesLater }: ResumeRun, t: Translate): string[] {
  return [
    t('admin.workflows.failure_groups.result.queued', {
      count: result.resumed.length,
      step: stepName,
    }),
    result.dependents.length > 0
      ? t('admin.workflows.failure_groups.result.dependents', { count: result.dependents.length })
      : undefined,
    releasesLater
      ? t('admin.workflows.failure_groups.result.last_release', {
          time: formatDateAndTime(result.lastReleaseAt),
        })
      : undefined,
  ].filter((sentence): sentence is string => Boolean(sentence));
}

/**
 * That the run ended on a request that failed, and whether that request can have resumed anything.
 * Empty for a run that ended on its own.
 */
function stoppedSentences({ result }: ResumeRun, t: Translate): string[] {
  if (!result.stopped) {
    return [];
  }
  const { asked, refused } = result.stopped;
  return [
    refused
      ? t('admin.workflows.failure_groups.result.stopped.refused', { count: asked })
      : t('admin.workflows.failure_groups.result.stopped.unknown', { count: asked }),
    t('admin.workflows.failure_groups.result.stopped.advice'),
  ];
}

/** The operator asked for all of the target, and the engine did not take all of it. */
function leftBehind({ partial, result }: ResumeRun): boolean {
  return !partial && !result.stopped && result.remaining > 0;
}

/** The operator asked for some of the target, and the rest is still there to resume. */
function hasRest({ partial, result }: ResumeRun): boolean {
  return partial && !result.stopped && result.remaining > 0;
}

/**
 * What the resume did not take: the rest the operator left, or what the engine could not take. A
 * run that ended on a failed request does not know what is left.
 */
function remainingSentence(run: ResumeRun, t: Translate): string | undefined {
  const count = run.result.remaining;
  if (hasRest(run)) {
    return t('admin.workflows.failure_groups.result.rest', { count });
  }
  return leftBehind(run)
    ? t('admin.workflows.failure_groups.result.remaining', { count })
    : undefined;
}

function unfollowedRunColor(run: ResumeRun): string {
  if (run.result.stopped) {
    return 'danger';
  }
  return leftBehind(run) ? 'warning' : 'success';
}

const FollowedRunResult = ({ org, environment, app, run }: ResumeRunResultProps): ReactElement => {
  const { t } = useTranslation();
  const { result } = run;
  const workflowIds = [...result.resumed, ...result.dependents];
  const { outcome, workflows } = useResumedWorkflowsQuery(
    org,
    environment,
    app,
    workflowIds,
    run.id,
  );
  const hasEnded = outcome.completed + outcome.failed === workflowIds.length;

  return (
    <>
      <StudioAlert data-color={runColor(run, outcome)} data-size='sm'>
        {[
          ...queuedSentences({ ...run, releasesLater: run.releasesLater && !hasEnded }, t),
          outcome.unread === 0
            ? t('admin.workflows.failure_groups.result.outcome', {
                completed: outcome.completed,
                failed: outcome.failed,
                active: outcome.active,
              })
            : undefined,
          outcome.unknown > 0
            ? t('admin.workflows.failure_groups.result.unknown', { count: outcome.unknown })
            : undefined,
          ...stoppedSentences(run, t),
          remainingSentence(run, t),
          hasRest(run) ? restVerdict(outcome, hasEnded, t) : undefined,
        ]
          .filter(Boolean)
          .join(' ')}
      </StudioAlert>
      <ResumedWorkflowList
        workflowIds={workflowIds}
        workflows={workflows}
        dependents={result.dependents}
      />
    </>
  );
};

/** A failure while a rest is left is a reason to stop, so it stands out more than one after it all. */
function runColor(run: ResumeRun, outcome: ResumedWorkflowsOutcome): string {
  if (run.result.stopped) {
    return 'danger';
  }
  if (outcome.failed > 0) {
    return hasRest(run) ? 'danger' : 'warning';
  }
  if (outcome.unknown > 0) {
    return 'warning';
  }
  if (outcome.active > 0 || outcome.unread > 0) {
    return 'info';
  }
  return leftBehind(run) ? 'warning' : 'success';
}

/** Whether the workflows that were resumed say the rest can be. Only all of them ending well does. */
function restVerdict(
  outcome: ResumedWorkflowsOutcome,
  hasEnded: boolean,
  t: Translate,
): string | undefined {
  if (outcome.failed > 0) {
    return t('admin.workflows.failure_groups.result.rest.failed');
  }
  return hasEnded ? t('admin.workflows.failure_groups.result.rest.succeeded') : undefined;
}

type ResumedWorkflowListProps = {
  /** In the order the engine releases them, the dependents last. */
  workflowIds: string[];
  workflows: ResumedWorkflowRead[];
  /** The ones among them that were resumed because they depend on another. */
  dependents: string[];
};

/**
 * Each resumed workflow with where it stands. The ones that failed again come first, since they are
 * the ones to look at; the rest keep the order the engine releases them in.
 */
const ResumedWorkflowList = ({
  workflowIds,
  workflows,
  dependents,
}: ResumedWorkflowListProps): ReactElement => {
  const { t } = useTranslation();
  const rows = workflowIds.map((workflowId, index) => ({ workflowId, read: workflows[index] }));
  const failedAgain = rows.filter(({ read }) => resumedWorkflowState(read) === 'failed');
  const others = rows.filter(({ read }) => resumedWorkflowState(read) !== 'failed');

  return (
    <div
      className={classes.resumedWorkflows}
      role='region'
      aria-label={t('admin.workflows.failure_groups.result.list.label')}
      tabIndex={0}
    >
      <StudioTable data-size='sm'>
        <StudioTable.Head>
          <StudioTable.Row>
            <StudioTable.Cell>
              {t('admin.workflows.failure_groups.result.list.instance')}
            </StudioTable.Cell>
            <StudioTable.Cell>
              {t('admin.workflows.failure_groups.result.list.status')}
            </StudioTable.Cell>
          </StudioTable.Row>
        </StudioTable.Head>
        <StudioTable.Body>
          {[...failedAgain, ...others].map(({ workflowId, read }) => (
            <StudioTable.Row key={workflowId}>
              <StudioTable.Cell>
                <div className={classes.cause}>
                  <ResumedWorkflowLink workflowId={workflowId} read={read} />
                  {dependents.includes(workflowId) && (
                    <span className={classes.task}>
                      {t('admin.workflows.failure_groups.result.list.dependent')}
                    </span>
                  )}
                </div>
              </StudioTable.Cell>
              <StudioTable.Cell>
                <ResumedWorkflowStatus read={read} />
              </StudioTable.Cell>
            </StudioTable.Row>
          ))}
        </StudioTable.Body>
      </StudioTable>
    </div>
  );
};

/**
 * Where the workflow stands, or that it is not known. One whose latest read failed is not shown as
 * underway: what an earlier read said follows as what was last known.
 */
const ResumedWorkflowStatus = ({ read }: { read: ResumedWorkflowRead }): ReactElement => {
  const { t } = useTranslation();
  if (resumedWorkflowState(read) !== 'unknown') {
    return read.workflow ? (
      <WorkflowStatusTag status={read.workflow.overallStatus} />
    ) : (
      <StudioSpinner aria-label={t('general.loading')} data-size='xs' />
    );
  }
  return (
    <div className={classes.cause}>
      <span>{t('admin.workflows.failure_groups.result.list.unknown')}</span>
      {read.workflow && (
        <span className={classes.lastKnown}>
          {t('admin.workflows.failure_groups.result.list.last_known')}
          <WorkflowStatusTag status={read.workflow.overallStatus} />
        </span>
      )}
    </div>
  );
};

type ResumedWorkflowLinkProps = {
  workflowId: string;
  read: ResumedWorkflowRead;
};

/** The workflow's instance, when the engine's collection key is an instance id. */
const ResumedWorkflowLink = ({ workflowId, read }: ResumedWorkflowLinkProps): ReactElement => {
  const instanceGuid = extractInstanceGuid(read.workflow?.collectionKey);
  if (instanceGuid === undefined) {
    return <span>{workflowId}</span>;
  }
  return <Link to={`instances/${instanceGuid}`}>{instanceGuid}</Link>;
};
