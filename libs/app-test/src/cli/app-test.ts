#!/usr/bin/env node
import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { basename, join, resolve } from 'node:path';

import { chromium } from '@playwright/test';

import { appMap } from '../adapters/app-directory.ts';
import { AppSession, type SessionOptions } from '../adapters/app-session.ts';
import { type FillReport, runFillThrough } from '../adapters/fill-runner.ts';
import { runScenario, type ScenarioResult } from '../adapters/scenario-runner.ts';
import { runSmoke, type SmokeReport } from '../adapters/smoke-runner.ts';
import { appMapToMarkdown } from '../domain/app-map/markdown.ts';
import { parseScenario, type Scenario } from '../domain/scenario.ts';
import { describeFill, describeReport, describeResult, mapAsJson } from '../report/text.ts';
import { inParallel } from './parallel.ts';
import { type Command, parseCommand, type RunOptions, usage, UsageError } from './args.ts';

/** The folder in an app's repository that holds its tests written as JSON. */
const TESTS_FOLDER = 'app-test';

const EXIT = { passed: 0, failed: 1, usage: 2, couldNotRun: 3 } as const;

const sessionOptions = ({ localtestUrl, timeout }: RunOptions): SessionOptions => ({
  localtestUrl,
  timeout,
});

async function smoke(command: Extract<Command, { name: 'smoke' }>): Promise<number> {
  const browser = await chromium.launch({ headless: !command.options.headed });
  const started = Date.now();
  const options = sessionOptions(command.options);
  const reports = await inParallel<string, SmokeReport | FillReport>(
    command.appDirs.map((dir) => resolve(dir)),
    command.parallel,
    (dir) => {
      const evidence = command.screenshots
        ? { screenshotDir: join(resolve(command.screenshots), basename(dir)) }
        : undefined;
      return command.fill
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
  const passed = reports.filter((report) => report.ok).length;
  console.log(`\n${passed} of ${command.appDirs.length} apps passed in ${seconds}s`);
  if (command.json) {
    writeFileSync(command.json, JSON.stringify({ seconds, reports }, null, 2));
  }
  // Counted against the apps asked for, so that an app that left no report fails the run.
  if (passed === command.appDirs.length) {
    return EXIT.passed;
  }
  // A report's fatal can be the app's own fault, such as a process that never ends, so it counts as a failed app.
  return EXIT.failed;
}

function testFiles(appDir: string, files: string[]): string[] {
  if (files.length > 0) {
    return files.map((file) => resolve(file));
  }
  const folder = join(appDir, TESTS_FOLDER);
  if (!existsSync(folder)) {
    throw new UsageError(
      `${appDir} has no ${TESTS_FOLDER} folder. Put the tests there, or name the files.`,
    );
  }
  return readdirSync(folder)
    .filter((file) => file.endsWith('.json'))
    .sort()
    .map((file) => join(folder, file));
}

async function run(command: Extract<Command, { name: 'run' }>): Promise<boolean> {
  const appDir = resolve(command.appDir);
  const map = appMap(appDir);
  const scenarios: Scenario[] = testFiles(appDir, command.files).map((file) =>
    parseScenario(JSON.parse(readFileSync(file, 'utf8')), file, basename(file, '.json')),
  );
  const browser = await chromium.launch({ headless: !command.options.headed });
  const options = sessionOptions(command.options);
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
  const passed = results.filter((result) => result.ok).length;
  console.log(`\n${passed} of ${scenarios.length} tests passed`);
  if (command.json) {
    writeFileSync(command.json, JSON.stringify({ app: map.id, results }, null, 2));
  }
  return passed === scenarios.length;
}

function version(): string {
  const packageJson = readFileSync(new URL('../../package.json', import.meta.url), 'utf8');
  return (JSON.parse(packageJson) as { version: string }).version;
}

async function main(): Promise<number> {
  const command = parseCommand(process.argv.slice(2), process.env);
  switch (command.name) {
    case 'help':
      console.log(usage);
      return EXIT.passed;
    case 'version':
      console.log(version());
      return EXIT.passed;
    case 'map': {
      const map = appMap(resolve(command.appDir));
      console.log(command.json ? JSON.stringify(mapAsJson(map), null, 2) : appMapToMarkdown(map));
      return EXIT.passed;
    }
    case 'run':
      return (await run(command)) ? EXIT.passed : EXIT.failed;
    case 'smoke':
      return smoke(command);
  }
}

try {
  process.exitCode = await main();
} catch (error) {
  const message = error instanceof Error ? error.message : String(error);
  if (error instanceof UsageError) {
    console.error(`${message}\n\n${usage}`);
    process.exitCode = EXIT.usage;
  } else {
    console.error(message);
    process.exitCode = EXIT.couldNotRun;
  }
}
