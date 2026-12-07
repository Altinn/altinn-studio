import { describe, expect, it } from 'vitest';
import { canUndeployAfter, FailedEventType, SucceededEventType } from './PipelineDeployment';
import { deployEvent, pipelineDeployment } from '../../mocks/mocks';

const undeploy = (lastEventType?: SucceededEventType | FailedEventType) => ({
  ...pipelineDeployment,
  deploymentType: 'Decommission' as const,
  events: lastEventType
    ? [{ ...deployEvent, eventType: lastEventType, created: new Date().toISOString() }]
    : [],
});

describe('canUndeployAfter', () => {
  it('lets the user undeploy after a deploy, whether or not it succeeded', () => {
    expect(canUndeployAfter(pipelineDeployment)).toBe(true);
    expect(
      canUndeployAfter({
        ...pipelineDeployment,
        events: [{ ...deployEvent, eventType: FailedEventType.InstallFailed }],
      }),
    ).toBe(true);
  });

  it('lets the user undeploy again after an undeploy that failed', () => {
    expect(canUndeployAfter(undeploy(FailedEventType.UninstallFailed))).toBe(true);
  });

  it('does not let the user undeploy after an undeploy that succeeded or still runs', () => {
    expect(canUndeployAfter(undeploy(SucceededEventType.UninstallSucceeded))).toBe(false);
    expect(canUndeployAfter(undeploy())).toBe(false);
  });

  it('does not let the user undeploy an app that was never deployed', () => {
    expect(canUndeployAfter(undefined)).toBe(false);
  });
});
