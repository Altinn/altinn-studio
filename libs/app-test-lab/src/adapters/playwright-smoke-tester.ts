import { runSmoke } from '@altinn-studio/app-test';
import { type Browser, chromium } from '@playwright/test';

import type { SmokeTester } from '../application/ports.ts';

/** A smoke test that takes longer than this has hung, on the app or on localtest. */
const SMOKE_TIMEOUT_MS = 5 * 60 * 1000;

function failAfter(milliseconds: number): { promise: Promise<never>; clear: () => void } {
  let timer: NodeJS.Timeout | undefined;
  const promise = new Promise<never>((_, reject) => {
    timer = setTimeout(
      () => reject(new Error(`The smoke test timed out after ${milliseconds / 1000} s`)),
      milliseconds,
    );
  });
  return { promise, clear: () => clearTimeout(timer) };
}

/** Runs the library's smoke test in one shared browser, with a browser context per app. */
export class PlaywrightSmokeTester implements SmokeTester {
  readonly #localtestUrl: string;
  #browser?: Promise<Browser>;

  constructor(localtestUrl: string) {
    this.#localtestUrl = localtestUrl;
  }

  async smoke(app: Parameters<SmokeTester['smoke']>[0]) {
    const browser = await this.#launched();
    const timeout = failAfter(SMOKE_TIMEOUT_MS);
    try {
      return await Promise.race([
        runSmoke(browser, app.dir, { localtestUrl: this.#localtestUrl }),
        timeout.promise,
      ]);
    } finally {
      timeout.clear();
    }
  }

  async close() {
    await (await this.#browser)?.close();
  }

  #launched(): Promise<Browser> {
    this.#browser ??= chromium.launch();
    return this.#browser;
  }
}
