import type { Browser } from '@playwright/test';

import type { Finding } from '../domain/app-map/findings.ts';
import { type PageCheck, planSmoke, smokeSteps } from '../domain/smoke-plan.ts';
import { appMap } from './app-directory.ts';
import { AppSession, type SessionOptions } from './app-session.ts';
import { runSteps, type StepResult } from './scenario-runner.ts';

export interface PageResult {
  page: string;
  /** `hidden` and `undecided` pages are not opened: the oracle says the user never sees them, or cannot tell. */
  status: 'checked' | 'hidden' | 'undecided';
  checked: number;
  undecided: number;
  /** Components the app shows or hides against what the oracle expects. */
  mismatches: string[];
  /** Mismatches that a finding in the app explains, such as a summary of a page that does not exist. */
  explainedByFindings: string[];
  /** Console errors and 5xx responses while the page loaded. */
  problems: string[];
}

export interface SmokeReport {
  app: string;
  appDir: string;
  ok: boolean;
  seconds: number;
  party?: string;
  instance?: string;
  pages: PageResult[];
  /** Defects in the app's configuration, found without running it. */
  findings: Finding[];
  fatal?: string;
}

function pageResult(
  check: PageCheck,
  step: StepResult | undefined,
  findings: Finding[],
): PageResult {
  if (check.visible !== true) {
    const status = check.visible === false ? 'hidden' : 'undecided';
    return {
      page: check.page,
      status,
      checked: 0,
      undecided: 0,
      mismatches: [],
      explainedByFindings: [],
      problems: [],
    };
  }
  const decided = check.components.filter((component) => component.visible !== 'unknown');
  const result: PageResult = {
    page: check.page,
    status: 'checked',
    checked: decided.length,
    undecided: check.components.length - decided.length,
    mismatches: [],
    explainedByFindings: [],
    problems: step?.problems ?? [],
  };
  for (const failure of step?.failures ?? []) {
    const component = check.components.find(
      (candidate) => candidate.renderedId === failure.component,
    );
    const explained = findings.some((finding) => finding.componentId === component?.id);
    const line = component
      ? `${component.renderedId} (${component.type}) should be ${component.visible ? 'shown' : 'hidden'}`
      : failure.message;
    (explained ? result.explainedByFindings : result.mismatches).push(line);
  }
  return result;
}

const isClean = (page: PageResult) => page.mismatches.length === 0 && page.problems.length === 0;

/**
 * Starts the app in its own browser context, opens every page the oracle says is shown, and checks that each
 * component is shown or hidden as the oracle expects. The checks run as steps, as a test written by hand does.
 */
export async function runSmoke(
  browser: Browser,
  appDir: string,
  options: SessionOptions,
): Promise<SmokeReport> {
  const started = Date.now();
  const map = appMap(appDir);
  const report: SmokeReport = {
    app: map.id,
    appDir,
    ok: false,
    seconds: 0,
    pages: [],
    findings: map.findings,
  };
  const context = await browser.newContext();
  try {
    const session = new AppSession(await context.newPage(), map, options);
    await session.start();
    report.party = `${session.party!.userId}.${session.party!.partyId}`;
    report.instance = `${session.route.partyId}/${session.route.instanceGuid}`;
    const { set, facts, runLegacyRule } = await session.oracle();
    const checks = planSmoke(set, facts, runLegacyRule);
    const { steps, fatal } = await runSteps(session, smokeSteps(checks));
    report.pages = checks.map((check) =>
      pageResult(
        check,
        steps.find((step) => step.page === check.page),
        map.findings,
      ),
    );
    report.fatal = fatal?.message;
    report.ok = !fatal && report.pages.every(isClean);
  } catch (error) {
    report.fatal = error instanceof Error ? error.message.split('\n')[0] : String(error);
  } finally {
    await context.close();
    report.seconds = Math.round((Date.now() - started) / 100) / 10;
  }
  return report;
}
