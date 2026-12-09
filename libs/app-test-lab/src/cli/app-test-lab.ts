#!/usr/bin/env node
import { availableParallelism, homedir, totalmem } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';

import { DEFAULT_LOCALTEST_URL } from '@altinn-studio/app-test';

import { scanAppFolders } from '../adapters/app-folders.ts';
import { dotnetBuilder, installedDotnetVersions } from '../adapters/dotnet.ts';
import { startHttpServer } from '../adapters/http-server.ts';
import { PlaywrightSmokeTester } from '../adapters/playwright-smoke-tester.ts';
import { SqliteStore } from '../adapters/sqlite-store.ts';
import { studioctlEnvironment, studioctlRunner } from '../adapters/studioctl.ts';
import { Lab } from '../application/lab.ts';
import { buildCatalog } from '../domain/catalog.ts';
import { defaultBuildConcurrency, defaultConcurrency } from '../domain/run.ts';

const usage = `Usage: app-test-lab [options]

Starts a local dashboard that smoke tests many Altinn apps on localtest and keeps the history.

Options:
  --apps <dir>          Folder with one folder per app (default: ~/Documents/fetch-apps/all-apps)
  --extra <dir>         Another folder with apps, or an app folder. Can be given more than once.
  --data <dir>          Where the lab keeps its database (default: ~/.app-test-lab)
  --port <port>         Port on 127.0.0.1 (default: 4400)
  --concurrency <n>     Apps to run at once (default: from cores and memory, here ${defaultConcurrency(availableParallelism(), totalmem())})
  --localtest <url>     localtest's address (default: ${DEFAULT_LOCALTEST_URL})
  -h, --help            Show this help`;

const DEFAULT_PORT = 4400;
const UI_DIR = resolve(dirname(fileURLToPath(import.meta.url)), '../../dist/ui');

function options() {
  const { values } = parseArgs({
    options: {
      apps: { type: 'string', default: join(homedir(), 'Documents', 'fetch-apps', 'all-apps') },
      extra: { type: 'string', multiple: true, default: [] },
      data: { type: 'string', default: join(homedir(), '.app-test-lab') },
      port: { type: 'string', default: String(DEFAULT_PORT) },
      concurrency: { type: 'string' },
      localtest: { type: 'string', default: DEFAULT_LOCALTEST_URL },
      help: { type: 'boolean', short: 'h' },
    },
  });
  return values;
}

async function main() {
  const values = options();
  if (values.help) {
    console.log(usage);
    return;
  }
  const roots = [values.apps, ...values.extra].map((root) => resolve(root));
  const catalog = buildCatalog(scanAppFolders(roots), await installedDotnetVersions());
  const tester = new PlaywrightSmokeTester(values.localtest);
  const lab = new Lab(
    catalog,
    {
      builder: dotnetBuilder,
      runner: studioctlRunner,
      tester,
      environment: studioctlEnvironment(),
      store: new SqliteStore(resolve(values.data)),
    },
    {
      defaultConcurrency: values.concurrency
        ? Number(values.concurrency)
        : defaultConcurrency(availableParallelism(), totalmem()),
      buildConcurrency: defaultBuildConcurrency(availableParallelism()),
    },
  );
  const port = Number(values.port);
  const server = await startHttpServer(lab, UI_DIR, port);
  const runnable = catalog.filter((app) => app.runnable).length;
  console.log(`${catalog.length} apps, ${runnable} of them can run here, from ${roots.join(', ')}`);
  console.log(`app-test-lab: http://127.0.0.1:${port}`);

  const shutDown = () => {
    server.close();
    server.closeAllConnections();
    void tester.close().finally(() => process.exit(0));
  };
  process.once('SIGINT', shutDown);
  process.once('SIGTERM', shutDown);
}

await main();
