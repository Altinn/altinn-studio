import classes from './DeploymentEnvironmentLogList.module.css';
import { DateUtils } from '@designer/pure-functions';
import { Trans, useTranslation } from 'react-i18next';
import classNames from 'classnames';

import { getDeployStatus, type PipelineDeployment } from 'app-shared/types/api/PipelineDeployment';
import type { RunningApp } from 'app-shared/types/api/RunningApp';
import { BuildResult } from 'app-shared/types/Build';
import {
  ExclamationmarkTriangleFillIcon,
  CheckmarkCircleFillIcon,
  XMarkOctagonFillIcon,
  ExternalLinkIcon,
} from '@designer/icons';
import { StudioLink, StudioSpinner, StudioTable } from '@designer/components';
import { getAzureDevopsBuildResultUrl } from 'app-development/utils/urlHelper';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { grafanaPodLogsUrl } from 'app-shared/ext-urls';

export interface DeploymentEnvironmentLogListProps {
  envName: string;
  isProduction: boolean;
  pipelineDeploymentList: PipelineDeployment[];
  runningApp?: RunningApp;
}

const getIcon = (buildResult: BuildResult) => {
  const classnames = classNames(classes.icon, classes[`${buildResult}Icon`]);
  switch (buildResult) {
    case BuildResult.failed:
      return <XMarkOctagonFillIcon className={classnames} />;
    case BuildResult.canceled:
    case BuildResult.partiallySucceeded:
    case BuildResult.retrying:
      return <ExclamationmarkTriangleFillIcon className={classnames} />;
    case BuildResult.succeeded:
      return <CheckmarkCircleFillIcon className={classnames} />;
    case BuildResult.none:
    default:
      return <StudioSpinner aria-hidden spinnerTitle='' data-size='sm' className={classnames} />;
  }
};

export const DeploymentEnvironmentLogList = ({
  envName,
  isProduction,
  pipelineDeploymentList,
}: DeploymentEnvironmentLogListProps) => {
  const { org, app } = useStudioEnvironmentParams();
  const { t } = useTranslation();

  const envTitle = isProduction
    ? t(`general.production_environment_alt`).toLowerCase()
    : `${t('general.test_environment_alt').toLowerCase()} ${envName?.toUpperCase()}`;

  return (
    <>
      {pipelineDeploymentList.length === 0 ? (
        <div id={`deploy-history-for-${envName.toLowerCase()}-unavailable`}>
          {t('app_deployment.table.deployed_version_history_empty', { envTitle })}
        </div>
      ) : (
        <div className={classes.tableWrapper} id={`deploy-history-table-${envName}`}>
          <StudioTable data-size='sm' stickyHeader className={classes.table}>
            <StudioTable.Head>
              <StudioTable.Row>
                <StudioTable.HeaderCell
                  className={classNames(classes.tableHeaderCell, classes.tableIconCell)}
                />
                <StudioTable.HeaderCell className={classes.tableHeaderCell}>
                  {t('app_deployment.table.status')}
                </StudioTable.HeaderCell>
                <StudioTable.HeaderCell className={classes.tableHeaderCell}>
                  {t('app_deployment.table.version_col')}
                </StudioTable.HeaderCell>
                <StudioTable.HeaderCell className={classes.tableHeaderCell}>
                  {t('app_deployment.table.available_version_col')}
                </StudioTable.HeaderCell>
                <StudioTable.HeaderCell className={classes.tableHeaderCell}>
                  {t('app_deployment.table.deployed_by_col')}
                </StudioTable.HeaderCell>
                <StudioTable.HeaderCell className={classes.tableHeaderCell}>
                  {t('app_deployment.table.build_log')}
                </StudioTable.HeaderCell>
              </StudioTable.Row>
            </StudioTable.Head>
            <StudioTable.Body>
              {pipelineDeploymentList.map((deploy: PipelineDeployment, index: number) => {
                const deploymentStatus = getLogStatus(deploy, index);
                const areLogsAvailable =
                  deploy.build?.started != null &&
                  DateUtils.isDateWithinDays(deploy.build.started, 30);

                const tableCellStatusClassName = classes[deploymentStatus];

                return (
                  <StudioTable.Row
                    key={deploy.build?.id ?? deploy.created}
                    className={tableCellStatusClassName}
                  >
                    <StudioTable.Cell
                      className={classNames(
                        classes.tableCell,
                        classes.tableIconCell,
                        tableCellStatusClassName,
                      )}
                    >
                      {getIcon(deploymentStatus)}
                    </StudioTable.Cell>
                    <StudioTable.Cell
                      className={classNames(
                        classes.tableCell,
                        tableCellStatusClassName,
                        classes.statusCell,
                      )}
                    >
                      {deploy.deploymentType === 'Deploy' &&
                      (deploymentStatus === BuildResult.failed ||
                        deploymentStatus === BuildResult.retrying) &&
                      areLogsAvailable ? (
                        <span>
                          <Trans
                            i18nKey={`app_deployment.pipeline_deployment.build_result.${deploymentStatus}.details`}
                            components={{
                              grafana: (() => {
                                const deployStart =
                                  deploy.events.at(0)?.created ?? deploy.build?.started;
                                const deployStartTime = new Date(deployStart).getTime();

                                const deployFinish =
                                  deploy.events.at(-1)?.created ?? deploy.build?.finished;
                                // Flux is still trying, so later attempts log after the last event.
                                const deployFinishTime =
                                  deployFinish && deploymentStatus !== BuildResult.retrying
                                    ? new Date(deployFinish).getTime()
                                    : undefined;

                                return (
                                  <StudioLink
                                    href={grafanaPodLogsUrl({
                                      org,
                                      env: envName,
                                      app,
                                      isProduction,
                                      deployStartTime,
                                      deployFinishTime,
                                    })}
                                    rel='noopener noreferrer'
                                    target='_blank'
                                    icon={
                                      <ExternalLinkIcon
                                        title={t('general.link_opens_in_new_tab')}
                                      />
                                    }
                                    iconPlacement={'right'}
                                  >
                                    Grafana
                                  </StudioLink>
                                );
                              })(),
                              buildLog: deploy.build?.id ? (
                                <StudioLink
                                  href={getAzureDevopsBuildResultUrl(deploy.build.id)}
                                  rel='noopener noreferrer'
                                  target='_blank'
                                  icon={
                                    <ExternalLinkIcon title={t('general.link_opens_in_new_tab')} />
                                  }
                                  iconPlacement={'right'}
                                >
                                  Build log
                                </StudioLink>
                              ) : null,
                            }}
                          />
                        </span>
                      ) : (
                        t(getStatusTextByDeploymentType(deploy, deploymentStatus))
                      )}
                      {deploy.events.length > 0 && (
                        <details className={classes.eventsDetails}>
                          <summary>{t('app_deployment.events')}</summary>
                          <ul className={classes.events}>
                            {deploy.events.map((event) => (
                              <li key={event.created + event.eventType} className={classes.event}>
                                <time className={classes.eventCreatedDate} dateTime={event.created}>
                                  {DateUtils.formatDateTime(event.created)}
                                </time>
                                <pre className={classes.eventMessage}>{event.message}</pre>
                              </li>
                            ))}
                          </ul>
                        </details>
                      )}
                    </StudioTable.Cell>
                    <StudioTable.Cell
                      className={classNames(
                        classes.tableCell,
                        tableCellStatusClassName,
                        classes.versionCell,
                      )}
                    >
                      {deploy.tagName}
                    </StudioTable.Cell>
                    <StudioTable.Cell
                      className={classNames(
                        classes.tableCell,
                        tableCellStatusClassName,
                        classes.finishedDateCell,
                      )}
                    >
                      {(deploy.build?.finished ?? deploy.created) &&
                        DateUtils.formatDateTime(deploy.build?.finished ?? deploy.created)}
                    </StudioTable.Cell>
                    <StudioTable.Cell
                      className={classNames(
                        classes.tableCell,
                        tableCellStatusClassName,
                        classes.deployedByCell,
                      )}
                    >
                      {deploy.createdBy}
                    </StudioTable.Cell>
                    <StudioTable.Cell
                      className={classNames(
                        classes.tableCell,
                        tableCellStatusClassName,
                        classes.buildLogCell,
                      )}
                    >
                      {deploy.build?.started &&
                        (areLogsAvailable ? (
                          <StudioLink
                            href={getAzureDevopsBuildResultUrl(deploy.build.id)}
                            target='_newTab'
                            rel='noopener noreferrer'
                          >
                            {t('app_deployment.table.build_log_active_link')}
                          </StudioLink>
                        ) : (
                          t('app_deployment.table.build_log_expired_link')
                        ))}
                    </StudioTable.Cell>
                  </StudioTable.Row>
                );
              })}
            </StudioTable.Body>
          </StudioTable>
        </div>
      )}
    </>
  );
};

// The list is newest first. An older deploy whose install was still retrying never started: a later deploy or
// undeploy replaced it.
function getLogStatus(deployment: PipelineDeployment, index: number): BuildResult {
  const status = getDeployStatus(deployment);
  return index > 0 && status === BuildResult.retrying ? BuildResult.failed : status;
}

function getStatusTextByDeploymentType(
  deployment: PipelineDeployment,
  deploymentStatus: BuildResult,
): string {
  const isUndeploy = deployment.deploymentType === 'Decommission';
  return isUndeploy
    ? `app_deployment.pipeline_undeploy.build_result.${deploymentStatus}`
    : `app_deployment.pipeline_deployment.build_result.${deploymentStatus}`;
}
