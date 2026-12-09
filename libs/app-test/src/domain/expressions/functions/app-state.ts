import {
  type DataReference,
  indexesIn,
  readField,
  withoutIndexes,
} from '../../layout/data-reference.ts';
import { hiddenSources, judgeHidden } from '../../layout/hidden-sources.ts';
import { type Layout, type LayoutComponent, repeatingBindingKey } from '../../layout/layout.ts';
import type { ExpressionDate } from '../dates.ts';
import { formatDate, UnsupportedDateToken } from '../date-format.ts';
import type { Implementation, Scope } from '../evaluate.ts';
import type { Facts } from '../facts.ts';
import { type Formatting, formatNumber } from '../number-format.ts';
import { instanceContextValues, resolveText } from '../texts.ts';
import { ExpressionError, type Outcome, Unknown, unknownWithout, type Value } from '../values.ts';
import { readRelative, resolveReference } from './data.ts';
import { displayValueOf } from './display-values.ts';

function requireLayout(facts: Facts): Layout | Unknown {
  return facts.layout ?? unknownWithout('The layout');
}

function findComponent(layout: Layout, id: Value): LayoutComponent {
  if (id === null) {
    throw new ExpressionError('Cannot lookup component null');
  }
  const component = layout.component(id as string);
  if (!component) {
    throw new ExpressionError(`Unable to find component with identifier ${id}`);
  }
  return component;
}

/** Whether a component can be reached from the row the expression is evaluated in, as app-frontend's makeIndexedId. */
function isReachable(layout: Layout, id: string, location: DataReference | undefined): boolean {
  const ancestors = layout.repeatingAncestors(id);
  if (!location) {
    return ancestors.length === 0;
  }
  const rowIndexes = indexesIn(location.field);
  if (rowIndexes.length === 0) {
    return true;
  }
  const locationField = withoutIndexes(location.field);
  const sharesRows = ancestors.every((ancestor) => {
    const binding = layout.binding(ancestor, repeatingBindingKey(ancestor));
    const field = binding && withoutIndexes(binding.field);
    return (
      binding?.dataType === location.dataType &&
      (locationField === field || locationField.startsWith(`${field}.`))
    );
  });
  return sharesRows && rowIndexes.length >= ancestors.length;
}

function requireReachable(layout: Layout, id: string, facts: Facts) {
  if (!isReachable(layout, id, facts.location)) {
    throw new ExpressionError(
      `Unable to find component with identifier ${id} in the current context. This component exists inside ` +
        'a repeating group structure, but is not sibling or parent in relation this expression.',
    );
  }
}

/** Hidden by itself, a parent or its page, evaluated in the caller's row. Unknown when that cannot be decided. */
function isHidden(scope: Scope, layout: Layout, id: string): boolean | Unknown {
  const verdict = judgeHidden(hiddenSources(layout, id), (expression) =>
    scope.evaluateProperty(expression),
  );
  return verdict.hidden === 'unknown'
    ? new Unknown(`Whether ${id} is hidden is not known`)
    : verdict.hidden;
}

function component(scope: Scope, id: Value): Outcome {
  const layout = requireLayout(scope.facts);
  if (layout instanceof Unknown) {
    return layout;
  }
  const target = findComponent(layout, id);
  const binding = layout.binding(target);
  if (!binding) {
    throw new ExpressionError(`Component ${id} does not have a simpleBinding`);
  }
  requireReachable(layout, target.id, scope.facts);
  const hidden = isHidden(scope, layout, target.id);
  if (hidden !== false) {
    return hidden === true ? null : hidden;
  }
  return readRelative(scope.facts, binding);
}

function displayValue(scope: Scope, id: Value): Outcome {
  const layout = requireLayout(scope.facts);
  if (layout instanceof Unknown) {
    return layout;
  }
  const target = findComponent(layout, id);
  requireReachable(layout, target.id, scope.facts);
  const hidden = isHidden(scope, layout, target.id);
  if (hidden !== false) {
    return hidden === true ? null : hidden;
  }
  return displayValueOf(target, scope.facts);
}

function dataModel(scope: Scope, field: Value, dataType: Value | undefined): Outcome {
  if (field === null) {
    throw new ExpressionError('Cannot lookup dataModel null');
  }
  const reference = resolveReference(scope.facts, {
    field: field as string,
    dataType: dataType as string | undefined,
  });
  return reference instanceof Unknown ? reference : readRelative(scope.facts, reference);
}

function authContext({ facts }: Scope, key: Value): Outcome {
  if (key === null) {
    throw new ExpressionError('Auth context key cannot be null');
  }
  if (!facts.task) {
    return unknownWithout('The current task');
  }
  const permissions: Record<string, boolean> = {
    instantiate: false,
    confirm: false,
    sign: false,
    reject: false,
    read: facts.task.read,
    write: facts.task.write,
    complete: false,
    ...facts.task.actions,
  };
  if (!Object.hasOwn(permissions, key as string)) {
    throw new ExpressionError(
      `Unknown Auth context property ${key} for task ${facts.task.taskId} (allowed keys are {${Object.keys(permissions).join(', ')}})`,
    );
  }
  return Boolean(permissions[key as string]);
}

const INSTANCE_CONTEXT_KEYS = [
  'instanceId',
  'appId',
  'instanceOwnerPartyId',
  'instanceOwnerPartyType',
  'instanceOwnerName',
];

function instanceContext({ facts }: Scope, key: Value): Outcome {
  if (key === null || !INSTANCE_CONTEXT_KEYS.includes(key as string)) {
    throw new ExpressionError(`Unknown Instance context property ${key}`);
  }
  if (facts.instance === undefined) {
    return unknownWithout('The instance');
  }
  return (facts.instance && instanceContextValues(facts.instance)[key as string]) || null;
}

function link(
  facts: Facts,
  text: Value,
  page: string,
  query: URLSearchParams,
  kind: string,
): string {
  const instanceId = facts.instance?.id;
  const path =
    facts.task && instanceId ? `/instance/${instanceId}/${facts.task.taskId}/${page}` : `/${page}`;
  const search = query.toString();
  return `<a href="${path}${search ? `?${search}` : ''}" data-link-type="${kind}">${text}</a>`;
}

function backToPage(
  facts: Facts,
  target: string,
  enableBackButton: Value | undefined,
): [string, string][] {
  return enableBackButton && facts.currentPage && facts.currentPage !== target
    ? [['backToPage', facts.currentPage]]
    : [];
}

function linkToPage({ facts }: Scope, text: Value, page: Value, enableBackButton?: Value): Outcome {
  if (page === null || text === null) {
    return null;
  }
  return link(
    facts,
    text,
    page as string,
    new URLSearchParams(backToPage(facts, page as string, enableBackButton)),
    'LinkToPotentialPage',
  );
}

function linkToComponent(
  { facts }: Scope,
  text: Value,
  id: Value,
  enableBackButton?: Value,
): Outcome {
  if (id === null || text === null) {
    return null;
  }
  const layout = requireLayout(facts);
  if (layout instanceof Unknown) {
    return layout;
  }
  const page = layout.pageOf(id as string);
  if (!page) {
    throw new ExpressionError(`Unable to find component with identifier ${id}`);
  }
  requireReachable(layout, id as string, facts);
  const rowIndexes = indexesIn(facts.location?.field ?? '').slice(
    0,
    layout.repeatingAncestors(id as string).length,
  );
  const indexedId = [id, ...rowIndexes].join('-');
  const query = new URLSearchParams([
    ['focusComponentId', indexedId],
    ...backToPage(facts, page.name, enableBackButton),
  ]);
  return link(facts, text, page.name, query, 'LinkToPotentialNode');
}

function optionLabel({ facts }: Scope, optionsId: Value, value: Value): Outcome {
  if (optionsId === null) {
    throw new ExpressionError('Expected an options id');
  }
  if (!facts.options) {
    return unknownWithout('The code lists');
  }
  const options = facts.options[optionsId as string];
  if (!options) {
    throw new ExpressionError(`Could not find options with id "${optionsId}"`);
  }
  // Loose on purpose: app-frontend casts option values to strings.
  const option = options.find((candidate) => candidate.value == value);
  return option ? resolveText(option.label, facts) : null;
}

function formatDateFunction(
  { facts }: Scope,
  date: ExpressionDate | Value,
  pattern?: Value,
): Outcome {
  if (date === null) {
    return null;
  }
  if (!facts.language) {
    return unknownWithout('The language');
  }
  const texts = facts.builtInTexts;
  if (pattern && /(^|[^a-zA-Z])a($|[^a-zA-Z])/.test(pattern as string) && !texts) {
    return unknownWithout("app-frontend's own texts");
  }
  const dayPeriods = { am: String(texts?.['dateTime.am']), pm: String(texts?.['dateTime.pm']) };
  try {
    return formatDate(
      (date as ExpressionDate).date,
      facts.language,
      (pattern as string | null) ?? undefined,
      dayPeriods,
    );
  } catch (error) {
    if (error instanceof UnsupportedDateToken) {
      throw new ExpressionError(`Unsupported date format token in '${pattern}'`);
    }
    throw error;
  }
}

function formatNumberFunction({ facts }: Scope, number: Value, formatting?: Value): Outcome {
  if (number === null) {
    return null;
  }
  const { currency, unit } = (formatting ?? {}) as Formatting;
  if ((currency || unit) && !facts.language) {
    return unknownWithout('The language');
  }
  try {
    return formatNumber(String(number), formatting as Formatting | undefined, facts.language ?? '');
  } catch (error) {
    throw new ExpressionError(
      `Number formatting error: ${error instanceof Error ? error.message : 'Unknown formatting error'}`,
    );
  }
}

export const appStateFunctions: Record<string, Implementation> = {
  argv: ({ facts }, index) => {
    const args = facts.positionalArguments;
    if (!args?.length) {
      throw new ExpressionError('No positional arguments available');
    }
    if (index === null || (index as number) < 0 || (index as number) >= args.length) {
      throw new ExpressionError(`Index ${index} out of range`);
    }
    return args[index as number];
  },
  value: ({ facts }, key) => {
    const config = facts.valueArguments;
    if (!config) {
      throw new ExpressionError('No value arguments available');
    }
    const realKey = (key as string | null | undefined) ?? config.defaultKey;
    if (!realKey) {
      throw new ExpressionError(
        `Invalid key (expected string, got ${realKey ? typeof realKey : 'null'})`,
      );
    }
    if (!Object.hasOwn(config.data, realKey)) {
      throw new ExpressionError(
        `Unknown key ${realKey}, Valid keys are: ${Object.keys(config.data).join(', ')}`,
      );
    }
    return config.data[realKey] ?? null;
  },
  dataModel: (scope, field, dataType) =>
    dataModel(scope, field as Value, dataType as Value | undefined),
  component: (scope, id) => component(scope, id as Value),
  displayValue: (scope, id) => displayValue(scope, id as Value),
  instanceContext: (scope, key) => instanceContext(scope, key as Value),
  authContext: (scope, key) => authContext(scope, key as Value),
  gatewayAction: () => {
    throw new ExpressionError('gatewayAction can only be evaluated on the backend');
  },
  frontendSettings: ({ facts }, key) => {
    if (key === null) {
      throw new ExpressionError("Value cannot be null. (Parameter 'key')");
    }
    if (!facts.frontendSettings) {
      return unknownWithout('The frontend settings');
    }
    return (facts.frontendSettings[key as string] as Value) || null;
  },
  countDataElements: ({ facts }, dataType) => {
    if (dataType === null) {
      throw new ExpressionError('Expected dataType argument to be a string');
    }
    if (!facts.instance) {
      return facts.instance === null ? 0 : unknownWithout('The instance');
    }
    return facts.instance.dataTypes.filter((type) => type === dataType).length;
  },
  externalApi: ({ facts }, apiId, path) => {
    if (apiId === null) {
      throw new ExpressionError('Expected an external API id');
    }
    if (!path) {
      return null;
    }
    if (!facts.externalApis) {
      return unknownWithout('The external API data');
    }
    const data = facts.externalApis[apiId as string];
    const found = data && typeof data === 'object' ? readField(data, path as string) : data;
    return !found || typeof found === 'object' ? null : String(found);
  },
  optionLabel: (scope, optionsId, value) => optionLabel(scope, optionsId as Value, value as Value),
  text: ({ facts }, key) => (key === null ? null : resolveText(key as string, facts)),
  language: ({ facts }) => facts.language ?? unknownWithout('The language'),
  linkToPage: (scope, text, page, back) =>
    linkToPage(scope, text as Value, page as Value, back as Value | undefined),
  linkToComponent: (scope, text, id, back) =>
    linkToComponent(scope, text as Value, id as Value, back as Value | undefined),
  formatDate: (scope, date, pattern) =>
    formatDateFunction(scope, date, pattern as Value | undefined),
  formatNumber: (scope, number, formatting) =>
    formatNumberFunction(scope, number as Value, formatting as Value | undefined),
};
