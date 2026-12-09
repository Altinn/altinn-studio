import { isExpression } from '../expressions/values.ts';

const infixOperators: Record<string, string> = {
  equals: '=',
  notEquals: '≠',
  greaterThan: '>',
  greaterThanEq: '≥',
  lessThan: '<',
  lessThanEq: '≤',
  plus: '+',
  minus: '-',
  multiply: '×',
  divide: '÷',
};

/** An expression in words a person or an agent can read: `["equals", ["dataModel", "A"], "x"]` is `A = "x"`. */
export function describeExpression(expression: unknown): string {
  if (!isExpression(expression)) {
    return JSON.stringify(expression);
  }
  const [name, ...args] = expression;
  const parts = args.map(describeOperand);
  if (infixOperators[name]) {
    return parts.join(` ${infixOperators[name]} `);
  }
  switch (name) {
    case 'dataModel':
      return String(args[0]);
    case 'component':
      return `the value of ${args[0]}`;
    case 'not':
      return `not ${parts[0]}`;
    case 'and':
      return parts.join(' and ');
    case 'or':
      return parts.join(' or ');
    case 'if':
      return `if ${parts[0]} then ${parts[1]}${parts.length > 3 ? ` else ${parts[3]}` : ''}`;
    default:
      return `${name}(${args.map(describeExpression).join(', ')})`;
  }
}

const isSimple = (expression: unknown) =>
  !isExpression(expression) ||
  ['dataModel', 'component'].includes(expression[0]) ||
  expression.length === 1;

const describeOperand = (expression: unknown) =>
  isSimple(expression) ? describeExpression(expression) : `(${describeExpression(expression)})`;

/** The data model fields an expression reads, such as `Person.Name` from `["dataModel", "Person.Name"]`. */
export function fieldsReadBy(expression: unknown): string[] {
  if (!isExpression(expression)) {
    return [];
  }
  const [name, ...args] = expression;
  const own = name === 'dataModel' && typeof args[0] === 'string' ? [args[0]] : [];
  return [...new Set([...own, ...args.flatMap(fieldsReadBy)])];
}
