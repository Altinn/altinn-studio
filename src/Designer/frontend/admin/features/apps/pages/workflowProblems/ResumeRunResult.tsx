import type { ReactElement } from 'react';
import { StudioAlert, StudioSpinner, StudioTable } from '@designer/components';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { WorkflowStatusTag } from 'admin/features/apps/components/WorkflowStatusTag/WorkflowStatusTag';
import { useResumedWorkflowsQuery } from 'admin/features/apps/hooks/queries/useResumedWorkflowsQuery';
import type { WorkflowStatus } from 'admin/features/apps/types/workflows/WorkflowStatus';
import type {
  ResumeGroupResult,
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
    return (
      <StudioAlert data-color='info' data-size='sm'>
        {t('admin.workflows.failure_groups.result.none', { step: stepName })}
      </StudioAlert>
    );
  }
  if (count > MAX_FOLLOWED_WORKFLOWS) {
    return (
      <StudioAlert data-color={leftBehind(run) ? 'warning' : 'success'} data-size='sm'>
        {[
          ...queuedSentences(run, t),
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
function queuedSentences({ stepName, result, releasesLater }: ResumeRun, t: Translate) {
  return [
    t('admin.workflows.failure_groups.result.queued', {
      count: result.resumed.length,
      step: stepName,
    }),
    releasesLater
      ? t('admin.workflows.failure_groups.result.last_release', {
          time: formatDateAndTime(result.lastReleaseAt),
        })
      : undefined,
  ].filter((sentence): sentence is string => Boolean(sentence));
}

/** The operator asked for all of the target, and the engine did not take all of it. */
function leftBehind({ partial, result }: ResumeRun): boolean {
  return !partial && result.remaining > 0;
}

/** The operator asked for some of the target, and the rest is still there to resume. */
function hasRest({ partial, result }: ResumeRun): boolean {
  return partial && result.remaining > 0;
}

/** What the resume did not take: the rest the operator left, or what the engine could not take. */
function remainingSentence(run: ResumeRun, t: Translate): string | undefined {
  const count = run.result.remaining;
  if (hasRest(run)) {
    return t('admin.workflows.failure_groups.result.rest', { count });
  }
  return leftBehind(run)
    ? t('admin.workflows.failure_groups.result.remaining', { count })
    : undefined;
}

const FollowedRunResult = ({ org, environment, app, run }: ResumeRunResultProps): ReactElement => {
  const { t } = useTranslation();
  const { result } = run;
  const { outcome, workflows } = useResumedWorkflowsQuery(org, environment, app, result.resumed);

  return (
    <>
      <StudioAlert data-color={runColor(run, outcome)} data-size='sm'>
        {[
          ...queuedSentences({ ...run, releasesLater: run.releasesLater && outcome.active > 0 }, t),
          t('admin.workflows.failure_groups.result.outcome', outcome),
          remainingSentence(run, t),
          hasRest(run) ? restVerdict(outcome, t) : undefined,
        ]
          .filter(Boolean)
          .join(' ')}
      </StudioAlert>
      <ResumedWorkflowList workflowIds={result.resumed} workflows={workflows} />
    </>
  );
};

/** A failure while a rest is left is a reason to stop, so it stands out more than one after it all. */
function runColor(run: ResumeRun, outcome: ResumedWorkflowsOutcome): string {
  if (outcome.failed > 0) {
    return hasRest(run) ? 'danger' : 'warning';
  }
  if (outcome.active > 0) {
    return 'info';
  }
  return leftBehind(run) ? 'warning' : 'success';
}

/** Whether the workflows that were resumed say the rest can be. */
function restVerdict(outcome: ResumedWorkflowsOutcome, t: Translate): string | undefined {
  if (outcome.failed > 0) {
    return t('admin.workflows.failure_groups.result.rest.failed');
  }
  return outcome.active === 0
    ? t('admin.workflows.failure_groups.result.rest.succeeded')
    : undefined;
}

type ResumedWorkflowListProps = {
  /** In the order the engine releases them. */
  workflowIds: string[];
  workflows: (WorkflowStatus | null | undefined)[];
};

/**
 * Each resumed workflow with where it stands. The ones that failed again come first, since they are
 * the ones to look at; the rest keep the order the engine releases them in.
 */
const ResumedWorkflowList = ({
  workflowIds,
  workflows,
}: ResumedWorkflowListProps): ReactElement => {
  const { t } = useTranslation();
  const rows = workflowIds.map((workflowId, index) => ({ workflowId, workflow: workflows[index] }));
  const failedAgain = rows.filter(({ workflow }) => resumedWorkflowState(workflow) === 'failed');
  const others = rows.filter(({ workflow }) => resumedWorkflowState(workflow) !== 'failed');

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
          {[...failedAgain, ...others].map(({ workflowId, workflow }) => (
            <StudioTable.Row key={workflowId}>
              <StudioTable.Cell>
                <ResumedWorkflowLink workflowId={workflowId} workflow={workflow} />
              </StudioTable.Cell>
              <StudioTable.Cell>
                {workflow ? (
                  <WorkflowStatusTag status={workflow.overallStatus} />
                ) : (
                  <StudioSpinner aria-label={t('general.loading')} data-size='xs' />
                )}
              </StudioTable.Cell>
            </StudioTable.Row>
          ))}
        </StudioTable.Body>
      </StudioTable>
    </div>
  );
};

type ResumedWorkflowLinkProps = {
  workflowId: string;
  workflow: WorkflowStatus | null | undefined;
};

/** The workflow's instance, when the engine's collection key is an instance id. */
const ResumedWorkflowLink = ({ workflowId, workflow }: ResumedWorkflowLinkProps): ReactElement => {
  const instanceGuid = extractInstanceGuid(workflow?.collectionKey);
  if (instanceGuid === undefined) {
    return <span>{workflowId}</span>;
  }
  return <Link to={`instances/${instanceGuid}`}>{instanceGuid}</Link>;
};
