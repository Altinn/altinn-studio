#!/usr/bin/env node
import { writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { parseArgs } from 'node:util';

import { chromium } from '@playwright/test';

import { appMap } from '../adapters/app-directory.ts';
import { DEFAULT_LOCALTEST_URL } from '../adapters/localtest.ts';
import { runSmoke, type SmokeReport } from '../adapters/smoke-runner.ts';
import type { AppMap } from '../domain/app-map/app-map.ts';
import { appMapToMarkdown } from '../domain/app-map/markdown.ts';

const usage = `Usage:
  app-test map <appDir> [--json]
      The app's pages, components, data bindings and the rules that show or hide them.
  app-test smoke <appDir...> [--parallel <n>] [--json <file>] [--localtest <url>] [--headed]
      Starts each app against localtest and checks every page it shows against the oracle.`;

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

async function smoke(
  appDirs: string[],
  values: { parallel?: string; json?: string; localtest?: string; headed?: boolean },
) {
  const browser = await chromium.launch({ headless: !values.headed });
  const started = Date.now();
  const options = { localtestUrl: values.localtest ?? DEFAULT_LOCALTEST_URL };
  const reports = await inParallel(
    appDirs.map((dir) => resolve(dir)),
    Number(values.parallel ?? DEFAULT_PARALLEL),
    (dir) => runSmoke(browser, dir, options),
  );
  await browser.close();
  const seconds = Math.round((Date.now() - started) / 100) / 10;
  console.log(reports.map(describeReport).join('\n\n'));
  console.log(
    `\n${reports.filter((report) => report.ok).length} of ${reports.length} apps passed in ${seconds}s`,
  );
  if (values.json) {
    writeFileSync(values.json, JSON.stringify({ seconds, reports }, null, 2));
  }
  return reports.every((report) => report.ok);
}

async function main(): Promise<boolean> {
  const { positionals, values } = parseArgs({
    allowPositionals: true,
    options: {
      json: { type: 'string' },
      parallel: { type: 'string' },
      localtest: { type: 'string' },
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
  if (command === 'smoke' && appDirs.length > 0) {
    return smoke(appDirs, values as Parameters<typeof smoke>[1]);
  }
  console.error(usage);
  return false;
}

process.exitCode = (await main()) ? 0 : 1;
