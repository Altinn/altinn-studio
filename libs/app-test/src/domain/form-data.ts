/** A value a test fills in: text, a number, a boolean, or a list for Checkboxes. A Datepicker takes an ISO date. */
export type FieldValue = string | number | boolean | string[];

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/** `source` merged into `target`, objects key by key. Lists and other values in `source` replace those in `target`. */
export function deepMerge(
  target: unknown,
  source: Record<string, unknown>,
): Record<string, unknown> {
  const merged = isRecord(target) ? { ...target } : {};
  for (const [key, value] of Object.entries(source)) {
    merged[key] = isRecord(value) ? deepMerge(merged[key], value) : value;
  }
  return merged;
}

/**
 * The data with one field set, such as `Person.Adresse.Postnr` or `Barn[0].Navn`, creating the objects and the rows on
 * the way.
 */
export function withField(data: unknown, field: string, value: unknown): Record<string, unknown> {
  const [head, ...rest] = field.split('.');
  const record = isRecord(data) ? { ...data } : {};
  const set = (current: unknown) =>
    rest.length === 0 ? value : withField(current, rest.join('.'), value);
  const row = /^(.+)\[(\d+)\]$/.exec(head);
  if (!row) {
    record[head] = set(record[head]);
    return record;
  }
  const [, name, index] = row;
  const rows: unknown[] = Array.isArray(record[name]) ? [...(record[name] as unknown[])] : [];
  for (let earlier = rows.length; earlier < Number(index); earlier += 1) {
    rows[earlier] = {};
  }
  rows[Number(index)] = set(rows[Number(index)]);
  record[name] = rows;
  return record;
}

const sortedList = (value: unknown) =>
  String(value ?? '')
    .split(',')
    .map((item) => item.trim())
    .sort()
    .join(',');

/** Whether the app has saved the value a user filled in, the way the component stores it. */
export function isSavedAs(saved: unknown, wanted: FieldValue, componentType: string): boolean {
  if (componentType === 'Checkboxes') {
    return sortedList(saved) === sortedList(Array.isArray(wanted) ? wanted.join(',') : wanted);
  }
  if (componentType === 'Datepicker') {
    return String(saved ?? '').startsWith(String(wanted));
  }
  return String(saved ?? '') === String(wanted);
}

/**
 * Where `actual` differs from `expected`, one line per field. Only the fields `expected` names are compared, and list
 * items by position, so `{ Person: { Name: 'Ola' } }` matches data with more fields.
 */
export function differences(actual: unknown, expected: unknown, path = ''): string[] {
  if (isRecord(expected)) {
    return Object.entries(expected).flatMap(([key, value]) =>
      differences(isRecord(actual) ? actual[key] : undefined, value, path ? `${path}.${key}` : key),
    );
  }
  if (Array.isArray(expected)) {
    const list = Array.isArray(actual) ? actual : [];
    return expected.flatMap((value, index) => differences(list[index], value, `${path}[${index}]`));
  }
  return actual === expected
    ? []
    : [`${path || 'the data'} is ${JSON.stringify(actual)}, expected ${JSON.stringify(expected)}`];
}
