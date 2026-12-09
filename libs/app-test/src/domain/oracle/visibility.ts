import type { LayoutSetMap } from '../app-map/app-map.ts';
import { evaluateProperty } from '../expressions/evaluate.ts';
import type { Facts } from '../expressions/facts.ts';
import { isUnknown, type Outcome } from '../expressions/values.ts';
import { readField } from '../layout/data-reference.ts';
import { type HiddenSource, hiddenSources } from '../layout/hidden-sources.ts';
import { legacyHidden, type RuleFunctionRunner } from './legacy-rules.ts';

export type Visible = boolean | 'unknown';

/** One thing that can hide a component, and what it evaluated to. */
export interface Reason {
  source: HiddenSource | { kind: 'legacyRule' | 'pageOrder'; ownerId: string };
  outcome: Outcome;
  /** Why app-frontend would ignore the expression and use its default. */
  error?: string;
}

export interface VisibilityVerdict {
  visible: Visible;
  reasons: Reason[];
}

export interface Oracle {
  set: LayoutSetMap;
  facts: Facts;
  runLegacyRule?: RuleFunctionRunner;
}

function expressionReason(source: HiddenSource, facts: Facts): Reason {
  if (source.kind === 'tableColumn') {
    return { source, outcome: source.hidden };
  }
  const { value, error } = evaluateProperty(source.expression, facts, 'boolean', false);
  return { source, outcome: value, ...(error ? { error } : {}) };
}

function legacyReasons({ set, facts, runLegacyRule }: Oracle, componentId: string): Reason[] {
  const models = facts.data?.models ?? {};
  const read = (field: string) => readField(models[set.dataType], field);
  const ids = [componentId, ...ancestorIds(set, componentId)];
  return ids.flatMap((id) => {
    const outcome = legacyHidden(set.legacyRules, id, read, runLegacyRule);
    return outcome === undefined
      ? []
      : [{ source: { kind: 'legacyRule' as const, ownerId: id }, outcome }];
  });
}

function ancestorIds(set: LayoutSetMap, componentId: string): string[] {
  const parent = set.layout.parentOf(componentId);
  return parent ? [parent.id, ...ancestorIds(set, parent.id)] : [];
}

/** Whether the app shows a component, according to the oracle, with every rule that took part in deciding. */
export function visibilityOf(oracle: Oracle, componentId: string): VisibilityVerdict {
  const page = oracle.set.layout.pageOf(componentId);
  const outsidePageOrder = page !== undefined && !oracle.set.pageOrder.includes(page.name);
  const reasons: Reason[] = [
    ...(outsidePageOrder
      ? [{ source: { kind: 'pageOrder' as const, ownerId: page.name }, outcome: true }]
      : []),
    ...hiddenSources(oracle.set.layout, componentId).map((source) =>
      expressionReason(source, oracle.facts),
    ),
    ...legacyReasons(oracle, componentId),
  ];
  return { visible: verdictOf(reasons), reasons };
}

function verdictOf(reasons: Reason[]): Visible {
  if (reasons.some(({ outcome }) => outcome === true)) {
    return false;
  }
  return reasons.some(({ outcome }) => isUnknown(outcome)) ? 'unknown' : true;
}
