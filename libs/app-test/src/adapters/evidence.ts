import { mkdirSync } from 'node:fs';
import { join } from 'node:path';

import type { Page } from '@playwright/test';

import type { Failure } from '../domain/scenario.ts';
import { appFrontend } from './app-frontend.ts';

/** Where a test saves a screenshot of each page it checks. */
export interface Evidence {
  screenshotDir: string;
}

const OK_OUTLINE = '3px solid #1f9d5c';
const MISMATCH_OUTLINE = '3px solid #c9302c';

/**
 * Outlines what a check found on the page: green around a component shown as expected, red around one shown against
 * the oracle. A component missing against the oracle is not on the page to outline; the report lists it.
 */
async function outlineChecked(
  page: Page,
  failures: Failure[],
  expected: Record<string, boolean>,
  selectorOf: (renderedId: string) => string,
) {
  const failed = new Set(failures.map((failure) => failure.component));
  const outlines = Object.entries(expected)
    .filter(([id, shown]) => (shown ? !failed.has(id) : failed.has(id)))
    .map(([id, shown]) => ({
      selector: selectorOf(id),
      outline: shown ? OK_OUTLINE : MISMATCH_OUTLINE,
    }));
  await page.evaluate((items) => {
    for (const { selector, outline } of items) {
      for (const element of document.querySelectorAll<HTMLElement>(selector)) {
        element.style.outline = outline;
        element.style.outlineOffset = '2px';
      }
    }
  }, outlines);
}

/** Outlines what was checked and saves a screenshot of the whole page. Returns the file name. */
export async function screenshotChecked(
  page: Page,
  evidence: Evidence,
  name: string,
  failures: Failure[],
  expected: Record<string, boolean>,
  selectorOf: (renderedId: string) => string = appFrontend.component,
): Promise<string> {
  mkdirSync(evidence.screenshotDir, { recursive: true });
  await outlineChecked(page, failures, expected, selectorOf);
  const file = `${name.replace(/[^\w.-]+/g, '_')}.jpg`;
  await page.screenshot({
    path: join(evidence.screenshotDir, file),
    fullPage: true,
    type: 'jpeg',
    quality: 60,
  });
  return file;
}
