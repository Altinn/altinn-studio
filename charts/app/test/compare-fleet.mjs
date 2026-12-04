#!/usr/bin/env node
// Renders every app in a checkout of the deployed apps with two versions of the app chart and reports how the
// output differs. The apps' source is private, so this runs locally, not in CI.
//
// Usage: node compare-fleet.mjs --apps <dir> --environment <env> --base <chart> [--head <chart>]
//          [--base-pipeline <deploy-app.yaml>] [--ignore-chart-label] [--out <dir>]
//   --apps         a folder with apps/<org>/<app>/deployment, such as altinn-apps/prod
//   --environment  the APP_ENVIRONMENT the apps deploy to, such as production or tt02
//   --base         the chart to compare against, as a folder or a .tgz, such as the released 3.13.0
//   --head         the chart to compare, this folder by default
//   --base-pipeline the deploy-app.yaml that builds the base's values, the current one by default
//   --ignore-chart-label  ignore the chart version in the `chart` label, which every release changes
//   --out          writes each app's diff into this folder
import { spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { parseArgs } from 'node:util';
import { buildHelmRelease, chartDir, deployPipeline, renderHelmRelease } from './render.mjs';

const { values: args } = parseArgs({
  options: {
    apps: { type: 'string' },
    environment: { type: 'string' },
    base: { type: 'string' },
    head: { type: 'string', default: chartDir },
    'base-pipeline': { type: 'string', default: deployPipeline },
    'head-pipeline': { type: 'string', default: deployPipeline },
    'ignore-chart-label': { type: 'boolean', default: false },
    out: { type: 'string' },
  },
});
for (const required of ['apps', 'environment', 'base']) {
  if (!args[required]) throw new Error(`--${required} is required`);
}

const normalize = (text) =>
  args['ignore-chart-label'] ? text.replace(/^(\s*chart: deployment-).*$/gm, '$1<version>') : text;

function render(appDir, org, app, chart, pipeline) {
  try {
    const helmRelease = buildHelmRelease({
      appDir,
      org,
      app,
      environment: args.environment,
      pipeline,
    });
    return { output: normalize(renderHelmRelease(helmRelease, chart)) };
  } catch (error) {
    return {
      error: String(error.stderr || error.message)
        .trim()
        .split('\n')
        .slice(0, 3)
        .join(' '),
    };
  }
}

function diff(base, head) {
  const dir = mkdtempSync(join(tmpdir(), 'app-chart-diff-'));
  try {
    writeFileSync(join(dir, 'base.yaml'), base);
    writeFileSync(join(dir, 'head.yaml'), head);
    return spawnSync('diff', ['-u', 'base.yaml', 'head.yaml'], { cwd: dir, encoding: 'utf8' })
      .stdout;
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

// A diff with the app's own names replaced, so that apps with the same change fall into one group.
function signature(text, org, app) {
  const escape = (name) => name.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const word = (name) => new RegExp(`(?<![A-Za-z0-9])${escape(name)}(?![A-Za-z0-9])`, 'g');
  const release = `${org}-${app}`.toLowerCase();
  return text
    .split('\n')
    .filter((line) => /^[+-]/.test(line) && !/^(\+\+\+|---) /.test(line))
    .map((line) =>
      line.replaceAll(release, '<release>').replace(word(org), '<org>').replace(word(app), '<app>'),
    )
    .join('\n');
}

const appsRoot = join(args.apps, 'apps');
const groups = new Map();
const failures = [];
let total = 0;
let identical = 0;
for (const org of readdirSync(appsRoot).sort()) {
  for (const app of readdirSync(join(appsRoot, org)).sort()) {
    const appDir = join(appsRoot, org, app);
    if (!statSync(appDir).isDirectory()) continue;
    total++;
    const base = render(appDir, org, app, args.base, args['base-pipeline']);
    const head = render(appDir, org, app, args.head, args['head-pipeline']);
    if (base.error || head.error) {
      failures.push({ app: `${org}/${app}`, base: base.error, head: head.error });
      continue;
    }
    if (base.output === head.output) {
      identical++;
      continue;
    }
    const patch = diff(base.output, head.output);
    if (args.out) {
      mkdirSync(join(args.out, org), { recursive: true });
      writeFileSync(join(args.out, org, `${app}.diff`), patch);
    }
    const key = signature(patch, org, app);
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(`${org}/${app}`);
  }
}

console.log(
  `${args.environment}: ${total} apps, ${identical} render identically, ` +
    `${total - identical - failures.length} differ, ${failures.length} fail to render`,
);
for (const failure of failures) {
  console.log(
    `\nFails: ${failure.app}\n  base: ${failure.base ?? 'ok'}\n  head: ${failure.head ?? 'ok'}`,
  );
}
const sorted = [...groups.entries()].sort((a, b) => b[1].length - a[1].length);
sorted.forEach(([key, apps], index) => {
  console.log(
    `\nDifference ${index + 1}: ${apps.length} apps, such as ${apps.slice(0, 3).join(', ')}`,
  );
  console.log(key);
});
process.exitCode = failures.length > 0 ? 1 : 0;
