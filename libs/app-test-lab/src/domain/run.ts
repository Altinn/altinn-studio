import { type FailureCategory, type ResultStatus, isFinal } from './results.ts';

export type RunStatus = 'queued' | 'running' | 'finished' | 'cancelled' | 'aborted';

/** Only the smoke test so far. */
export type TestLevel = 'smoke';

export type StatusCounts = Record<ResultStatus, number>;

export interface Run {
  id: number;
  /** What the person chose to run, in words. */
  selection: string;
  level: TestLevel;
  concurrency: number;
  status: RunStatus;
  createdAt: string;
  startedAt?: string;
  finishedAt?: string;
  total: number;
  counts: StatusCounts;
}

export interface AppResult {
  id: number;
  runId: number;
  appId: string;
  appDir: string;
  status: ResultStatus;
  category?: FailureCategory;
  reason?: string;
  pagesClean?: number;
  pagesChecked?: number;
  seconds?: number;
  startedAt?: string;
  finishedAt?: string;
}

const NO_RESULTS: StatusCounts = {
  queued: 0,
  building: 0,
  starting: 0,
  testing: 0,
  passed: 0,
  failed: 0,
  skipped: 0,
  cancelled: 0,
};

export function statusCounts(
  groups: readonly { status: ResultStatus; apps: number }[],
): StatusCounts {
  const counts = { ...NO_RESULTS };
  for (const { status, apps } of groups) {
    counts[status] += apps;
  }
  return counts;
}

export const doneCount = (counts: StatusCounts): number =>
  (Object.keys(counts) as ResultStatus[])
    .filter(isFinal)
    .reduce((sum, status) => sum + counts[status], 0);

export const isActive = (run: Pick<Run, 'status'>): boolean =>
  run.status === 'queued' || run.status === 'running';

const BYTES_PER_GIGABYTE = 1024 ** 3;
/** A running app and its browser context take about this much memory. */
const GIGABYTES_PER_APP = 1.5;

/** How many apps to run at once: one per two cores, as long as memory allows. */
export function defaultConcurrency(cores: number, memoryBytes: number): number {
  const byCores = Math.floor(cores / 2);
  const byMemory = Math.floor(memoryBytes / BYTES_PER_GIGABYTE / GIGABYTES_PER_APP);
  return Math.max(1, Math.min(byCores, byMemory));
}

/** How many apps to build at once. `dotnet build` uses several cores of its own. */
export const defaultBuildConcurrency = (cores: number): number =>
  Math.max(1, Math.floor(cores / 4));
