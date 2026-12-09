import type { LayoutSetMap } from '../app-map/app-map.ts';
import { describeExpression, fieldsReadBy } from '../app-map/describe.ts';
import { isUnknown } from '../expressions/values.ts';
import { readField } from '../layout/data-reference.ts';
import type { LayoutComponent } from '../layout/layout.ts';
import { type Oracle, type Reason, visibilityOf } from './visibility.ts';

const sourceNames = {
  page: 'the page',
  hidden: '',
  hiddenRow: 'the row in',
  tableColumn: 'the table column settings of',
  legacyRule: 'a legacy rule (RuleHandler.js) on',
  pageOrder: 'the page order, which leaves out',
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

function valuesRead(oracle: Oracle, expression: unknown): string {
  const data = oracle.facts.data?.models[oracle.set.dataType];
  const values = fieldsReadBy(expression).map(
    (field) => `${field} is ${JSON.stringify(readField(data, field) ?? null)}`,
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
