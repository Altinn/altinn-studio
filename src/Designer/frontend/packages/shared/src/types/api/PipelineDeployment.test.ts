import { describe, expect, it } from 'vitest';
import { deployEvent, pipelineDeployment } from 'app-shared/mocks/mocks';
import {
  EventType,
  FailedEventType,
  RetryingEventType,
  SucceededEventType,
  getDeployStatus,
  type DeployEvent,
} from './PipelineDeployment';
import { BuildResult } from '../Build';

const withEvents = (...eventTypes: DeployEvent['eventType'][]) => ({
  ...pipelineDeployment,
  events: eventTypes.map((eventType) => ({
    ...deployEvent,
    eventType,
    created: new Date().toISOString(),
  })),
});

describe('getDeployStatus', () => {
  it('is retrying while Flux tries the first install again', () => {
    expect(
      getDeployStatus(withEvents(EventType.PipelineScheduled, RetryingEventType.InstallRetrying)),
    ).toBe(BuildResult.retrying);
  });

  it('is retrying though the pipeline was recorded after an attempt failed', () => {
    expect(
      getDeployStatus(
        withEvents(
          EventType.PipelineScheduled,
          RetryingEventType.InstallRetrying,
          EventType.PipelineSucceeded,
        ),
      ),
    ).toBe(BuildResult.retrying);
  });

  it('has succeeded once an attempt succeeds', () => {
    expect(
      getDeployStatus(
        withEvents(
          EventType.PipelineSucceeded,
          RetryingEventType.InstallRetrying,
          SucceededEventType.InstallSucceeded,
        ),
      ),
    ).toBe(BuildResult.succeeded);
  });

  it('keeps the result when a failed attempt was recorded after it', () => {
    expect(
      getDeployStatus(
        withEvents(
          EventType.PipelineSucceeded,
          SucceededEventType.InstallSucceeded,
          RetryingEventType.InstallRetrying,
        ),
      ),
    ).toBe(BuildResult.succeeded);
  });

  it('has failed when Flux stopped trying', () => {
    expect(
      getDeployStatus(
        withEvents(
          EventType.PipelineSucceeded,
          RetryingEventType.InstallRetrying,
          FailedEventType.InstallFailed,
        ),
      ),
    ).toBe(BuildResult.failed);
  });
});
