import { type DataReference, readField, transpose } from '../../layout/data-reference.ts';
import type { Facts } from '../facts.ts';
import { ExpressionError, isValidValue, type Outcome, Unknown, unknownWithout } from '../values.ts';

export interface PartialReference {
  field: string;
  dataType?: string | null;
}

export function resolveReference(
  facts: Facts,
  { field, dataType }: PartialReference,
): DataReference | Unknown {
  const resolved = dataType ?? facts.data?.defaultDataType ?? facts.layout?.defaultDataType;
  if (resolved !== undefined) {
    return { dataType: resolved, field };
  }
  if (!facts.data) {
    return unknownWithout('The data');
  }
  throw new ExpressionError('Cannot lookup dataType undefined');
}

/** Reads a field as it is in the data, without moving it into the current row. */
export function readDataModel(facts: Facts, reference: PartialReference): Outcome {
  const resolved = resolveReference(facts, reference);
  return resolved instanceof Unknown ? resolved : readReference(facts, resolved);
}

/** Reads a field relative to the row the expression is evaluated in. */
export function readRelative(facts: Facts, reference: DataReference): Outcome {
  return readReference(facts, facts.location ? transpose(reference, facts.location) : reference);
}

function readReference(facts: Facts, { dataType, field }: DataReference): Outcome {
  if (!facts.data) {
    return unknownWithout('The data');
  }
  if (!Object.hasOwn(facts.data.models, dataType)) {
    // The instance has the data type, but the test has not loaded its data, such as when it has several elements.
    if (facts.instance?.dataTypes.includes(dataType)) {
      return new Unknown(`The data of ${dataType} is not known`);
    }
    throw new ExpressionError(`Data model with type ${dataType} not found`);
  }
  const value = readField(facts.data.models[dataType], field);
  return isValidValue(value) ? value : null;
}
