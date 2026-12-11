import type { FieldValue } from './form-data.ts';
import type { PartyKind } from './parties.ts';

/**
 * One step of a test. It does its parts in this order: goes to `page`, fills in `fill` field by field, checks
 * `visible`, `hidden`, `components` and `saved`, and then moves on with `next` or `submit`. To check what follows a
 * move, write the check in the next step.
 */
export interface Step {
  page?: string;
  /** Data model fields and the values to fill in, in order. */
  fill?: Record<string, FieldValue>;
  /** Data model fields whose components the app shows. */
  visible?: string[];
  /** Data model fields whose components the app hides. */
  hidden?: string[];
  /** Whether the app shows each component, by the id app-frontend renders it with, such as `name-0`. */
  components?: Record<string, boolean>;
  /** Fields the saved form data has, compared field by field. */
  saved?: Record<string, unknown>;
  next?: true;
  submit?: true;
}

/** A test written as data: who starts the app, with what data, and the steps a user takes. */
export interface Scenario {
  name: string;
  /** `person` or `org`, or a party id. Chosen from the app's allowed party types and policy when left out. */
  party?: PartyKind | string;
  /** Data merged into the form data before the first page shows. */
  data?: Record<string, unknown>;
  steps: Step[];
}

/** A check or a part of a step that did not go as the step says. */
export interface Failure {
  step: number;
  message: string;
  /** The component the check was about, by the id app-frontend renders it with, when it was about one. */
  component?: string;
}

const stepKeys = new Set([
  'page',
  'fill',
  'visible',
  'hidden',
  'components',
  'saved',
  'next',
  'submit',
]);
const scenarioKeys = new Set(['name', 'party', 'data', 'steps']);

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

const isStringList = (value: unknown) =>
  Array.isArray(value) && value.every((item) => typeof item === 'string');

const isFieldValue = (value: unknown) =>
  ['string', 'number', 'boolean'].includes(typeof value) || isStringList(value);

function stepProblems(step: unknown, where: string): string[] {
  if (!isRecord(step)) {
    return [`${where} is not an object`];
  }
  const problems = Object.keys(step)
    .filter((key) => !stepKeys.has(key))
    .map(
      (key) =>
        `${where} has ${key}, which a step cannot have. It can have ${[...stepKeys].join(', ')}`,
    );
  const check = (ok: boolean, key: string, what: string) => {
    if (step[key] !== undefined && !ok) {
      problems.push(`${where}.${key} must be ${what}`);
    }
  };
  check(typeof step.page === 'string', 'page', 'the name of a page');
  check(
    isRecord(step.fill) && Object.values(step.fill).every(isFieldValue),
    'fill',
    'fields and values',
  );
  check(isStringList(step.visible), 'visible', 'a list of fields');
  check(isStringList(step.hidden), 'hidden', 'a list of fields');
  check(
    isRecord(step.components) &&
      Object.values(step.components).every((v) => typeof v === 'boolean'),
    'components',
    'component ids and true or false',
  );
  check(isRecord(step.saved), 'saved', 'an object of fields');
  check(step.next === true, 'next', 'true');
  check(step.submit === true, 'submit', 'true');
  if (step.next && step.submit) {
    problems.push(`${where} has both next and submit. Put them in two steps`);
  }
  return problems;
}

/** Reads a test written as JSON. Throws with every problem in it, or returns it as a Scenario. */
export function parseScenario(input: unknown, source: string, defaultName: string): Scenario {
  const problems: string[] = [];
  if (!isRecord(input)) {
    problems.push('The test is not a JSON object');
  } else {
    problems.push(
      ...Object.keys(input)
        .filter((key) => !scenarioKeys.has(key))
        .map((key) => `The test has ${key}. It can have ${[...scenarioKeys].join(', ')}`),
    );
    if (input.name !== undefined && typeof input.name !== 'string') {
      problems.push('name must be text');
    }
    if (input.party !== undefined && typeof input.party !== 'string') {
      problems.push('party must be person, org or a party id');
    }
    if (input.data !== undefined && !isRecord(input.data)) {
      problems.push('data must be an object');
    }
    if (!Array.isArray(input.steps) || input.steps.length === 0) {
      problems.push('steps must be a list with at least one step');
    } else {
      problems.push(...input.steps.flatMap((step, index) => stepProblems(step, `steps[${index}]`)));
    }
  }
  if (problems.length > 0) {
    throw new Error(`${source} is not a valid test:\n${problems.map((p) => `- ${p}`).join('\n')}`);
  }
  const scenario = input as Omit<Scenario, 'name'> & { name?: string };
  return { ...scenario, name: scenario.name ?? defaultName };
}
