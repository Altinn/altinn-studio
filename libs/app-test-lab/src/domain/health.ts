import type { CatalogApp } from './catalog.ts';
import type { FailureCategory, ResultStatus } from './results.ts';
import type { AppResult } from './run.ts';

export type AppHealth = 'passed' | 'failed' | 'flaky' | 'not-runnable' | 'untested';

/** An app that both passed and failed within this many of its latest tests is flaky. */
export const FLAKY_WINDOW = 3;

const isTested = (status: ResultStatus) => status === 'passed' || status === 'failed';

/** How an app stands, from its results with the newest first. */
export function healthOf(
  app: CatalogApp,
  newestFirst: readonly Pick<AppResult, 'status'>[],
): AppHealth {
  if (!app.runnable) {
    return 'not-runnable';
  }
  const latest = newestFirst
    .map((result) => result.status)
    .filter(isTested)
    .slice(0, FLAKY_WINDOW);
  if (latest.length === 0) {
    return 'untested';
  }
  if (latest.includes('passed') && latest.includes('failed')) {
    return 'flaky';
  }
  return latest[0] as 'passed' | 'failed';
}

export interface AppStanding {
  app: CatalogApp;
  health: AppHealth;
  /** The newest result that tested the app, or said why it could not. */
  latest?: AppResult;
}

export function standingOf(app: CatalogApp, newestFirst: readonly AppResult[]): AppStanding {
  return {
    app,
    health: healthOf(app, newestFirst),
    latest: newestFirst.find((result) => isTested(result.status) || result.status === 'skipped'),
  };
}

export type HealthCounts = Record<AppHealth, number>;

const NO_APPS: HealthCounts = { passed: 0, failed: 0, flaky: 0, 'not-runnable': 0, untested: 0 };

export function countHealth(standings: readonly AppStanding[]): HealthCounts {
  const counts = { ...NO_APPS };
  for (const standing of standings) {
    counts[standing.health] += 1;
  }
  return counts;
}

export interface OrgStanding {
  org: string;
  apps: number;
  counts: HealthCounts;
}

/** Service owners with the most failing apps first. */
export function standingsByOrg(standings: readonly AppStanding[]): OrgStanding[] {
  const byOrg = Map.groupBy(standings, (standing) => standing.app.org);
  return [...byOrg.entries()]
    .map(([org, apps]) => ({ org, apps: apps.length, counts: countHealth(apps) }))
    .sort((a, b) => b.counts.failed - a.counts.failed || a.org.localeCompare(b.org));
}

export interface CategoryCount {
  category: FailureCategory;
  apps: number;
}

/** Failing apps by why their latest test failed, the most common reason first. */
export function failuresByCategory(standings: readonly AppStanding[]): CategoryCount[] {
  const failing = standings.filter(
    (standing) => standing.health === 'failed' && standing.latest?.category,
  );
  const byCategory = Map.groupBy(failing, (standing) => standing.latest!.category!);
  return [...byCategory.entries()]
    .map(([category, apps]) => ({ category, apps: apps.length }))
    .sort((a, b) => b.apps - a.apps);
}
