import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';

import { getLanguageFromCode } from '@app/language';
import { describe, expect, it } from 'vitest';

import { componentTree, type ComponentInstance } from '../layout/component-tree.ts';
import {
  createLayout,
  type LayoutComponent,
  type LayoutPage,
  rowLocation,
} from '../layout/layout.ts';
import { undecidedCases } from './conformance-skips.ts';
import { evaluate } from './evaluate.ts';
import type { Facts, InstanceFacts, TaskFacts, TextResource } from './facts.ts';
import { ExpressionError, isUnknown, type Value } from './values.ts';

// The cases app-frontend and the app backend share: src/common/expression-tests/evaluation.
const suiteRoot = join(
  import.meta.dirname,
  '../../../../../src/common/expression-tests/evaluation',
);

type RawLayouts = Record<string, { data: { layout: LayoutComponent[]; hidden?: unknown } }>;

interface Case {
  name?: string;
  expression: unknown;
  expects?: unknown;
  expectsFailure?: string;
}

interface TestFile extends Case {
  name: string;
  disabledFrontend?: boolean;
  testCases?: Case[];
  layouts?: RawLayouts;
  dataModel?: object;
  dataModels?: { dataElement: { id: string; dataType: string }; data: object }[];
  instance?: {
    id?: string;
    appId?: string;
    instanceOwner?: Record<string, string | null | { name?: string }>;
    data?: { dataType: string }[];
  };
  instanceDataElements?: { dataType: string }[];
  process?: {
    currentTask?: {
      elementId?: string;
      read?: boolean;
      write?: boolean;
      actions?: Record<string, boolean>;
    };
  };
  permissions?: { read?: boolean; write?: boolean; actions?: Record<string, boolean> };
  frontendSettings?: Record<string, unknown>;
  textResources?: TextResource[];
  profileSettings?: { language?: string };
  externalApis?: { data: Record<string, unknown> };
  codeLists?: Record<string, { value: unknown; label: string }[]>;
  stateless?: boolean;
  context?: { component?: string; currentLayout?: string; rowIndices?: number[] };
  positionalArguments?: Value[];
  valueArguments?: { data: Record<string, Value>; defaultKey?: string };
  expectedContexts?: ExpectedContext[];
}

interface ExpectedContext {
  component: string;
  currentLayout: string;
  rowIndices?: number[];
  children?: ExpectedContext[];
}

function jsonFilesIn(folder: string): string[] {
  return readdirSync(folder, { withFileTypes: true })
    .flatMap((entry) =>
      entry.isDirectory() ? jsonFilesIn(join(folder, entry.name)) : [join(folder, entry.name)],
    )
    .filter((file) => file.endsWith('.json'))
    .sort();
}

const load = (file: string): TestFile => JSON.parse(readFileSync(file, 'utf8'));

const DEFAULT_DATA_TYPE = 'default';
const DEFAULT_LANGUAGE = 'nb';
const DEFAULT_PAGE = 'FormLayout';

// app-frontend's runner fills in what a test leaves out from its mocks. These are the parts that show in results.
const mockInstance = {
  id: '12345/91cefc5e-c47b-40ff-a8a4-05971205f783',
  appId: 'mockOrg/mockApp',
  instanceOwner: { partyId: '12345', personNumber: '01017512345' },
  data: [{ dataType: 'test-data-model' }, { dataType: 'ref-data-as-pdf' }],
};
const defaultLayouts: RawLayouts = {
  default: {
    data: {
      layout: [{ id: 'default', type: 'Input', dataModelBindings: { simpleBinding: 'mockField' } }],
    },
  },
};

function pagesOf(layouts: RawLayouts): LayoutPage[] {
  return Object.entries(layouts).map(([name, { data }]) => ({
    name,
    hidden: data.hidden,
    components: data.layout,
  }));
}

function instanceFacts(test: TestFile): InstanceFacts | null {
  if (test.stateless) {
    return null;
  }
  const instance = { ...mockInstance, ...test.instance };
  const owner = instance.instanceOwner as Record<string, unknown>;
  const dataTypes = [
    ...instance.data,
    ...(test.instanceDataElements ?? []),
    ...(test.dataModels ?? []).map(({ dataElement }) => dataElement),
  ].map(({ dataType }) => dataType);
  return {
    id: instance.id,
    appId: instance.appId,
    partyId: String(owner.partyId),
    partyType: owner.organisationNumber
      ? 'org'
      : owner.personNumber
        ? 'person'
        : owner.username
          ? 'selfIdentified'
          : 'unknown',
    ownerName: (owner.party as { name?: string } | undefined)?.name,
    dataTypes: dataTypes.includes(DEFAULT_DATA_TYPE)
      ? dataTypes
      : [...dataTypes, DEFAULT_DATA_TYPE],
  };
}

function taskFacts(test: TestFile): TaskFacts {
  const task = {
    elementId: 'Task_1',
    read: true,
    write: true,
    ...test.process?.currentTask,
    ...test.permissions,
  };
  return {
    taskId: task.elementId,
    read: Boolean(task.read),
    write: Boolean(task.write),
    actions: task.actions ?? {},
  };
}

function factsFor(test: TestFile): Facts {
  const layout = createLayout(pagesOf(test.layouts ?? defaultLayouts), DEFAULT_DATA_TYPE);
  const models = test.dataModels
    ? Object.fromEntries(
        test.dataModels.map(({ dataElement, data }) => [dataElement.dataType, data]),
      )
    : { [DEFAULT_DATA_TYPE]: test.dataModel ?? {} };
  const { component, rowIndices = [] } = test.context ?? {};
  const language = test.profileSettings?.language ?? DEFAULT_LANGUAGE;
  return {
    data: { defaultDataType: DEFAULT_DATA_TYPE, models },
    layout,
    location: component ? rowLocation(layout, component, rowIndices) : undefined,
    currentPage: test.context?.currentLayout ?? DEFAULT_PAGE,
    instance: instanceFacts(test),
    task: taskFacts(test),
    frontendSettings: test.frontendSettings ?? {},
    textResources: test.textResources ?? [],
    builtInTexts: getLanguageFromCode(language) as Record<string, unknown>,
    language,
    options: Object.fromEntries(
      Object.entries(test.codeLists ?? {}).map(([id, options]) => [
        id,
        options.map((option) => ({ ...option, value: String(option.value) })),
      ]),
    ),
    externalApis: test.externalApis?.data ?? {},
    positionalArguments: test.positionalArguments,
    valueArguments: test.valueArguments,
  };
}

function casesOf(test: TestFile): Case[] {
  const main =
    test.expression === undefined
      ? []
      : [
          {
            expression: test.expression,
            expects: test.expects,
            expectsFailure: test.expectsFailure,
          },
        ];
  return [...main, ...(test.testCases ?? [])];
}

function outcomeOf(expression: unknown, facts: Facts): { value?: unknown; error?: string } {
  try {
    const value = evaluate(expression, facts);
    return isUnknown(value)
      ? { error: `Unknown: ${value.reason}` }
      : { value: JSON.parse(JSON.stringify(value)) };
  } catch (error) {
    if (error instanceof ExpressionError) {
      return { error: error.message };
    }
    throw error;
  }
}

function asExpectedContexts(instances: ComponentInstance[]): ExpectedContext[] {
  return instances.map(({ id, page, rowIndices, children }) => ({
    component: id,
    currentLayout: page,
    ...(rowIndices.length > 0 ? { rowIndices } : {}),
    ...(children.length > 0 ? { children: asExpectedContexts(children) } : {}),
  }));
}

const byComponent = (a: ExpectedContext, b: ExpectedContext) =>
  a.component.localeCompare(b.component);

const files = jsonFilesIn(suiteRoot).map((file) => ({
  path: relative(suiteRoot, file),
  test: load(file),
}));

const disabledForFrontend =
  'disabled for app-frontend in the suite, and the oracle follows app-frontend';

describe('shared expression tests', () => {
  for (const { path, test } of files.filter(({ path }) => !path.startsWith('context-lists'))) {
    describe(path, () => {
      for (const testCase of casesOf(test)) {
        const title = testCase.name ?? JSON.stringify(testCase.expression);
        if (test.disabledFrontend) {
          it.skip(`${title} (${disabledForFrontend})`);
          continue;
        }
        it(title, () => {
          const outcome = outcomeOf(testCase.expression, factsFor(test));
          if (undecidedCases[path]) {
            expect(outcome.error).toMatch(/^Unknown: /);
          } else if (testCase.expectsFailure !== undefined) {
            expect(outcome.error).toContain(testCase.expectsFailure);
          } else {
            expect(outcome.error).toBeUndefined();
            expect(outcome.value).toEqual(testCase.expects);
          }
        });
      }
    });
  }

  for (const { path, test } of files.filter(({ path }) => path.startsWith('context-lists'))) {
    if (test.disabledFrontend) {
      it.skip(`${path} (${disabledForFrontend})`);
      continue;
    }
    it(path, () => {
      const facts = factsFor(test);
      const tree = componentTree(facts.layout!, facts.data!.models);
      const contexts = Object.entries(tree).map(([page, instances]) => ({
        component: page,
        currentLayout: page,
        children: asExpectedContexts(instances),
      }));
      expect(contexts.sort(byComponent)).toEqual(test.expectedContexts!.sort(byComponent));
    });
  }
});
