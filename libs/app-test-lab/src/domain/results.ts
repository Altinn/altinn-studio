import type { SmokeReport } from '@altinn-studio/app-test';

export type PendingStatus = 'queued' | 'building' | 'starting' | 'testing';
export type FinalStatus = 'passed' | 'failed' | 'skipped' | 'cancelled';
export type ResultStatus = PendingStatus | FinalStatus;

export type FailureCategory =
  'build' | 'start' | 'access' | 'page-error' | 'oracle-mismatch' | 'infrastructure';

export type FindingKind = 'mismatch' | 'page-problem' | 'explained-mismatch' | 'app-defect';

export interface Finding {
  kind: FindingKind;
  page?: string;
  message: string;
}

/** How one app did in one run, once it is done. */
export interface Outcome {
  status: FinalStatus;
  category?: FailureCategory;
  reason?: string;
  /** Output of the step that failed, such as the build log. */
  detail?: string;
  pagesClean?: number;
  pagesChecked?: number;
  findings: Finding[];
  report?: SmokeReport;
}

const FINAL_STATUSES: readonly ResultStatus[] = ['passed', 'failed', 'skipped', 'cancelled'];

export const isFinal = (status: ResultStatus): status is FinalStatus =>
  FINAL_STATUSES.includes(status);

type PageResult = SmokeReport['pages'][number];

const ACCESS_DENIED = /\b40[13]\b|No localtest user can act/;
const LOCALTEST_FAILED = /^localtest /;
const SERVER_ERROR = /\b5\d\d\b/;

function categoryOfFatal(fatal: string): FailureCategory {
  if (ACCESS_DENIED.test(fatal)) {
    return 'access';
  }
  if (SERVER_ERROR.test(fatal) && !LOCALTEST_FAILED.test(fatal)) {
    return 'page-error';
  }
  return 'infrastructure';
}

const checkedPages = (report: SmokeReport) =>
  report.pages.filter((page) => page.status === 'checked');

const isClean = (page: PageResult) => page.mismatches.length === 0 && page.problems.length === 0;

export function findingsOf(report: SmokeReport): Finding[] {
  const onPage = (kind: FindingKind, page: string) => (message: string) => ({
    kind,
    page,
    message,
  });
  return [
    ...report.pages.flatMap((page) => [
      ...page.problems.map(onPage('page-problem', page.page)),
      ...page.mismatches.map(onPage('mismatch', page.page)),
      ...page.explainedByFindings.map(onPage('explained-mismatch', page.page)),
    ]),
    ...report.findings.map((finding) => ({
      kind: 'app-defect' as const,
      page: finding.page,
      message: finding.message,
    })),
  ];
}

function failureOf(report: SmokeReport): Pick<Outcome, 'category' | 'reason'> {
  if (report.fatal) {
    return { category: categoryOfFatal(report.fatal), reason: report.fatal };
  }
  const pageWithProblem = report.pages.find((page) => page.problems.length > 0);
  if (pageWithProblem) {
    return {
      category: 'page-error',
      reason: `${pageWithProblem.page}: ${pageWithProblem.problems[0]}`,
    };
  }
  const pageWithMismatch = report.pages.find((page) => page.mismatches.length > 0);
  return {
    category: 'oracle-mismatch',
    reason: pageWithMismatch && `${pageWithMismatch.page}: ${pageWithMismatch.mismatches[0]}`,
  };
}

/** Sorts a smoke report into passed, or failed with the category that says who looks into it. */
export function classifySmokeReport(report: SmokeReport): Outcome {
  const pages = checkedPages(report);
  return {
    status: report.ok ? 'passed' : 'failed',
    ...(report.ok ? {} : failureOf(report)),
    pagesClean: pages.filter(isClean).length,
    pagesChecked: pages.length,
    findings: findingsOf(report),
    report,
  };
}

export const failedStep = (
  category: FailureCategory,
  reason: string,
  detail?: string,
): Outcome => ({ status: 'failed', category, reason, detail, findings: [] });

export const notRunnableHere = (reason: string): Outcome => ({
  status: 'skipped',
  reason,
  findings: [],
});

export const cancelled = (): Outcome => ({ status: 'cancelled', findings: [] });
