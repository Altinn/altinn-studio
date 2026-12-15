import type { LayoutSetMap } from '../app-map/app-map.ts';
import { describeExpression, fieldsReadBy } from '../app-map/describe.ts';
import { isUnknown } from '../expressions/values.ts';
import { readField, transpose } from '../layout/data-reference.ts';
import type { LayoutComponent } from '../layout/layout.ts';
import { type Oracle, type Reason, visibilityOf } from './visibility.ts';

const sourceNames = {
  page: 'the page',
  hidden: '',
  hiddenRow: 'the row in',
  tableColumn: 'the table column settings of',
  legacyRule: 'a legacy rule (RuleHandler.js) on',
  pageOrder: 'the page order, which leaves out',
  summaryTarget: 'the hidden component summarized:',
  summaryEmpty: 'hideEmptyFields, and no value in',
};

/** The components bound to a data model field, such as `Person.Name`. */
export function componentsBoundTo(
  { layout, dataType }: LayoutSetMap,
  field: string,
): LayoutComponent[] {
  return layout.pages.flatMap((page) =>
    page.components.filter((component) =>
      Object.keys(component.dataModelBindings ?? {}).some((key) => {
        const reference = layout.binding(component, key);
        return reference?.field === field && reference.dataType === dataType;
      }),
    ),
  );
}

/** One rule that can hide a component, what it evaluated to and the values it read, as data. */
export interface RuleResult {
  /** What the rule is on: the page, the component itself, a group around it, a legacy rule or the page order. */
  kind: Reason['source']['kind'];
  /** The id of the page or component the rule is on. */
  on: string;
  /** The rule in words, such as `Person.Status ≠ "gift"`. Left out for a rule that is not an expression. */
  rule?: string;
  /** The data model values the rule read, by field. */
  values?: Record<string, unknown>;
  outcome: 'hides' | 'does not hide' | 'unknown';
  /** Why the rule cannot be decided, or the error the app would fail on and show the component. */
  why?: string;
}

/**
 * The fields a rule read and their values, moved into the row the rule was evaluated in, as the evaluator reads them:
 * `Children.Age` read in row 1 of `Children` is `Children[1].Age`.
 */
function valuesReadBy(oracle: Oracle, fields: string[]): [string, unknown][] {
  const { location, data } = oracle.facts;
  return fields.map((field) => {
    const reference = { dataType: oracle.set.dataType, field };
    const read = location ? transpose(reference, location) : reference;
    return [read.field, readField(data?.models[read.dataType], read.field) ?? null];
  });
}

/** A rule that can hide a component, as data a report or a person can read. */
export function ruleResult(oracle: Oracle, { source, outcome, error }: Reason): RuleResult {
  const expression = 'expression' in source ? source.expression : undefined;
  const fields = expression === undefined ? [] : fieldsReadBy(expression);
  return {
    kind: source.kind,
    on: source.ownerId,
    ...(expression === undefined ? {} : { rule: describeExpression(expression) }),
    ...(fields.length > 0
      ? {
          values: Object.fromEntries(valuesReadBy(oracle, fields)),
        }
      : {}),
    outcome: isUnknown(outcome) ? 'unknown' : outcome === true ? 'hides' : 'does not hide',
    ...(isUnknown(outcome) ? { why: outcome.reason } : error ? { why: error } : {}),
  };
}

function valuesRead(oracle: Oracle, expression: unknown): string {
  const values = valuesReadBy(oracle, fieldsReadBy(expression)).map(
    ([field, value]) => `${field} is ${JSON.stringify(value)}`,
  );
  return values.length > 0 ? ` (${values.join(', ')})` : '';
}

function reasonLine(oracle: Oracle, { source, outcome, error }: Reason): string {
  const owner = `${sourceNames[source.kind]} ${source.ownerId}`.trim();
  const result = isUnknown(outcome)
    ? `cannot be decided: ${outcome.reason}`
    : outcome === true
      ? 'hides it'
      : 'does not hide it';
  if (!('expression' in source)) {
    return `- ${owner} ${result}`;
  }
  const rule = `hidden = ${describeExpression(source.expression)}${valuesRead(oracle, source.expression)}`;
  const fallback = error
    ? ` The app fails on the expression and shows the component: ${error}`
    : '';
  return `- ${owner}: ${rule}, which ${result}.${fallback}`;
}

function explainComponent(oracle: Oracle, component: LayoutComponent): string {
  const { visible, reasons } = visibilityOf(oracle, component.id);
  const page = oracle.set.layout.pageOf(component.id)?.name;
  const verdict =
    visible === 'unknown' ? 'may or may not be shown' : visible ? 'is shown' : 'is hidden';
  const heading = `${component.id} (${component.type}) on page ${page} ${verdict}`;
  return reasons.length === 0
    ? `${heading}: nothing can hide it.`
    : [`${heading}:`, ...reasons.map((reason) => reasonLine(oracle, reason))].join('\n');
}

/** Why the components bound to a field are shown or hidden, according to the oracle, in plain words. */
export function explain(oracle: Oracle, field: string): string {
  const components = componentsBoundTo(oracle.set, field);
  if (components.length === 0) {
    return `No component in layout set ${oracle.set.id} is bound to ${field}.`;
  }
  return components.map((component) => explainComponent(oracle, component)).join('\n\n');
}
