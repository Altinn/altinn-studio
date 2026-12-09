import type { SmokeReport } from '@altinn-studio/app-test';
import { describe, expect, it } from 'vitest';

import { classifySmokeReport } from './results.ts';

type PageResult = SmokeReport['pages'][number];

const page = (name: string, result: Partial<PageResult> = {}): PageResult => ({
  page: name,
  status: 'checked',
  checked: 3,
  undecided: 0,
  mismatches: [],
  explainedByFindings: [],
  problems: [],
  ...result,
});

const report = (result: Partial<SmokeReport>): SmokeReport => ({
  app: 'ttd/an-app',
  appDir: '/apps/an-app',
  ok: false,
  seconds: 4,
  pages: [],
  findings: [],
  ...result,
});

describe('classifySmokeReport', () => {
  it('passes a clean report and counts the pages it checked', () => {
    const outcome = classifySmokeReport(
      report({ ok: true, pages: [page('one'), page('two'), page('hidden', { status: 'hidden' })] }),
    );
    expect(outcome).toMatchObject({ status: 'passed', pagesClean: 2, pagesChecked: 2 });
    expect(outcome.category).toBeUndefined();
  });

  it.each([
    ['localtest refused to log in user 12345 for party 500: 403', 'access'],
    ['No localtest user can act for a party with a role the policy of ttd/an-app names', 'access'],
    ['localtest refused to log in user 1337 for party 500000: 500', 'infrastructure'],
    ['The app did not create an instance: 500 Internal Server Error', 'page-error'],
    ['Timed out waiting for the app to save', 'infrastructure'],
  ])('sorts the fatal error "%s" as %s', (fatal, category) => {
    expect(classifySmokeReport(report({ fatal }))).toMatchObject({
      status: 'failed',
      category,
      reason: fatal,
    });
  });

  it('takes console errors and 5xx responses before oracle mismatches', () => {
    const outcome = classifySmokeReport(
      report({
        pages: [
          page('one', { mismatches: ['name (Input) should be shown'] }),
          page('two', { problems: ['500 http://local.altinn.cloud/ttd/an-app/api'] }),
        ],
      }),
    );
    expect(outcome).toMatchObject({
      category: 'page-error',
      reason: 'two: 500 http://local.altinn.cloud/ttd/an-app/api',
      pagesClean: 0,
    });
  });

  it('sorts a mismatch with the oracle as an app finding, and keeps every finding', () => {
    const outcome = classifySmokeReport(
      report({
        pages: [
          page('one', {
            mismatches: ['name (Input) should be shown'],
            explainedByFindings: ['summary (Summary) should be shown'],
          }),
        ],
        findings: [{ layoutSet: 'form', page: 'one', message: 'summary refers to a missing page' }],
      }),
    );
    expect(outcome.category).toBe('oracle-mismatch');
    expect(outcome.findings).toEqual([
      { kind: 'mismatch', page: 'one', message: 'name (Input) should be shown' },
      { kind: 'explained-mismatch', page: 'one', message: 'summary (Summary) should be shown' },
      { kind: 'app-defect', page: 'one', message: 'summary refers to a missing page' },
    ]);
  });
});
