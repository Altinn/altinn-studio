import { describe, expect, it } from 'vitest';

import type { SmokeReport } from '../adapters/smoke-runner.ts';
import { describeReport } from './text.ts';

const page = {
  components: [],
  explainedByFindings: [],
  problems: [],
  mismatches: [],
  checked: 0,
  undecided: 0,
};

describe('describeReport', () => {
  it('lists each page with what was checked, the mismatches under it, and the app findings last', () => {
    const report: SmokeReport = {
      app: 'ttd/app',
      appDir: '/apps/app',
      ok: false,
      seconds: 12.5,
      party: 'person 512345',
      instance: '512345/abc',
      findings: [
        { layoutSet: 'form', message: 'summary-x refers to page old, which does not exist' },
      ],
      pages: [
        { ...page, page: 'intro', status: 'checked', checked: 3 },
        {
          ...page,
          page: 'details',
          status: 'checked',
          checked: 9,
          undecided: 1,
          mismatches: ['group-0-input should be shown'],
          explainedByFindings: ['summary-x should be hidden'],
        },
        { ...page, page: 'extra', status: 'hidden' },
      ],
    };
    expect(describeReport(report)).toBe(
      [
        'ttd/app: FAILED in 12.5s as person 512345, instance 512345/abc',
        '  · intro: 3 checked, 0 undecided',
        '  ✗ details: 9 checked, 1 undecided',
        '      group-0-input should be shown',
        '      summary-x should be hidden, explained by an app finding',
        '  · extra: not opened: hidden',
        '  app finding: summary-x refers to page old, which does not exist',
      ].join('\n'),
    );
  });

  it('says when the app could not run at all', () => {
    const report: SmokeReport = {
      app: 'ttd/app',
      appDir: '/apps/app',
      ok: false,
      seconds: 1,
      findings: [],
      pages: [],
      fatal: 'localtest did not answer',
    };
    expect(describeReport(report)).toBe('ttd/app: FAILED TO RUN in 1s\n  localtest did not answer');
  });
});
