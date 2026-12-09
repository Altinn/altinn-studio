export interface DataReference {
  dataType: string;
  field: string;
}

export type RawBinding = string | DataReference;

export const toReference = (binding: RawBinding, defaultDataType: string): DataReference =>
  typeof binding === 'string' ? { dataType: defaultDataType, field: binding } : binding;

interface PathPart {
  base: string;
  index: number | undefined;
}

function parsePart(raw: string): PathPart {
  const match = /^(.*)\[(\d+)]$/.exec(raw);
  return match ? { base: match[1], index: Number(match[2]) } : { base: raw, index: undefined };
}

/** Reads `a.b[1].c` from data. Undefined when any step is missing. */
export function readField(data: unknown, field: string): unknown {
  return field
    .split('.')
    .flatMap((raw) => {
      const { base, index } = parsePart(raw);
      return index === undefined ? [base] : [base, String(index)];
    })
    .reduce<unknown>(
      (node, key) => (node !== null && typeof node === 'object' ? (node as never)[key] : undefined),
      data,
    );
}

export const withoutIndexes = (field: string) => field.replaceAll(/\[\d+]/g, '');

export const indexesIn = (field: string) =>
  [...field.matchAll(/\[(\d+)]/g)].map((match) => Number(match[1]));

/**
 * Moves a binding into the row the expression is evaluated in, so that `Group.Field` read from row 2 of `Group`
 * reads `Group[2].Field`. The same as app-frontend's transposeDataBinding.
 */
export function transpose(subject: DataReference, location: DataReference): DataReference {
  if (location.dataType !== subject.dataType) {
    return subject;
  }
  const subjectParts = subject.field.split('.');
  for (const [index, locationPart] of location.field.split('.').entries()) {
    const current = parsePart(locationPart);
    const target = subjectParts[index] === undefined ? undefined : parsePart(subjectParts[index]);
    if (current.base !== target?.base) {
      break;
    }
    if (current.index === undefined) {
      continue;
    }
    if (target.index !== undefined) {
      break;
    }
    subjectParts[index] = `${target.base}[${current.index}]`;
  }
  return { dataType: subject.dataType, field: subjectParts.join('.') };
}
