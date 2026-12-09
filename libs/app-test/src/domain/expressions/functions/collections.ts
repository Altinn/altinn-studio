import jmespath from 'jmespath';

import type { Implementation } from '../evaluate.ts';
import { ExpressionError, isUnknown, isValidValue, type Value } from '../values.ts';
import { readDataModel } from './data.ts';

function objectFrom(args: Value[]): Record<string, Value> {
  const keys = args.filter((_, index) => index % 2 === 0);
  if (!keys.every((key) => typeof key === 'string')) {
    throw new ExpressionError('Object keys must be strings');
  }
  if (new Set(keys).size !== keys.length) {
    throw new ExpressionError('Object keys must be unique');
  }
  return Object.fromEntries(keys.map((key, index) => [key, args[index * 2 + 1]]));
}

function search(data: Value, query: Value): Value {
  if (typeof query !== 'string') {
    throw new ExpressionError('Expected argument to be string');
  }
  let result: unknown;
  try {
    result = jmespath.search(data, query);
  } catch (error) {
    throw new ExpressionError(
      error instanceof Error ? `Jmespath error: ${error.message}` : 'Unknown Jmespath error',
    );
  }
  if (!isValidValue(result)) {
    throw new ExpressionError('Invalid expression value.');
  }
  return result;
}

export const collectionFunctions: Record<string, Implementation> = {
  list: (_, ...items) => items as Value[],
  object: (_, ...args) => objectFrom(args as Value[]),
  jmespath: (_, data, query) => search(data as Value, query as Value),
  _experimentalSelectAndMap: (scope, path, property, prepend, append, appendToLast = true) => {
    if (path === null || property === null) {
      throw new ExpressionError('Cannot lookup dataModel null');
    }
    const list = readDataModel(scope.facts, { field: path as string });
    if (isUnknown(list)) {
      return list;
    }
    if (!Array.isArray(list)) {
      return '';
    }
    return list
      .map((item, index) => {
        const isLast = index === list.length - 1;
        const suffix = append === null || (isLast && !appendToLast) ? '' : append;
        return `${prepend ?? ''}${(item as Record<string, Value>)[property as string]}${suffix ?? ''}`;
      })
      .join(' ');
  },
};
