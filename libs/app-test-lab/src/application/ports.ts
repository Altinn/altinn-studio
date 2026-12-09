import type { SmokeReport } from '@altinn-studio/app-test';

import type { CatalogApp } from '../domain/catalog.ts';
import type { Finding, Outcome, PendingStatus } from '../domain/results.ts';
import type { AppResult, Run, RunStatus, TestLevel } from '../domain/run.ts';

export interface StepResult {
  ok: boolean;
  /** The first line that says what went wrong. */
  summary: string;
  /** The end of the step's output. */
  output: string;
}

export interface AppBuilder {
  build(app: CatalogApp, signal: AbortSignal): Promise<StepResult>;
}

export interface AppRunner {
  /** Apps that run on localtest now, by `org/app`, whoever started them. */
  runningAppIds(): Promise<Set<string>>;
  start(app: CatalogApp): Promise<StepResult>;
  stop(app: CatalogApp): Promise<void>;
}

export interface SmokeTester {
  smoke(app: CatalogApp): Promise<SmokeReport>;
}

export interface Environment {
  /** Whether localtest is up, which every app run needs. */
  isUp(): Promise<boolean>;
}

export interface NewRun {
  selection: string;
  level: TestLevel;
  concurrency: number;
  apps: readonly CatalogApp[];
}

export interface ResultDetails {
  findings: Finding[];
  detail?: string;
  report?: SmokeReport;
}

export interface RunStore {
  createRun(run: NewRun): Run;
  setRunStatus(runId: number, status: RunStatus): void;
  setResultStatus(runId: number, appId: string, status: PendingStatus): void;
  finishResult(runId: number, appId: string, outcome: Outcome): void;
  /** Marks the runs a restart interrupted as aborted, and returns how many there were. */
  abortUnfinishedRuns(): number;
  runs(): Run[];
  run(runId: number): Run | undefined;
  results(runId: number): AppResult[];
  findingsOfRun(runId: number): Map<number, Finding[]>;
  /** Each app's latest results, newest first. */
  latestResults(perApp: number): Map<string, AppResult[]>;
  resultsOfApp(appId: string): AppResult[];
  details(resultId: number): ResultDetails;
}

export interface Ports {
  builder: AppBuilder;
  runner: AppRunner;
  tester: SmokeTester;
  environment: Environment;
  store: RunStore;
}
