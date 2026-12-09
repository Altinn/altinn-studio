import type { LayoutComponent } from '../../layout/layout.ts';
import type { Facts, Option } from '../facts.ts';
import { type Formatting, formatNumber } from '../number-format.ts';
import { resolveText } from '../texts.ts';
import { ExpressionError, isExpression, type Outcome, Unknown, unknownWithout } from '../values.ts';
import { readRelative } from './data.ts';

/** The component types app-frontend gives a display value. The others make displayValue fail. */
const typesWithDisplayValue = new Set([
  'Address',
  'BrokerFileTransfer',
  'Checkboxes',
  'Custom',
  'Date',
  'Datepicker',
  'Dropdown',
  'FileUpload',
  'FileUploadWithTag',
  'ImageUpload',
  'Input',
  'LikertItem',
  'List',
  'Map',
  'MultipleSelect',
  'Number',
  'Option',
  'OrganizationLookup',
  'PersonLookup',
  'RadioButtons',
  'Text',
  'TextArea',
  'TimePicker',
]);

type DisplayValue = (component: LayoutComponent, facts: Facts) => Outcome;

const modeled: Record<string, DisplayValue> = {
  Input: (component, facts) =>
    withText(component, facts, (text) => formatInput(text, component, facts)),
  TextArea: (component, facts) => withText(component, facts, (text) => text),
  RadioButtons: (component, facts) =>
    withText(component, facts, (text) => labels([text], component, facts)),
  Dropdown: (component, facts) =>
    withText(component, facts, (text) => labels([text], component, facts)),
  Checkboxes: (component, facts) =>
    withText(component, facts, (text) => labels(text.split(','), component, facts)),
  MultipleSelect: (component, facts) =>
    withText(component, facts, (text) => labels(text.split(','), component, facts)),
};

export function displayValueOf(component: LayoutComponent, facts: Facts): Outcome {
  if (!typesWithDisplayValue.has(component.type)) {
    throw new ExpressionError(`Component of type '${component.type}' does not have a displayValue`);
  }
  const display = modeled[component.type];
  return display
    ? display(component, facts)
    : new Unknown(`The display value of ${component.type} is not modeled`);
}

function withText(
  component: LayoutComponent,
  facts: Facts,
  toDisplay: (text: string) => Outcome,
): Outcome {
  const binding = facts.layout?.binding(component);
  const value = binding ? readRelative(facts, binding) : null;
  if (value instanceof Unknown) {
    return value;
  }
  return value === null || value === '' ? '' : toDisplay(String(value));
}

function formatInput(text: string, component: LayoutComponent, facts: Facts): Outcome {
  const formatting = component.formatting as Formatting | undefined;
  if (JSON.stringify(formatting ?? {}).includes('[')) {
    return new Unknown('Input formatting with expressions is not modeled');
  }
  if ((formatting?.currency || formatting?.unit) && !facts.language) {
    return unknownWithout('The language');
  }
  return formatNumber(text, formatting, facts.language ?? '');
}

function staticOptions(component: LayoutComponent, facts: Facts): Option[] | Unknown {
  if (Array.isArray(component.options)) {
    return component.options as Option[];
  }
  const optionsId = component.optionsId as string | undefined;
  const fromCodeList = optionsId === undefined ? undefined : facts.options?.[optionsId];
  const isDynamic =
    component.mapping !== undefined ||
    component.queryParameters !== undefined ||
    isExpression(component.source);
  return fromCodeList && !isDynamic
    ? fromCodeList
    : new Unknown(`The options of ${component.id} are not known`);
}

function labels(values: string[], component: LayoutComponent, facts: Facts): Outcome {
  const options = staticOptions(component, facts);
  if (options instanceof Unknown) {
    return options;
  }
  const texts = values
    .map((value) => options.find((option) => String(option.value) === value))
    .filter((option): option is Option => option !== undefined)
    .map((option) => resolveText(option.label, facts));
  const unknown = texts.find((text) => text instanceof Unknown);
  return unknown ?? texts.join(', ');
}
