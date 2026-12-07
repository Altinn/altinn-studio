import { describe, expect, it } from 'vitest';
import { mayBeInEnvironmentAfter, FailedEventType, SucceededEventType } from './PipelineDeployment';
import { deployEvent, pipelineDeployment } from '../../mocks/mocks';

const undeploy = (lastEventType?: SucceededEventType | FailedEventType) => ({
  ...pipelineDeployment,
  deploymentType: 'Decommission' as const,
  events: lastEventType
    ? [{ ...deployEvent, eventType: lastEventType, created: new Date().toISOString() }]
    : [],
});

describe('mayBeInEnvironmentAfter', () => {
  it('may be in the environment after a deploy, whether or not it succeeded', () => {
    expect(mayBeInEnvironmentAfter(pipelineDeployment)).toBe(true);
    expect(
      mayBeInEnvironmentAfter({
        ...pipelineDeployment,
        events: [{ ...deployEvent, eventType: FailedEventType.InstallFailed }],
      }),
    ).toBe(true);
  });

  it('may still be in the environment after an undeploy that failed', () => {
    expect(mayBeInEnvironmentAfter(undeploy(FailedEventType.UninstallFailed))).toBe(true);
  });

  it('may still be in the environment while an undeploy is in progress', () => {
    expect(mayBeInEnvironmentAfter(undeploy())).toBe(true);
  });

  it('is not in the environment after an undeploy that succeeded', () => {
    expect(mayBeInEnvironmentAfter(undeploy(SucceededEventType.UninstallSucceeded))).toBe(false);
  });

  it('is not in the environment when it was never deployed there', () => {
    expect(mayBeInEnvironmentAfter(undefined)).toBe(false);
  });
});
