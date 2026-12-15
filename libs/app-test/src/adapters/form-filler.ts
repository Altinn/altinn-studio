import type { Locator } from '@playwright/test';

import type { FieldValue } from '../domain/form-data.ts';
import { components, type FillKind, rulesOf } from '../domain/layout/components.ts';
import type { LayoutComponent } from '../domain/layout/layout.ts';

export interface FillContext {
  root: Locator;
  component: LayoutComponent;
  value: FieldValue;
  /** The label the user sees for an option value, when the oracle knows it. */
  optionLabel(value: string): string | undefined;
}

const DEFAULT_DATE_FORMAT = 'dd.MM.yyyy';

const valuesOf = (value: FieldValue) =>
  (Array.isArray(value) ? value : String(value).split(',')).map((item) => item.trim());

/**
 * `2024-03-01` as the user types it in a datepicker with the format `dd.MM.yyyy`: `01.03.2024`. Apps also write the
 * format as `DD.MM.YYYY`, so year and day are matched in either case.
 */
export function asTypedDate(isoDate: string, format = DEFAULT_DATE_FORMAT): string {
  const [year, month, day] = isoDate.slice(0, 10).split('-');
  return format.replace(/y+/i, year).replace(/M+/, month).replace(/d+/i, day);
}

async function fillText({ root, value }: FillContext, selector: string) {
  const input = root.locator(selector).first();
  await input.fill(String(value));
  await input.blur();
}

async function chooseRadio({ root, value }: FillContext) {
  await root.locator(`input[type="radio"][value="${String(value)}"]`).check();
}

async function chooseCheckboxes({ root, value }: FillContext) {
  const wanted = new Set(valuesOf(value));
  for (const checkbox of await root.locator('input[type="checkbox"]').all()) {
    await checkbox.setChecked(wanted.has((await checkbox.getAttribute('value')) ?? ''));
  }
}

async function chooseInDropdown({ root, value, optionLabel }: FillContext) {
  const select = root.locator('select');
  if ((await select.count()) > 0) {
    await select.selectOption(String(value));
    return;
  }
  const label = optionLabel(String(value));
  if (!label) {
    throw new Error(
      `The label of the option ${value} is not known, so it cannot be chosen in the dropdown`,
    );
  }
  await root.locator('input').first().click();
  await root.page().getByRole('option', { name: label, exact: true }).click();
}

async function typeDate({ root, value, component }: FillContext) {
  const input = root.locator('input').first();
  await input.clear();
  await input.pressSequentially(asTypedDate(String(value), component.format as string | undefined));
  await input.blur();
}

const fillers: Record<FillKind, (context: FillContext) => Promise<void>> = {
  text: (context) => fillText(context, 'input'),
  textArea: (context) => fillText(context, 'textarea'),
  radio: chooseRadio,
  checkboxes: chooseCheckboxes,
  dropdown: chooseInDropdown,
  date: typeDate,
};

const supportedTypes = () =>
  `Supported: ${Object.entries(components)
    .filter(([, rules]) => rules.fill)
    .map(([type]) => type)
    .join(', ')}`;

/** Fills a field the way a user does: types, checks or chooses in the component's own controls. */
export async function fillComponent(context: FillContext): Promise<void> {
  const kind = rulesOf(context.component.type).fill;
  if (!kind) {
    throw new Error(`Filling a ${context.component.type} is not supported. ${supportedTypes()}`);
  }
  await fillers[kind](context);
}
