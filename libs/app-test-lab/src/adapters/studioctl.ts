import type { AppRunner, Environment } from '../application/ports.ts';
import { runProcess, stepResult } from './process.ts';

const STUDIOCTL = 'studioctl';
/** Apps start slower when several start at once, so this waits longer than studioctl's own default. */
const STARTUP_TIMEOUT = '120s';
const ENVIRONMENT_STATUS_TTL_MS = 5000;

async function studioctlJson<T>(args: readonly string[]): Promise<T | undefined> {
  const { exitCode, stdout } = await runProcess(STUDIOCTL, args);
  if (exitCode !== 0) {
    return undefined;
  }
  try {
    return JSON.parse(stdout) as T;
  } catch {
    return undefined;
  }
}

export const studioctlRunner: AppRunner = {
  async runningAppIds() {
    const listing = await studioctlJson<{ apps?: { appId: string }[] }>(['app', 'ps', '--json']);
    return new Set(listing?.apps?.map((app) => app.appId));
  },
  async start(app) {
    const result = await runProcess(STUDIOCTL, [
      'run',
      '-p',
      app.dir,
      '--skip-build',
      '--detach',
      '--json',
      '--startup-timeout',
      STARTUP_TIMEOUT,
    ]);
    return stepResult(result, (line) => /error|fail|timed out/i.test(line));
  },
  async stop(app) {
    await runProcess(STUDIOCTL, ['stop', '-p', app.dir]);
  },
};

/** Asks studioctl whether localtest runs, at most once every few seconds. */
export function studioctlEnvironment(): Environment {
  let checkedAt = 0;
  let up = false;
  return {
    async isUp() {
      if (Date.now() - checkedAt > ENVIRONMENT_STATUS_TTL_MS) {
        const status = await studioctlJson<{ running?: boolean }>(['env', 'status', '--json']);
        up = status?.running === true;
        checkedAt = Date.now();
      }
      return up;
    },
  };
}
