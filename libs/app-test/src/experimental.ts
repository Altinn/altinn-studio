// What app-test knows about apps, for tools built on it. Not covered by semver before 1.0: any of it may change.
export { appMap, readAppFiles } from './adapters/app-directory.ts';
export { buildAppMap, type AppMap, type LayoutSetMap } from './domain/app-map/app-map.ts';
export { appMapToMarkdown } from './domain/app-map/markdown.ts';
export { describeExpression } from './domain/app-map/describe.ts';
export { evaluate, evaluateProperty } from './domain/expressions/evaluate.ts';
export type { Facts } from './domain/expressions/facts.ts';
export { Unknown, ExpressionError, type Value, type Outcome } from './domain/expressions/values.ts';
export { explain, type RuleResult } from './domain/oracle/explain.ts';
export { visibilityOf, type Oracle, type VisibilityVerdict } from './domain/oracle/visibility.ts';
export { planSmoke, type PageCheck, type ComponentCheck } from './domain/smoke-plan.ts';
