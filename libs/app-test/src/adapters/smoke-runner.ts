import type { Browser, Page } from '@playwright/test';

import type { Finding } from '../domain/app-map/findings.ts';
import { type PageCheck, planSmoke } from '../domain/smoke-plan.ts';
import { appFrontend } from './app-frontend.ts';
import { appMap } from './app-directory.ts';
import { AppSession, type SessionOptions } from './app-session.ts';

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

const isRendered = async (page: Page, renderedId: string) =>
  (await page.locator(appFrontend.component(renderedId)).count()) > 0;

async function checkPage(
  session: AppSession,
  check: PageCheck,
  findings: Finding[],
): Promise<PageResult> {
  const result: PageResult = {
    page: check.page,
    status: 'checked',
    checked: 0,
    undecided: 0,
    mismatches: [],
    explainedByFindings: [],
    problems: [],
  };
  const hasFinding = (id: string) => findings.some((finding) => finding.componentId === id);
  if (check.visible !== true) {
    return { ...result, status: check.visible === false ? 'hidden' : 'undecided' };
  }
  const problemsBefore = session.problems.length;
  await session.goToPage(check.page);
  for (const component of check.components) {
    if (component.visible === 'unknown') {
      result.undecided += 1;
      continue;
    }
    result.checked += 1;
    if ((await isRendered(session.page, component.renderedId)) !== component.visible) {
      const mismatch = `${component.renderedId} (${component.type}) should be ${component.visible ? 'shown' : 'hidden'}`;
      (hasFinding(component.id) ? result.explainedByFindings : result.mismatches).push(mismatch);
    }
  }
  result.problems = [...new Set(session.problems.slice(problemsBefore))];
  return result;
}

const isClean = (page: PageResult) => page.mismatches.length === 0 && page.problems.length === 0;

/**
 * Starts the app in its own browser context, opens every page the oracle says is shown, and checks that each
 * component is shown or hidden as the oracle expects.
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
    for (const check of planSmoke(set, facts, runLegacyRule)) {
      report.pages.push(await checkPage(session, check, map.findings));
    }
    report.ok = report.pages.every(isClean);
  } catch (error) {
    report.fatal = error instanceof Error ? error.message.split('\n')[0] : String(error);
  } finally {
    await context.close();
    report.seconds = Math.round((Date.now() - started) / 100) / 10;
  }
  return report;
}
