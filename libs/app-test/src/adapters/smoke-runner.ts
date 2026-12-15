import type { Browser, BrowserContext } from '@playwright/test';

import { statelessLayoutSet } from '../domain/app-map/app-map.ts';
import type { Finding } from '../domain/app-map/findings.ts';
import type { RuleResult } from '../domain/oracle/explain.ts';
import { type PageCheck, planSmoke, smokeSteps } from '../domain/smoke-plan.ts';
import { appMap } from './app-directory.ts';
import { AppSession, type SessionOptions } from './app-session.ts';
import { type Evidence, screenshotChecked } from './evidence.ts';
import { runSteps, type StepResult } from './scenario-runner.ts';

/** One component the smoke test looked at, and what the oracle expected of it. */
export interface ComponentResult {
  /** The id app-frontend renders it with. */
  id: string;
  type: string;
  /** The app's text for the component, such as its title. */
  label?: string;
  expected: 'shown' | 'hidden' | 'unknown';
  /** The rule that hides it, or why the oracle cannot decide. */
  because?: string;
  /** Every rule that can hide it, with what it evaluated to and the values it read. Empty when nothing can. */
  rules: RuleResult[];
  /** Whether the app did as the oracle expects. Left out when it was not checked. */
  ok?: boolean;
}

export interface PageResult {
  page: string;
  /** The app's text for the page name, when it has one. */
  label?: string;
  /** Why the page was not opened: the rule that hides it, or why the oracle cannot decide. */
  because?: string;
  /** Every component on the page the smoke test looked at, checked or not. */
  components: ComponentResult[];
  /** The file name of the screenshot taken when the page was checked, in the folder `runSmoke` was given. */
  screenshot?: string;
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

const expectedOf = (visible: boolean | 'unknown') =>
  visible === 'unknown' ? 'unknown' : visible ? 'shown' : 'hidden';

export function componentResults(
  check: PageCheck,
  step: StepResult | undefined,
): ComponentResult[] {
  const failed = new Set(step?.failures.map((failure) => failure.component));
  const opened = check.visible === true && step !== undefined;
  return check.components.map((component) => ({
    id: component.renderedId,
    type: component.type,
    ...(component.label ? { label: component.label } : {}),
    expected: expectedOf(component.visible),
    ...(component.because ? { because: component.because } : {}),
    rules: component.rules,
    ...(opened && component.visible !== 'unknown' ? { ok: !failed.has(component.renderedId) } : {}),
  }));
}

function pageResult(
  check: PageCheck,
  step: StepResult | undefined,
  findings: Finding[],
): PageResult {
  const details = {
    ...(check.label ? { label: check.label } : {}),
    ...(check.because ? { because: check.because } : {}),
    components: componentResults(check, step),
  };
  if (check.visible !== true) {
    const status = check.visible === false ? 'hidden' : 'undecided';
    return {
      page: check.page,
      ...details,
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
    ...details,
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
    // The message starts with the rendered id; the type is put after it, to say what kind of component it is.
    const line = component
      ? `${component.renderedId} (${component.type})${failure.message.slice(component.renderedId.length)}`
      : failure.message;
    (explained ? result.explainedByFindings : result.mismatches).push(line);
  }
  return result;
}

/** Where the smoke test saves a screenshot of each page it checks. */
export type SmokeEvidence = Evidence;

const isClean = (page: PageResult) => page.mismatches.length === 0 && page.problems.length === 0;

interface PagesChecked {
  pages: PageResult[];
  fatal?: string;
}

/**
 * Opens every page of the session's layout set the oracle says is shown, and checks that each component is shown or
 * hidden as the oracle expects. Each page is decided with the data as it is when the test gets there, since opening a
 * page can change it: app-frontend saves, and the app's backend calculates. When app-frontend shows another page than
 * the one opened, the page is decided again with the data it saved, and is reported as hidden when that hides it.
 * `prefix` goes before the page names in the report and the screenshots.
 */
async function checkPages(
  session: AppSession,
  evidence: SmokeEvidence | undefined,
  prefix = '',
): Promise<PagesChecked> {
  const plan = async () => {
    const { set, facts, runLegacyRule } = await session.oracle();
    return planSmoke(set, facts, runLegacyRule);
  };
  const pages: PageResult[] = [];
  const named = (result: PageResult, screenshot?: string) => ({
    ...result,
    page: `${prefix}${result.page}`,
    ...(screenshot ? { screenshot } : {}),
  });
  const order = (await plan()).map((check) => check.page);
  for (const [index, name] of order.entries()) {
    const findCheck = async () => (await plan()).find((check) => check.page === name);
    let check = await findCheck();
    if (!check) {
      continue;
    }
    if (check.visible !== true) {
      pages.push(named(pageResult(check, undefined, session.map.findings)));
      continue;
    }
    const problemsBefore = session.problems.length;
    try {
      await session.goToPage(name);
    } catch (error) {
      pages.push(named(pageResult(check, undefined, session.map.findings)));
      return {
        pages,
        fatal: error instanceof Error ? error.message.split('\nCall log:')[0] : String(error),
      };
    }
    const landed = session.currentPage();
    if (landed !== name) {
      check = (await findCheck()) ?? check;
      if (check.visible !== true) {
        pages.push(
          named(
            pageResult(
              {
                ...check,
                because: `${check.because ?? 'hidden'}, after the data changed when the page opened`,
              },
              undefined,
              session.map.findings,
            ),
          ),
        );
        continue;
      }
      const result = pageResult(check, undefined, session.map.findings);
      pages.push(
        named({
          ...result,
          status: 'checked',
          mismatches: [`app-frontend showed ${landed ?? 'no page'} instead of ${name}`],
          problems: [...new Set(session.problems.slice(problemsBefore))],
        }),
      );
      continue;
    }
    const [step] = smokeSteps([check]);
    const { steps, fatal } = await runSteps(session, [{ components: step.components }]);
    const stepResult = steps[0] && { ...steps[0], page: name };
    let screenshot: string | undefined;
    if (evidence && stepResult && !fatal) {
      const file = `${String(index + 1).padStart(2, '0')}-${prefix.replace('/', '-')}${name}`;
      screenshot = await screenshotChecked(
        session.page,
        evidence,
        file,
        stepResult.failures,
        step.components ?? {},
        (id) => session.componentSelector(id),
      );
    }
    const result = pageResult(check, stepResult, session.map.findings);
    pages.push(
      named(
        { ...result, problems: [...new Set(session.problems.slice(problemsBefore))] },
        screenshot,
      ),
    );
    if (fatal) {
      return { pages, fatal: fatal.message };
    }
  }
  return { pages };
}

/**
 * Starts the app in its own browser context, opens every page the oracle says is shown, and checks that each
 * component is shown or hidden as the oracle expects. The checks run as steps, as a test written by hand does. An app
 * that shows a layout set on entry, before the user has an instance, has those pages checked first, in a context of
 * their own; the pages of its instance are checked after, when it has layout sets for its process tasks.
 */
export async function runSmoke(
  browser: Browser,
  appDir: string,
  options: SessionOptions,
  evidence?: SmokeEvidence,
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
  const stateless = statelessLayoutSet(map);
  const hasInstanceLayouts = map.layoutSets.some((set) => set !== stateless);
  const contexts: BrowserContext[] = [];
  const newSession = async () => {
    const context = await browser.newContext();
    contexts.push(context);
    return new AppSession(await context.newPage(), map, options);
  };
  const fatals: string[] = [];
  try {
    if (stateless) {
      const session = await newSession();
      await session.startStateless();
      const checked = await checkPages(session, evidence, `${stateless.id}/`);
      report.pages.push(...checked.pages);
      fatals.push(...(checked.fatal ? [checked.fatal] : []));
    }
    if (!stateless || hasInstanceLayouts) {
      const session = await newSession();
      await session.start();
      report.party = `${session.party!.userId}.${session.party!.partyId}`;
      report.instance = `${session.route.partyId}/${session.route.instanceGuid}`;
      const checked = await checkPages(session, evidence);
      report.pages.push(...checked.pages);
      fatals.push(...(checked.fatal ? [checked.fatal] : []));
    }
    report.fatal = fatals.length > 0 ? fatals.join('\n') : undefined;
    report.ok = fatals.length === 0 && report.pages.every(isClean);
  } catch (error) {
    // The whole message, which can say why on the lines after the first, without Playwright's call log.
    report.fatal =
      error instanceof Error ? error.message.split('\nCall log:')[0].trim() : String(error);
  } finally {
    await Promise.all(contexts.map((context) => context.close()));
    report.seconds = Math.round((Date.now() - started) / 100) / 10;
  }
  return report;
}
