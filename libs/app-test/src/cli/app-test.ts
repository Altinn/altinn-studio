#!/usr/bin/env node
import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { basename, join, resolve } from 'node:path';
import { parseArgs } from 'node:util';

import { chromium } from '@playwright/test';

import { appMap } from '../adapters/app-directory.ts';
import { AppSession, type SessionOptions } from '../adapters/app-session.ts';
import { DEFAULT_LOCALTEST_URL } from '../adapters/localtest.ts';
import { type FillReport, runFillThrough } from '../adapters/fill-runner.ts';
import { failureLines, runScenario, type ScenarioResult } from '../adapters/scenario-runner.ts';
import { runSmoke, type SmokeReport } from '../adapters/smoke-runner.ts';
import type { AppMap } from '../domain/app-map/app-map.ts';
import { appMapToMarkdown } from '../domain/app-map/markdown.ts';
import { parseScenario, type Scenario } from '../domain/scenario.ts';

const usage = `Usage:
  app-test map <appDir> [--json]
      The app's pages, components, data bindings and the rules that show or hide them.
  app-test smoke <appDir...> [--fill] [--parallel <n>] [--json <file>] [--screenshots <dir>] [--localtest <url>] [--timeout <s>] [--headed]
      Starts each app against localtest and checks every page it shows against the oracle. With --fill, fills in each
      page with values made from the options and the data model, and goes on with Next and submit to the end. With
      --screenshots, saves each checked page with what was checked outlined, in a folder per app. --timeout is how
      long to wait for a page or the app, 30 seconds by default.
  app-test run <appDir> [<test.json>...] [--json <file>] [--localtest <url>] [--timeout <s>] [--headed]
      Runs tests written as JSON against the app on localtest, by default every file in <appDir>/app-test.`;

/** The folder in an app's repository that holds its tests written as JSON. */
const TESTS_FOLDER = 'app-test';

const DEFAULT_PARALLEL = 4;

function mapAsJson(map: AppMap) {
  return {
    id: map.id,
    layoutSets: map.layoutSets.map((set) => ({
      id: set.id,
      dataType: set.dataType,
      tasks: set.tasks,
      pageOrder: set.pageOrder,
      pages: set.layout.pages,
      legacyRules: set.legacyRules,
    })),
    findings: map.findings,
  };
}

async function inParallel<T, R>(
  items: T[],
  limit: number,
  work: (item: T) => Promise<R>,
): Promise<R[]> {
  const results: R[] = new Array(items.length);
  let next = 0;
  const worker = async () => {
    for (let index = next++; index < items.length; index = next++) {
      results[index] = await work(items[index]);
    }
  };
  await Promise.all(Array.from({ length: Math.min(limit, items.length) }, worker));
  return results;
}

function describeReport(report: SmokeReport): string {
  const status = report.fatal ? 'FAILED TO RUN' : report.ok ? 'ok' : 'FAILED';
  const lines = [
    `${report.app}: ${status} in ${report.seconds}s${report.party ? ` as ${report.party}, instance ${report.instance}` : ''}`,
  ];
  if (report.fatal) {
    lines.push(`  ${report.fatal}`);
  }
  for (const page of report.pages) {
    const counts =
      page.status === 'checked'
        ? `${page.checked} checked, ${page.undecided} undecided`
        : `not opened: ${page.status}`;
    lines.push(
      `  ${page.mismatches.length + page.problems.length > 0 ? '✗' : '·'} ${page.page}: ${counts}`,
    );
    lines.push(...[...page.mismatches, ...page.problems].map((line) => `      ${line}`));
    lines.push(
      ...page.explainedByFindings.map((line) => `      ${line}, explained by an app finding`),
    );
  }
  lines.push(...report.findings.map((finding) => `  app finding: ${finding.message}`));
  return lines.join('\n');
}

const shortValue = (value: unknown) => {
  const text = Array.isArray(value) ? value.join(', ') : String(value);
  return text.length > 40 ? `${text.slice(0, 39)}…` : text;
};

function describeFill(report: FillReport): string {
  const lines = [
    `${report.app}: ${report.ok ? 'ok' : 'FAILED'} (${report.outcome}${report.endedIn ? ` in ${report.endedIn}` : ''}) in ${report.seconds}s${report.party ? ` as ${report.party}` : ''}`,
  ];
  if (report.fatal) {
    lines.push(`  ${report.fatal}`);
  }
  for (const page of report.pages) {
    const wrong = page.components.filter((component) => component.ok === false);
    lines.push(
      `  ${wrong.length || page.problems.length || !page.move.ok ? '✗' : '·'} ${page.label ?? page.page}`,
    );
    for (const event of page.filled) {
      const changes = [
        ...event.appeared.map((ref) => `+${ref.label ?? ref.id}`),
        ...event.disappeared.map((ref) => `-${ref.label ?? ref.id}`),
      ];
      lines.push(
        `      ${event.label ?? event.field} = ${event.error ? `(${event.error})` : event.via === 'api' ? `${shortValue(Object.values(event.values ?? {}).join(' / '))} (API)` : shortValue(event.value)}${changes.length ? `  ${changes.join(' ')}` : ''}`,
      );
    }
    lines.push(
      ...wrong.map((component) => `      ${component.id} should be ${component.expected}`),
    );
    lines.push(...page.problems.map((problem) => `      ${problem}`));
    lines.push(
      `      → ${page.move.action}${page.move.ok ? ` to ${page.move.to ?? '?'}` : `: ${page.move.messages?.join(' / ') ?? page.move.error ?? 'failed'}`}`,
    );
  }
  return lines.join('\n');
}

async function smoke(
  appDirs: string[],
  values: {
    fill?: boolean;
    parallel?: string;
    json?: string;
    screenshots?: string;
    localtest?: string;
    timeout?: string;
    headed?: boolean;
  },
) {
  const browser = await chromium.launch({ headless: !values.headed });
  const started = Date.now();
  const options = sessionOptions(values);
  const reports = await inParallel<string, SmokeReport | FillReport>(
    appDirs.map((dir) => resolve(dir)),
    Number(values.parallel ?? DEFAULT_PARALLEL),
    (dir) => {
      const evidence = values.screenshots
        ? { screenshotDir: join(resolve(values.screenshots), basename(dir)) }
        : undefined;
      return values.fill
        ? runFillThrough(browser, dir, options, evidence)
        : runSmoke(browser, dir, options, evidence);
    },
  );
  await browser.close();
  const seconds = Math.round((Date.now() - started) / 100) / 10;
  console.log(
    reports
      .map((report) => ('kind' in report ? describeFill(report) : describeReport(report)))
      .join('\n\n'),
  );
  console.log(
    `\n${reports.filter((report) => report.ok).length} of ${reports.length} apps passed in ${seconds}s`,
  );
  if (values.json) {
    writeFileSync(values.json, JSON.stringify({ seconds, reports }, null, 2));
  }
  return reports.every((report) => report.ok);
}

function testFiles(appDir: string, files: string[]): string[] {
  if (files.length > 0) {
    return files.map((file) => resolve(file));
  }
  const folder = join(appDir, TESTS_FOLDER);
  if (!existsSync(folder)) {
    throw new Error(
      `${appDir} has no ${TESTS_FOLDER} folder. Put the tests there, or name the files.`,
    );
  }
  return readdirSync(folder)
    .filter((file) => file.endsWith('.json'))
    .sort()
    .map((file) => join(folder, file));
}

function describeResult(result: ScenarioResult): string {
  const lines = [`${result.ok ? '✓' : '✗'} ${result.name} (${result.seconds.toFixed(1)}s)`];
  lines.push(...failureLines(result).map((line) => `    ${line.replaceAll('\n', '\n      ')}`));
  const problems = result.steps.flatMap((step) =>
    step.problems.map((p) => `step ${step.step + 1}: ${p}`),
  );
  lines.push(...problems.map((line) => `    · ${line}`));
  return lines.join('\n');
}

async function run(
  appDir: string,
  files: string[],
  values: { json?: string; localtest?: string; timeout?: string; headed?: boolean },
) {
  const map = appMap(appDir);
  const scenarios: Scenario[] = testFiles(appDir, files).map((file) =>
    parseScenario(JSON.parse(readFileSync(file, 'utf8')), file, basename(file, '.json')),
  );
  const browser = await chromium.launch({ headless: !values.headed });
  const options = sessionOptions(values);
  const results: ScenarioResult[] = [];
  for (const scenario of scenarios) {
    const context = await browser.newContext();
    const result = await runScenario(
      new AppSession(await context.newPage(), map, options),
      scenario,
    );
    await context.close();
    console.log(describeResult(result));
    results.push(result);
  }
  await browser.close();
  console.log(
    `\n${results.filter((result) => result.ok).length} of ${results.length} tests passed`,
  );
  if (values.json) {
    writeFileSync(values.json, JSON.stringify({ app: map.id, results }, null, 2));
  }
  return results.every((result) => result.ok);
}

function sessionOptions(values: { localtest?: string; timeout?: string }): SessionOptions {
  const timeout = values.timeout === undefined ? undefined : Number(values.timeout) * 1000;
  if (timeout !== undefined && !(timeout > 0)) {
    throw new Error(`--timeout takes a number of seconds, not ${values.timeout}`);
  }
  return { localtestUrl: values.localtest ?? DEFAULT_LOCALTEST_URL, timeout };
}

async function main(): Promise<boolean> {
  const { positionals, values } = parseArgs({
    allowPositionals: true,
    options: {
      json: { type: 'string' },
      screenshots: { type: 'string' },
      fill: { type: 'boolean' },
      parallel: { type: 'string' },
      localtest: { type: 'string' },
      timeout: { type: 'string' },
      headed: { type: 'boolean' },
    },
    strict: false,
  });
  const [command, ...appDirs] = positionals;
  if (command === 'map' && appDirs.length === 1) {
    const map = appMap(resolve(appDirs[0]));
    console.log('json' in values ? JSON.stringify(mapAsJson(map), null, 2) : appMapToMarkdown(map));
    return true;
  }
  if (command === 'run' && appDirs.length > 0) {
    const [appDir, ...files] = appDirs;
    return run(resolve(appDir), files, values as Parameters<typeof run>[2]);
  }
  if (command === 'smoke' && appDirs.length > 0) {
    return smoke(appDirs, values as Parameters<typeof smoke>[1]);
  }
  console.error(usage);
  return false;
}

try {
  process.exitCode = (await main()) ? 0 : 1;
} catch (error) {
  console.error(error instanceof Error ? error.message : String(error));
  process.exitCode = 1;
}
