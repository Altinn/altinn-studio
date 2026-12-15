import type { LayoutSetMap } from '../app-map/app-map.ts';
import { evaluateProperty } from '../expressions/evaluate.ts';
import type { Facts } from '../expressions/facts.ts';
import { isUnknown, type Outcome, Unknown } from '../expressions/values.ts';
import { readField } from '../layout/data-reference.ts';
import { components } from '../layout/components.ts';
import { type HiddenSource, hiddenSources } from '../layout/hidden-sources.ts';
import { legacyHidden, type RuleFunctionRunner } from './legacy-rules.ts';

export type Visible = boolean | 'unknown';

/** One thing that can hide a component, and what it evaluated to. */
export interface Reason {
  source:
    | HiddenSource
    | { kind: 'legacyRule' | 'pageOrder' | 'summaryTarget' | 'summaryEmpty'; ownerId: string };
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

/** The component a Summary or Summary2 shows, when it shows one component. */
function summaryTarget(set: LayoutSetMap, componentId: string): string | undefined {
  const component = set.layout.component(componentId);
  if (component?.type === 'Summary') {
    return component.componentRef as string | undefined;
  }
  const target = component?.target as { type?: string; id?: string } | undefined;
  if (
    component?.type === 'Summary2' &&
    target?.id &&
    (target.type ?? 'component') === 'component'
  ) {
    return target.id;
  }
  return undefined;
}

/**
 * app-frontend leaves out a Summary or Summary2 of a hidden component, so it is hidden when its target is. Its outcome
 * is `true` when that hides it.
 */
/**
 * app-frontend leaves out a Summary2 of a hidden page: one hidden by its `hidden` expression or left out of the page
 * order. Its outcome is `true` when that hides it.
 */
function summaryPageReasons({ set, facts }: Oracle, componentId: string): Reason[] {
  const component = set.layout.component(componentId);
  const target = component?.target as { type?: string; id?: string } | undefined;
  const page = target?.id ? set.layout.page(target.id) : undefined;
  if (component?.type !== 'Summary2' || target?.type !== 'page' || !page) {
    return [];
  }
  const source = { kind: 'summaryTarget' as const, ownerId: page.name };
  if (!set.pageOrder.includes(page.name)) {
    return [{ source, outcome: true }];
  }
  const { value, error } = evaluateProperty(page.hidden, facts, 'boolean', false);
  return [{ source, outcome: value, ...(error ? { error } : {}) }];
}

function summaryReasons(oracle: Oracle, componentId: string, seen: Set<string>): Reason[] {
  const target = summaryTarget(oracle.set, componentId);
  if (!target || seen.has(target) || !oracle.set.layout.component(target)) {
    return [];
  }
  const { visible } = visibilityIn(oracle, target, new Set([...seen, componentId]));
  const outcome =
    visible === 'unknown' ? new Unknown(`whether ${target} is shown is not known`) : !visible;
  return [{ source: { kind: 'summaryTarget' as const, ownerId: target }, outcome }];
}

const isEmptyValue = (value: unknown) =>
  value === undefined ||
  value === null ||
  value === '' ||
  (Array.isArray(value) && value.length === 0);

/**
 * A Summary2 with `hideEmptyFields` leaves out a component that has no value, unless it is required or has
 * `forceShowInSummary`, so it shows nothing for it. Its outcome is `true` when that hides it. The oracle knows when a
 * value is empty only for the components `fill` fills in, outside repeating groups; for other components with a value
 * it cannot decide.
 */
function emptySummaryReasons({ set, facts }: Oracle, componentId: string): Reason[] {
  const summary = set.layout.component(componentId);
  const targetId = summaryTarget(set, componentId);
  const target = targetId ? set.layout.component(targetId) : undefined;
  if (summary?.type !== 'Summary2' || summary.hideEmptyFields !== true || !target) {
    return [];
  }
  const rules = components[target.type];
  if (!rules?.displayValue) {
    return [];
  }
  const source = { kind: 'summaryEmpty' as const, ownerId: target.id };
  const binding = set.layout.binding(target);
  if (!rules.fill || !binding || set.layout.repeatingAncestors(target.id).length > 0) {
    return [{ source, outcome: new Unknown(`whether ${target.id} has a value is not known`) }];
  }
  if (!facts.data) {
    return [{ source, outcome: new Unknown('the data is not known') }];
  }
  const required = evaluateProperty(target.required, facts, 'boolean', false).value;
  const forceShow = evaluateProperty(target.forceShowInSummary, facts, 'boolean', false).value;
  const unknown = [required, forceShow].find(isUnknown);
  if (unknown) {
    return [{ source, outcome: unknown }];
  }
  const empty = isEmptyValue(readField(facts.data.models[binding.dataType], binding.field));
  return [{ source, outcome: empty && required !== true && forceShow !== true }];
}

/** Whether the app shows a component, according to the oracle, with every rule that took part in deciding. */
export function visibilityOf(oracle: Oracle, componentId: string): VisibilityVerdict {
  return visibilityIn(oracle, componentId, new Set());
}

function visibilityIn(oracle: Oracle, componentId: string, seen: Set<string>): VisibilityVerdict {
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
    ...summaryReasons(oracle, componentId, seen),
    ...summaryPageReasons(oracle, componentId),
    ...emptySummaryReasons(oracle, componentId),
  ];
  return { visible: verdictOf(reasons), reasons };
}

function verdictOf(reasons: Reason[]): Visible {
  if (reasons.some(({ outcome }) => outcome === true)) {
    return false;
  }
  return reasons.some(({ outcome }) => isUnknown(outcome)) ? 'unknown' : true;
}
