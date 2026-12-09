import type { CatalogApp } from '../domain/catalog.ts';
import { cancelled } from '../domain/results.ts';
import type { Run } from '../domain/run.ts';
import { testApp } from './app-pipeline.ts';
import type { Ports } from './ports.ts';
import { Slots } from './slots.ts';

export type LabEvent =
  { type: 'run'; runId: number } | { type: 'result'; runId: number; appId: string };

interface QueuedRun {
  run: Run;
  apps: readonly CatalogApp[];
  controller: AbortController;
}

/** Runs one run at a time, in the order they were created, and the apps of a run concurrently. */
export class RunQueue {
  readonly #ports: Ports;
  readonly #buildConcurrency: number;
  readonly #notify: (event: LabEvent) => void;
  readonly #queue: QueuedRun[] = [];
  #current?: QueuedRun;

  constructor(ports: Ports, buildConcurrency: number, notify: (event: LabEvent) => void) {
    this.#ports = ports;
    this.#buildConcurrency = buildConcurrency;
    this.#notify = notify;
  }

  enqueue(run: Run, apps: readonly CatalogApp[]) {
    this.#queue.push({ run, apps, controller: new AbortController() });
    if (!this.#current) {
      void this.#drain();
    }
  }

  /** Stops a run: apps not yet started are cancelled, and apps under test finish first. */
  cancel(runId: number): boolean {
    const queued = [this.#current, ...this.#queue].find((entry) => entry?.run.id === runId);
    queued?.controller.abort();
    return queued !== undefined;
  }

  async #drain() {
    for (let next = this.#queue.shift(); next; next = this.#queue.shift()) {
      this.#current = next;
      await this.#execute(next);
    }
    this.#current = undefined;
  }

  async #execute({ run, apps, controller }: QueuedRun) {
    const { store } = this.#ports;
    const { signal } = controller;
    this.#setRunStatus(run.id, signal.aborted ? 'cancelled' : 'running');
    const buildSlots = new Slots(this.#buildConcurrency);
    const runSlots = new Slots(run.concurrency);
    await Promise.all(
      apps.map(async (app) => {
        const outcome = signal.aborted
          ? cancelled()
          : await testApp(app, {
              ports: this.#ports,
              buildSlots,
              runSlots,
              signal,
              report: (status) => {
                store.setResultStatus(run.id, app.id, status);
                this.#notify({ type: 'result', runId: run.id, appId: app.id });
              },
            });
        store.finishResult(run.id, app.id, outcome);
        this.#notify({ type: 'result', runId: run.id, appId: app.id });
      }),
    );
    this.#setRunStatus(run.id, signal.aborted ? 'cancelled' : 'finished');
  }

  #setRunStatus(runId: number, status: Run['status']) {
    this.#ports.store.setRunStatus(runId, status);
    this.#notify({ type: 'run', runId });
  }
}
