import type { CatalogApp } from '../domain/catalog.ts';
import {
  type Outcome,
  type PendingStatus,
  cancelled,
  classifySmokeReport,
  failedStep,
  notRunnableHere,
} from '../domain/results.ts';
import type { Ports } from './ports.ts';
import type { Slots } from './slots.ts';

export interface PipelineContext {
  ports: Pick<Ports, 'builder' | 'runner' | 'tester'>;
  /** Builds run ahead of the apps that wait for a run slot. */
  buildSlots: Slots;
  runSlots: Slots;
  signal: AbortSignal;
  report: (status: PendingStatus) => void;
}

const messageOf = (error: unknown) =>
  error instanceof Error ? error.message.split('\n')[0] : String(error);

async function build(app: CatalogApp, context: PipelineContext): Promise<Outcome | undefined> {
  const { ports, buildSlots, signal, report } = context;
  const built = await buildSlots.use(async () => {
    if (signal.aborted) {
      return undefined;
    }
    report('building');
    return ports.builder.build(app, signal);
  });
  if (!built || signal.aborted) {
    return cancelled();
  }
  return built.ok ? undefined : failedStep('build', built.summary, built.output);
}

async function smoke(app: CatalogApp, context: PipelineContext): Promise<Outcome> {
  context.report('testing');
  try {
    return classifySmokeReport(await context.ports.tester.smoke(app));
  } catch (error) {
    return failedStep('infrastructure', messageOf(error));
  }
}

async function startTestAndStop(app: CatalogApp, context: PipelineContext): Promise<Outcome> {
  const { ports, report } = context;
  report('starting');
  const started = await ports.runner.start(app);
  if (!started.ok) {
    return failedStep('start', started.summary, started.output);
  }
  try {
    return await smoke(app, context);
  } finally {
    await ports.runner.stop(app);
  }
}

async function buildStartTestAndStop(app: CatalogApp, context: PipelineContext): Promise<Outcome> {
  if (!app.runnable) {
    return notRunnableHere(app.notRunnableReason!);
  }
  const alreadyRunning = (await context.ports.runner.runningAppIds()).has(app.id);
  if (!alreadyRunning) {
    const buildFailure = await build(app, context);
    if (buildFailure) {
      return buildFailure;
    }
  }
  return context.runSlots.use(async () => {
    if (context.signal.aborted) {
      return cancelled();
    }
    return alreadyRunning ? smoke(app, context) : startTestAndStop(app, context);
  });
}

/**
 * Builds, starts, smoke tests and stops one app. An app that already runs, started by someone else, is tested as it
 * runs and left running.
 */
export function testApp(app: CatalogApp, context: PipelineContext): Promise<Outcome> {
  return buildStartTestAndStop(app, context).catch((error: unknown) =>
    failedStep('infrastructure', messageOf(error)),
  );
}
