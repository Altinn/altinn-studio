import { join } from 'node:path';

import type { AppBuilder } from '../application/ports.ts';
import { runProcess, stepResult } from './process.ts';

const ASP_NET_RUNTIME = /^Microsoft\.AspNetCore\.App (\d+)\./;
const BUILD_ERROR = /\berror\b/i;

/** The major versions of the ASP.NET Core runtime installed here, which apps need to run. */
export async function installedDotnetVersions(): Promise<number[]> {
  const { stdout } = await runProcess('dotnet', ['--list-runtimes']);
  return stdout
    .split('\n')
    .map((line) => ASP_NET_RUNTIME.exec(line)?.[1])
    .filter((version) => version !== undefined)
    .map(Number);
}

export const dotnetBuilder: AppBuilder = {
  async build(app, signal) {
    const result = await runProcess(
      'dotnet',
      ['build', join(app.dir, 'App'), '-nologo', '-v', 'quiet', '-clp:ErrorsOnly'],
      { signal },
    );
    return stepResult(result, (line) => BUILD_ERROR.test(line));
  },
};
