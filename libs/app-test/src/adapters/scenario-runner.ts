import type { Locator } from '@playwright/test';

import { differences } from '../domain/form-data.ts';
import type { Failure, Scenario, Step } from '../domain/scenario.ts';
import type { AppSession } from './app-session.ts';

export interface StepResult {
  step: number;
  page?: string;
  failures: Failure[];
  /** Console errors and 5xx responses while the step ran. They are reported, but do not fail the step. */
  problems: string[];
}

export interface StepsResult {
  steps: StepResult[];
  /** What stopped the steps, such as a field no component is bound to, or validation that stopped Next. */
  fatal?: Failure;
}

export interface ScenarioResult extends StepsResult {
  name: string;
  ok: boolean;
  seconds: number;
}

/**
 * Whether app-frontend renders what the locator finds as `shown` says. The session has settled before, so this waits
 * only for React to render, up to the session's render timeout.
 */
async function rendersAs(session: AppSession, locator: Locator, shown: boolean): Promise<boolean> {
  const deadline = Date.now() + session.renderTimeout;
  try {
    if (shown) {
      await locator.first().waitFor({ state: 'attached', timeout: session.renderTimeout });
      return true;
    }
    // Every match has to go, not only the first, so wait for the first to go until none is left.
    while ((await locator.count()) > 0) {
      await locator
        .first()
        .waitFor({ state: 'detached', timeout: Math.max(1, deadline - Date.now()) });
    }
    return true;
  } catch {
    return false;
  }
}

const shownOrHidden = (shown: boolean) => (shown ? 'shown' : 'hidden');

async function checks(session: AppSession, step: Step, index: number): Promise<Failure[]> {
  const failures: Failure[] = [];
  await session.settle();
  const fields = [
    ...(step.visible ?? []).map((field) => [field, true] as const),
    ...(step.hidden ?? []).map((field) => [field, false] as const),
  ];
  for (const [field, shown] of fields) {
    if (!(await rendersAs(session, session.field(field), shown))) {
      failures.push({ step: index, message: `${field} should be ${shownOrHidden(shown)}` });
    }
  }
  for (const [component, shown] of Object.entries(step.components ?? {})) {
    if (!(await rendersAs(session, session.componentLocator(component), shown))) {
      const rejected = shown ? await session.configErrors(component) : undefined;
      const whose =
        rejected?.componentId === component.replace(/(-\d+)+$/, '')
          ? 'its configuration'
          : `the configuration of ${rejected?.componentId}, which it is inside`;
      failures.push({
        step: index,
        component,
        message: rejected
          ? `${component} should be shown, but app-frontend rejects ${whose}: ${rejected.errors.join('; ')}`
          : `${component} should be ${shownOrHidden(shown)}`,
      });
    }
  }
  if (step.saved) {
    failures.push(
      ...differences(await session.savedData(), step.saved).map((message) => ({
        step: index,
        message,
      })),
    );
  }
  return failures;
}

async function runStep(session: AppSession, step: Step, index: number): Promise<Failure[]> {
  if (step.page) {
    await session.goToPage(step.page);
  }
  for (const [field, value] of Object.entries(step.fill ?? {})) {
    await session.fill(field, value);
  }
  const failures = await checks(session, step, index);
  if (step.next) {
    await session.next();
  }
  if (step.submit) {
    await session.submit();
  }
  return failures;
}

/** The error's message without Playwright's call log, so the app's validation messages stay in it. */
const messageOf = (error: unknown) =>
  error instanceof Error ? error.message.split('\nCall log:')[0].trim() : String(error);

/**
 * Runs the steps in order on a started session. Stops at the first step that cannot be carried out. `afterStep` runs
 * after each step that was carried out, before the next, such as to take a screenshot of what the step checked.
 */
export async function runSteps(
  session: AppSession,
  steps: Step[],
  afterStep?: (result: StepResult) => Promise<void>,
): Promise<StepsResult> {
  const results: StepResult[] = [];
  for (const [index, step] of steps.entries()) {
    const problemsBefore = session.problems.length;
    const result: StepResult = { step: index, page: step.page, failures: [], problems: [] };
    results.push(result);
    try {
      result.failures = await runStep(session, step, index);
      await afterStep?.(result);
    } catch (error) {
      return { steps: results, fatal: { step: index, message: messageOf(error) } };
    } finally {
      result.problems = [...new Set(session.problems.slice(problemsBefore))];
    }
  }
  return { steps: results };
}

/** Starts the app as the scenario says and runs its steps. */
export async function runScenario(
  session: AppSession,
  scenario: Scenario,
): Promise<ScenarioResult> {
  const started = Date.now();
  let result: StepsResult;
  try {
    await session.start({ party: scenario.party, data: scenario.data });
    result = await runSteps(session, scenario.steps);
  } catch (error) {
    result = {
      steps: [],
      fatal: { step: 0, message: `The app did not start: ${messageOf(error)}` },
    };
  }
  const ok = !result.fatal && result.steps.every((step) => step.failures.length === 0);
  return { name: scenario.name, ok, seconds: (Date.now() - started) / 1000, ...result };
}

/** Every failure of a result, one line each, with the step it happened in. */
export const failureLines = (result: StepsResult): string[] =>
  [...result.steps.flatMap((step) => step.failures), ...(result.fatal ? [result.fatal] : [])].map(
    (failure) => `step ${failure.step + 1}: ${failure.message}`,
  );
