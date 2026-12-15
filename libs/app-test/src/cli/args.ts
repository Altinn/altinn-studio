import { parseArgs, type ParseArgsOptionsConfig } from 'node:util';

import { DEFAULT_LOCALTEST_URL } from '../adapters/localtest.ts';

export const usage = `Usage:
  app-test map <appDir> [--json]
      The app's pages, components, data bindings and the rules that show or hide them.
  app-test smoke <appDir...> [--fill] [--parallel <n>] [--json <file>] [--screenshots <dir>] [--localtest <url>] [--timeout <s>] [--headed]
      Starts each app against localtest and checks every page it shows against the oracle. With --fill, fills in each
      page with values made from the options and the data model, and goes on with Next and submit to the end. With
      --screenshots, saves each checked page with what was checked outlined, in a folder per app. --timeout is how
      long to wait for a page or the app, 30 seconds by default.
  app-test run <appDir> [<test.json>...] [--json <file>] [--localtest <url>] [--timeout <s>] [--headed]
      Runs tests written as JSON against the app on localtest, by default every file in <appDir>/app-test.
  app-test --help | --version

  --localtest defaults to APP_TEST_LOCALTEST_URL, then ${DEFAULT_LOCALTEST_URL}.

Exit codes: 0 when everything passed, 1 when a test or an app failed, 2 for wrong usage, 3 when the run could not
start, such as an app folder without App/.`;

export const DEFAULT_PARALLEL = 4;

/** How a run reaches localtest, and how long it waits. */
export interface RunOptions {
  localtestUrl: string;
  /** In milliseconds. Undefined for the default. */
  timeout?: number;
  headed: boolean;
}

export type Command =
  | { name: 'help' }
  | { name: 'version' }
  | { name: 'map'; appDir: string; json: boolean }
  | { name: 'run'; appDir: string; files: string[]; json?: string; options: RunOptions }
  | {
      name: 'smoke';
      appDirs: string[];
      fill: boolean;
      parallel: number;
      json?: string;
      screenshots?: string;
      options: RunOptions;
    };

/** Wrong usage: an unknown command or flag, or a value that is not what the flag takes. Exit code 2. */
export class UsageError extends Error {}

const runFlags = {
  json: { type: 'string' },
  localtest: { type: 'string' },
  timeout: { type: 'string' },
  headed: { type: 'boolean' },
} satisfies ParseArgsOptionsConfig;

const smokeFlags = {
  ...runFlags,
  fill: { type: 'boolean' },
  parallel: { type: 'string' },
  screenshots: { type: 'string' },
} satisfies ParseArgsOptionsConfig;

function parse<T extends ParseArgsOptionsConfig>(args: string[], options: T) {
  try {
    return parseArgs({ args, options, allowPositionals: true, strict: true });
  } catch (error) {
    throw new UsageError(error instanceof Error ? error.message : String(error));
  }
}

/** A whole number of at least `min`, or a usage error that names the flag. */
function count(flag: string, value: string, min: number): number {
  const number = Number(value);
  if (!Number.isInteger(number) || number < min) {
    throw new UsageError(`--${flag} takes a whole number of at least ${min}, not ${value}`);
  }
  return number;
}

function runOptions(
  values: { localtest?: string; timeout?: string; headed?: boolean },
  env: Record<string, string | undefined>,
): RunOptions {
  return {
    localtestUrl: values.localtest ?? env.APP_TEST_LOCALTEST_URL ?? DEFAULT_LOCALTEST_URL,
    timeout: values.timeout === undefined ? undefined : count('timeout', values.timeout, 1) * 1000,
    headed: values.headed ?? false,
  };
}

/**
 * The command the arguments ask for. Every flag is checked against the command it is given to, so a misspelt flag,
 * or a value for a flag that takes none, is an error rather than an argument read as an app folder.
 */
export function parseCommand(
  argv: string[],
  env: Record<string, string | undefined> = {},
): Command {
  if (argv.includes('--help') || argv.includes('-h')) {
    return { name: 'help' };
  }
  if (argv.length === 1 && argv[0] === '--version') {
    return { name: 'version' };
  }
  const [command, ...rest] = argv;
  if (command === 'map') {
    const { positionals, values } = parse(rest, { json: { type: 'boolean' } });
    if (positionals.length !== 1) {
      throw new UsageError(`map takes one app folder, not ${positionals.length}`);
    }
    return { name: 'map', appDir: positionals[0], json: values.json ?? false };
  }
  if (command === 'run') {
    const { positionals, values } = parse(rest, runFlags);
    const [appDir, ...files] = positionals;
    if (appDir === undefined) {
      throw new UsageError('run takes an app folder');
    }
    return { name: 'run', appDir, files, json: values.json, options: runOptions(values, env) };
  }
  if (command === 'smoke') {
    const { positionals, values } = parse(rest, smokeFlags);
    if (positionals.length === 0) {
      throw new UsageError('smoke takes at least one app folder');
    }
    return {
      name: 'smoke',
      appDirs: positionals,
      fill: values.fill ?? false,
      parallel:
        values.parallel === undefined ? DEFAULT_PARALLEL : count('parallel', values.parallel, 1),
      json: values.json,
      screenshots: values.screenshots,
      options: runOptions(values, env),
    };
  }
  throw new UsageError(command === undefined ? 'No command given' : `Unknown command ${command}`);
}
