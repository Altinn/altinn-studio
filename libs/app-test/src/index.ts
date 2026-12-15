// The stable API: writing and running tests against an app. What app-test knows about apps, such as the app map, the
// expression evaluator and the oracle, is in ./experimental.ts and may change in any version before 1.0.
export { test, expect, scenario, type AppTestOptions } from './adapters/fixture.ts';
export { AppSession, type StartOptions } from './adapters/app-session.ts';
export { runScenario, type ScenarioResult } from './adapters/scenario-runner.ts';
export { parseScenario, type Scenario, type Step } from './domain/scenario.ts';
export { runSmoke, type SmokeReport } from './adapters/smoke-runner.ts';
export { runFillThrough, type FillReport } from './adapters/fill-runner.ts';
