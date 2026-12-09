import type { ValueType } from './values.ts';

interface Argument {
  type: ValueType;
  variant: 'required' | 'optional' | 'rest';
}

export interface FunctionDefinition {
  args: Argument[];
  returns: ValueType;
}

const required = (type: ValueType): Argument => ({ type, variant: 'required' });
const optional = (type: ValueType): Argument => ({ type, variant: 'optional' });
const rest = (type: ValueType): Argument => ({ type, variant: 'rest' });

const define = (returns: ValueType, ...args: Argument[]): FunctionDefinition => ({ args, returns });

const compareTwo = (type: ValueType) => define('boolean', required(type), required(type));
const stringToString = define('string', required('string'));

/** The signatures of app-frontend's expression functions, which decide how arguments and results are cast. */
export const functionDefinitions: Record<string, FunctionDefinition> = {
  argv: define('any', required('number')),
  value: define('any', optional('string')),
  equals: compareTwo('string'),
  notEquals: compareTwo('string'),
  not: define('boolean', required('boolean')),
  greaterThan: compareTwo('number'),
  greaterThanEq: compareTwo('number'),
  lessThan: compareTwo('number'),
  lessThanEq: compareTwo('number'),
  plus: define('number', required('number'), rest('number')),
  minus: define('number', required('number'), required('number')),
  multiply: define('number', required('number'), rest('number')),
  divide: define('number', required('number'), required('number')),
  concat: define('string', rest('string')),
  and: define('boolean', required('boolean'), rest('boolean')),
  or: define('boolean', required('boolean'), rest('boolean')),
  if: define('any', required('boolean'), required('any'), optional('string'), optional('any')),
  instanceContext: define('string', required('string')),
  gatewayAction: define('string'),
  frontendSettings: define('any', required('string')),
  authContext: define('boolean', required('string')),
  component: define('any', required('string')),
  dataModel: define('any', required('string'), optional('string')),
  countDataElements: define('number', required('string')),
  externalApi: define('string', required('string'), required('string')),
  displayValue: define('string', required('string')),
  optionLabel: define('string', required('string'), required('any')),
  formatNumber: define('string', required('number'), optional('object')),
  formatDate: define('string', required('date'), optional('string')),
  compare: define('boolean', required('any'), required('any'), required('any'), optional('any')),
  round: define('string', required('number'), optional('number')),
  text: stringToString,
  linkToComponent: define('string', required('string'), required('string'), optional('boolean')),
  linkToPage: define('string', required('string'), required('string'), optional('boolean')),
  language: define('string'),
  contains: compareTwo('string'),
  notContains: compareTwo('string'),
  endsWith: compareTwo('string'),
  startsWith: compareTwo('string'),
  stringReplace: define('string', required('string'), required('string'), required('string')),
  stringLength: define('number', required('string')),
  stringSlice: define('string', required('string'), required('number'), optional('number')),
  stringIndexOf: define('number', required('string'), required('string')),
  commaContains: compareTwo('string'),
  lowerCase: stringToString,
  upperCase: stringToString,
  upperCaseFirst: stringToString,
  lowerCaseFirst: stringToString,
  list: define('list', rest('any')),
  object: define('object', rest('any')),
  jmespath: define('any', required('any'), required('string')),
  sum: define('number', required('list')),
  average: define('number', required('list'), required('number')),
  count: define('number', required('list')),
  _experimentalSelectAndMap: define(
    'string',
    required('string'),
    required('string'),
    optional('string'),
    optional('string'),
    optional('boolean'),
  ),
};

export const isFunctionName = (name: unknown): name is string =>
  typeof name === 'string' && Object.hasOwn(functionDefinitions, name);

export function argumentType(name: string, index: number): ValueType | undefined {
  const { args } = functionDefinitions[name];
  const last = args.at(-1);
  return args[index]?.type ?? (last?.variant === 'rest' ? last.type : undefined);
}
