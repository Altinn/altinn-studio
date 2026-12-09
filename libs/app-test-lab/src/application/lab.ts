import type { CatalogApp } from '../domain/catalog.ts';
import {
  type AppStanding,
  FLAKY_WINDOW,
  type HealthCounts,
  type OrgStanding,
  countHealth,
  healthOf,
  standingOf,
  standingsByOrg,
} from '../domain/health.ts';
import type { Finding } from '../domain/results.ts';
import { type AppResult, type Run, isActive } from '../domain/run.ts';
import { type Selection, describeSelection, selectApps } from '../domain/selection.ts';
import type { Ports, ResultDetails } from './ports.ts';
import { type LabEvent, RunQueue } from './run-queue.ts';

export type { LabEvent };

export class LabError extends Error {
  readonly reason: 'environment-down' | 'nothing-selected' | 'not-found';

  constructor(reason: LabError['reason'], message: string) {
    super(message);
    this.reason = reason;
  }
}

export interface Overview {
  apps: number;
  orgs: number;
  environmentUp: boolean;
  defaultConcurrency: number;
  counts: HealthCounts;
  byOrg: OrgStanding[];
  activeRun?: Run;
  lastRun?: Run;
}

export interface RunReport {
  run: Run;
  results: (AppResult & { findings: Finding[] })[];
}

export interface AppReport {
  standing: AppStanding;
  history: AppResult[];
  latestDetails?: ResultDetails;
}

export interface LabSettings {
  defaultConcurrency: number;
  buildConcurrency: number;
}

/** What the lab does: start and cancel runs, and say how the apps stand. */
export class Lab {
  readonly #catalog: readonly CatalogApp[];
  readonly #ports: Ports;
  readonly #settings: LabSettings;
  readonly #queue: RunQueue;
  readonly #listeners = new Set<(event: LabEvent) => void>();

  constructor(catalog: readonly CatalogApp[], ports: Ports, settings: LabSettings) {
    this.#catalog = catalog;
    this.#ports = ports;
    this.#settings = settings;
    this.#queue = new RunQueue(ports, settings.buildConcurrency, (event) =>
      this.#listeners.forEach((listener) => listener(event)),
    );
    ports.store.abortUnfinishedRuns();
  }

  subscribe(listener: (event: LabEvent) => void): () => void {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  async startRun(selection: Selection, concurrency?: number): Promise<Run> {
    if (!(await this.#ports.environment.isUp())) {
      throw new LabError(
        'environment-down',
        'localtest kjører ikke. Start det med «studioctl env up» og prøv igjen.',
      );
    }
    const latest = this.#ports.store.latestResults(FLAKY_WINDOW);
    const apps = selectApps(
      this.#catalog,
      (app) => healthOf(app, latest.get(app.id) ?? []),
      selection,
    );
    if (apps.length === 0) {
      throw new LabError('nothing-selected', 'Ingen apper passer til valget.');
    }
    const run = this.#ports.store.createRun({
      selection: describeSelection(selection),
      level: 'smoke',
      concurrency: concurrency ?? this.#settings.defaultConcurrency,
      apps,
    });
    this.#queue.enqueue(run, apps);
    return run;
  }

  cancelRun(runId: number) {
    if (!this.#queue.cancel(runId)) {
      throw new LabError('not-found', `Kjøring ${runId} pågår ikke.`);
    }
  }

  async overview(): Promise<Overview> {
    const standings = this.standings();
    const runs = this.#ports.store.runs();
    return {
      apps: this.#catalog.length,
      orgs: new Set(this.#catalog.map((app) => app.org)).size,
      environmentUp: await this.#ports.environment.isUp(),
      defaultConcurrency: this.#settings.defaultConcurrency,
      counts: countHealth(standings),
      byOrg: standingsByOrg(standings),
      activeRun: runs.find(isActive),
      lastRun: runs.find((run) => !isActive(run)),
    };
  }

  standings(): AppStanding[] {
    const latest = this.#ports.store.latestResults(FLAKY_WINDOW);
    return this.#catalog.map((app) => standingOf(app, latest.get(app.id) ?? []));
  }

  app(appId: string): AppReport {
    const app = this.#appById(appId);
    if (!app) {
      throw new LabError('not-found', `Fant ikke appen ${appId}.`);
    }
    const history = this.#ports.store.resultsOfApp(appId);
    const standing = standingOf(app, history);
    return {
      standing,
      history,
      latestDetails: standing.latest && this.#ports.store.details(standing.latest.id),
    };
  }

  runs(): Run[] {
    return this.#ports.store.runs();
  }

  run(runId: number): RunReport {
    const run = this.#ports.store.run(runId);
    if (!run) {
      throw new LabError('not-found', `Fant ikke kjøring ${runId}.`);
    }
    const findings = this.#ports.store.findingsOfRun(runId);
    return {
      run,
      results: this.#ports.store
        .results(runId)
        .map((result) => ({ ...result, findings: findings.get(result.id) ?? [] })),
    };
  }

  #appById(appId: string): CatalogApp | undefined {
    return this.#catalog.find((app) => app.id === appId);
  }
}
