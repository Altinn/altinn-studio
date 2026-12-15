import { describe, expect, it } from 'vitest';

import { DEFAULT_LOCALTEST_URL } from '../adapters/localtest.ts';
import { DEFAULT_PARALLEL, parseCommand, UsageError } from './args.ts';
import { inParallel } from './parallel.ts';

describe('parseCommand', () => {
  it('reads smoke with its flags and defaults', () => {
    expect(parseCommand(['smoke', 'a', 'b', '--fill', '--timeout', '5'])).toEqual({
      name: 'smoke',
      appDirs: ['a', 'b'],
      fill: true,
      parallel: DEFAULT_PARALLEL,
      json: undefined,
      screenshots: undefined,
      options: { localtestUrl: DEFAULT_LOCALTEST_URL, timeout: 5000, headed: false },
    });
  });

  it.each(['0', '-1', 'abc', '1.5'])('refuses --parallel %s instead of running no app', (value) => {
    expect(() => parseCommand(['smoke', 'app', '--parallel', value])).toThrow(UsageError);
  });

  it('refuses a misspelt flag instead of reading its value as an app folder', () => {
    expect(() => parseCommand(['smoke', 'app', '--paralel', '2'])).toThrow(UsageError);
  });

  it('refuses a flag that belongs to another command', () => {
    expect(() => parseCommand(['run', 'app', '--fill'])).toThrow(UsageError);
  });

  it('refuses a file after map --json, which writes to stdout', () => {
    expect(() => parseCommand(['map', 'app', '--json', 'out.json'])).toThrow(UsageError);
    expect(parseCommand(['map', 'app', '--json'])).toEqual({
      name: 'map',
      appDir: 'app',
      json: true,
    });
  });

  it('takes localtest from the flag, then APP_TEST_LOCALTEST_URL, then the default', () => {
    const env = { APP_TEST_LOCALTEST_URL: 'http://env:8000' };
    const url = (argv: string[]) => {
      const command = parseCommand(argv, env);
      return command.name === 'run' ? command.options.localtestUrl : undefined;
    };
    expect(url(['run', 'app', '--localtest', 'http://flag:8000'])).toBe('http://flag:8000');
    expect(url(['run', 'app'])).toBe('http://env:8000');
  });

  it('gives help and the version', () => {
    expect(parseCommand(['smoke', '--help'])).toEqual({ name: 'help' });
    expect(parseCommand(['--version'])).toEqual({ name: 'version' });
  });

  it('refuses no command, an unknown command and missing app folders', () => {
    for (const argv of [[], ['check', 'app'], ['run'], ['smoke'], ['map', 'a', 'b']]) {
      expect(() => parseCommand(argv)).toThrow(UsageError);
    }
  });
});

describe('inParallel', () => {
  it('runs every item, at most limit at a time, and keeps their order', async () => {
    let running = 0;
    let most = 0;
    const results = await inParallel([30, 10, 20, 0], 2, async (wait) => {
      most = Math.max(most, ++running);
      await new Promise((resolve) => setTimeout(resolve, wait));
      running--;
      return wait;
    });
    expect(results).toEqual([30, 10, 20, 0]);
    expect(most).toBe(2);
  });

  it('refuses a limit that would run nothing', async () => {
    await expect(inParallel([1], 0, async (item) => item)).rejects.toThrow();
    await expect(inParallel([1], Number.NaN, async (item) => item)).rejects.toThrow();
  });
});
