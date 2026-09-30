import classes from './DeploymentEnvironment.module.css';
import { DeploymentEnvironmentStatus } from './DeploymentEnvironmentStatus';
import { Deploy } from './Deploy';
import { DeploymentEnvironmentLogList } from './DeploymentEnvironmentLogList';
import {
  mayBeInEnvironmentAfter,
  getDeployStatus,
  type PipelineDeployment,
} from 'app-shared/types/api/PipelineDeployment';
import type { RunningApp } from 'app-shared/types/api/RunningApp';
import { BuildResult } from 'app-shared/types/Build';
import { getDefaultAppStatus } from './Deploy/utils';

export interface DeploymentEnvironmentProps {
  pipelineDeploymentList: PipelineDeployment[];
  runningApp: RunningApp;
  isStatusUnknown?: boolean;
  envName: string;
  isProduction: boolean;
  urlToApp?: string;
  orgName: string;
}

export const DeploymentEnvironment = ({
  pipelineDeploymentList,
  runningApp,
  isStatusUnknown,
  envName,
  isProduction,
  urlToApp,
  orgName,
}: DeploymentEnvironmentProps) => {
  const lastPipelineDeployment = pipelineDeploymentList[0];
  const deploymentStatus = getDeployStatus(lastPipelineDeployment);
  const isDeploymentInProgress = deploymentStatus === BuildResult.none;
  return (
    <div className={classes.container}>
      <div className={classes.header}>
        <DeploymentEnvironmentStatus
          runningApp={runningApp}
          isDeploymentInProgress={isDeploymentInProgress}
          isStatusUnknown={isStatusUnknown}
          mayBeInEnvironment={mayBeInEnvironmentAfter(lastPipelineDeployment)}
          envName={envName}
          isProduction={isProduction}
          urlToApp={urlToApp}
        />
      </div>
      <div className={classes.content}>
        <Deploy
          appDeployedVersion={runningApp?.version}
          isDeploymentInProgress={isDeploymentInProgress}
          envName={envName}
          isProduction={isProduction}
          orgName={orgName}
          defaultAppStatus={getDefaultAppStatus(pipelineDeploymentList, isProduction)}
        />
        <DeploymentEnvironmentLogList
          envName={envName}
          isProduction={isProduction}
          pipelineDeploymentList={pipelineDeploymentList}
        />
      </div>
    </div>
  );
};
