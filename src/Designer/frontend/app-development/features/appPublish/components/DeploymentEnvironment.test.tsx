import { describe, expect, it } from 'vitest';
import { screen } from '@testing-library/react';
import { DeploymentEnvironment } from './DeploymentEnvironment';
import { APP_DEVELOPMENT_BASENAME } from 'app-shared/constants';
import { renderWithProviders } from '../../../test/testUtils';
import { build, deployEvent, pipelineDeployment, runningApp } from 'app-shared/mocks/mocks';
import {
  FailedEventType,
  SucceededEventType,
  type PipelineDeployment,
} from 'app-shared/types/api/PipelineDeployment';
import { BuildResult } from 'app-shared/types/Build';
import { app, org } from '@designer/testing/testids';
import { textMock } from '@designer/testing/mocks/i18nMock';

const deploy = (buildId: string, finished: string): PipelineDeployment => ({
  ...pipelineDeployment,
  envName: 'tt02',
  tagName: '2',
  build: { ...build, id: buildId, result: BuildResult.succeeded, finished },
});

describe('DeploymentEnvironment', () => {
  it('shows when the deploy that runs was published, though the tag was deployed again since', () => {
    renderWithProviders(
      <DeploymentEnvironment
        pipelineDeploymentList={[
          deploy('300', '2026-10-02T12:00:00Z'),
          deploy('100', '2026-10-01T12:00:00Z'),
        ]}
        runningApp={{
          ...runningApp,
          environment: 'tt02',
          version: '2',
          buildId: '100',
          publishedAt: '2026-10-01T12:00:00Z',
        }}
        envName='tt02'
        isProduction={false}
        orgName={org}
      />,
      { startUrl: `${APP_DEVELOPMENT_BASENAME}/${org}/${app}/deploy` },
    );

    expect(screen.getByText(/app_deployment\.last_published.*01\.10\.2026/)).toBeInTheDocument();
  });

  it('says that the app does not run when the deploy history may leave it there, and offers to undeploy it', () => {
    renderEnvironment([
      {
        ...deploy('300', '2026-10-02T12:00:00Z'),
        events: [{ ...deployEvent, eventType: FailedEventType.InstallFailed }],
      },
    ]);

    expect(screen.getByText(textMock('app_deployment.status.not_running'))).toBeInTheDocument();
    expect(getMoreOptionsMenuTrigger()).toBeInTheDocument();
  });

  it('offers nothing more for an app that was undeployed', () => {
    renderEnvironment([
      {
        ...deploy('300', '2026-10-02T12:00:00Z'),
        deploymentType: 'Decommission',
        events: [{ ...deployEvent, eventType: SucceededEventType.UninstallSucceeded }],
      },
    ]);

    expect(screen.getByText(textMock('app_deployment.status.none'))).toBeInTheDocument();
    expect(queryMoreOptionsMenuTrigger()).not.toBeInTheDocument();
  });
});

function renderEnvironment(pipelineDeploymentList: PipelineDeployment[]): void {
  renderWithProviders(
    <DeploymentEnvironment
      pipelineDeploymentList={pipelineDeploymentList}
      runningApp={undefined}
      envName='tt02'
      isProduction={false}
      orgName={org}
    />,
    { startUrl: `${APP_DEVELOPMENT_BASENAME}/${org}/${app}/deploy` },
  );
}

const getMoreOptionsMenuTrigger = (): HTMLElement =>
  screen.getByRole('button', { name: textMock('app_deployment.deploy_more_options_menu_label') });

const queryMoreOptionsMenuTrigger = (): HTMLElement | null =>
  screen.queryByRole('button', {
    name: textMock('app_deployment.deploy_more_options_menu_label'),
  });
