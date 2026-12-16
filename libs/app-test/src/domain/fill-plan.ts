import {
  type AppMap,
  dataModelSchema,
  expressionValidationsOf,
  type LayoutSetMap,
} from './app-map/app-map.ts';
import { evaluateProperty } from './expressions/evaluate.ts';
import type { Facts } from './expressions/facts.ts';
import { withField } from './form-data.ts';
import { rulesOf } from './layout/components.ts';
import { readField } from './layout/data-reference.ts';
import { type LayoutComponent, repeatingBindingKey } from './layout/layout.ts';
import { componentsBoundTo } from './oracle/explain.ts';
import { type Oracle, visibilityOf } from './oracle/visibility.ts';
import { type ComponentCheck, type PageCheck, planSmoke } from './smoke-plan.ts';
import { datesIn, withDeclaredLimits } from './test-data/declared-limits.ts';
import { valueRules } from './test-data/expression-validations.ts';
import { generateValue, type GeneratedValue } from './test-data/generate.ts';
import { type SchemaNode, schemaAt, typeOf } from './test-data/schema.ts';
import { type TestFile, testFileFor } from './test-data/test-file.ts';
import { appText } from './user-actions.ts';

/**
 * What the fill test decides, from the app map and the facts, about how to fill in a page and move on. Nothing here
 * talks to the app or the browser: the runner in src/adapters fetches what a plan needs, carries out its actions and
 * plans again from what came of them (docs/adr/0001).
 */

export type Options = { value: unknown; label: string }[];

/**
 * The options a component offers, as the app answers for them, or undefined when they have not been fetched. A plan
 * made without some options lists the components in `needs` of the lookup, so the runner can fetch them and plan again.
 */
export type OptionsOf = (component: LayoutComponent) => Options | undefined;

export interface FillContext {
  map: AppMap;
  oracle: Oracle;
  options: OptionsOf;
}

/** A component as a report names it. */
export interface ComponentRef {
  id: string;
  type: string;
  label?: string;
}

/** What the test does on a page besides filling in fields in the browser as a user does. */
export type FillAction =
  /** Saves the values through the app's API, by field, and reports them by the component's binding. */
  | {
      kind: 'save';
      check: ComponentCheck;
      values: Record<string, unknown>;
      byKey: Record<string, unknown>;
    }
  /** Uploads the files to a FileUpload, or says no test file has a type the data type accepts. */
  | {
      kind: 'upload';
      check: ComponentCheck;
      component: LayoutComponent;
      files?: TestFile[];
      allowed: string[];
    }
  /** Adds an entry to a subform, or replaces the data of one the app made, as app-frontend does. */
  | {
      kind: 'add-entry' | 'replace-data';
      check: ComponentCheck;
      dataType: string;
      data: Record<string, unknown>;
    };

/** How the test leaves a page: with Next, by submitting the task, or not at all. */
export type MoveAction = 'next' | 'submit' | 'none';

export type FillOutcome = 'process-ended' | 'submitted' | 'blocked' | 'stuck' | 'error';

/** The most times the test tries to move on with new values after the app's validation stopped it. */
export const MAX_MOVE_RETRIES = 2;
/** The most rows of a repeating group the test fills in. */
const MAX_ROWS = 5;

const OPTION_TYPES = /Dropdown|RadioButtons|Checkboxes|Select/;
const UPLOAD_TYPES = /FileUpload|ImageUpload/;

/** Words for the bindings of components such as Address, so a value can be made for what each one is. */
const bindingWords: Record<string, string> = {
  address: 'adresse',
  zipCode: 'postnummer',
  postPlace: 'poststed',
  careOf: 'c/o',
  houseNumber: 'bolignummer',
};

const isEmpty = (value: unknown) => value === null || value === undefined || value === '';
const isTrue = (expression: unknown, facts: Facts) =>
  evaluateProperty(expression, facts, 'boolean', false).value === true;
const titleOf = (component: LayoutComponent) =>
  (component.textResourceBindings as { title?: string } | undefined)?.title;

export const refOf = (check: ComponentCheck): ComponentRef => ({
  id: check.renderedId,
  type: check.type,
  ...(check.label ? { label: check.label } : {}),
});

export function pageCheck(
  { set, facts, runLegacyRule }: Oracle,
  page: string,
): PageCheck | undefined {
  return planSmoke(set, facts, runLegacyRule).find((check) => check.page === page);
}

/** The components the oracle says are shown on the page, by the id app-frontend renders them with. */
export function visibleOn(oracle: Oracle, page: string): Map<string, ComponentRef> {
  return new Map(
    (pageCheck(oracle, page)?.components ?? [])
      .filter((component) => component.visible === true)
      .map((component) => [component.renderedId, refOf(component)]),
  );
}

/** What appeared and disappeared on the page between two sets of shown components. */
export function shownChanges(
  before: Map<string, ComponentRef>,
  after: Map<string, ComponentRef>,
): { appeared: ComponentRef[]; disappeared: ComponentRef[] } {
  return {
    appeared: [...after].filter(([id]) => !before.has(id)).map(([, ref]) => ref),
    disappeared: [...before].filter(([id]) => !after.has(id)).map(([, ref]) => ref),
  };
}

/** The shown components on the page outside repeating rows. */
const shownOn = (oracle: Oracle, page: string) =>
  (pageCheck(oracle, page)?.components ?? []).filter(
    (check) => check.visible === true && check.renderedId === check.id,
  );

/**
 * A value for a field, from what the component, the data model, the app's rules and the form so far say about it.
 * `facts` are the facts the field is decided in, such as in its repeating row or in a subform's entry.
 */
function valueFor(
  context: FillContext,
  request: {
    component: LayoutComponent;
    componentType: string;
    field: string;
    label?: string;
    facts: Facts;
    dataType: string;
    options?: Options;
    attempt: number;
    data: unknown;
  },
): GeneratedValue | undefined {
  const { map } = context;
  const schemaRoot = dataModelSchema(map, request.dataType) as SchemaNode | undefined;
  return generateValue({
    componentType: request.componentType,
    component: withDeclaredLimits(request.component, request.facts),
    field: request.field,
    label: request.label,
    schema: schemaRoot ? schemaAt(schemaRoot, request.field) : undefined,
    options: request.options,
    attempt: request.attempt,
    businessRegister: map.businessRegister,
    datesInForm: [...new Set(datesIn(request.data))],
    rules: valueRules(
      expressionValidationsOf(map, request.dataType),
      request.field,
      request.facts,
      request.dataType,
    ),
  });
}

/**
 * A value for a field the test saves through the API or fills in again after the backend refused it: with the
 * component's options when it has any, as a date for a Datepicker, and as text otherwise.
 */
function savedValueFor(
  context: FillContext,
  component: LayoutComponent,
  field: string,
  facts: Facts,
  dataType: string,
  data: unknown,
  attempt = 0,
): GeneratedValue | undefined | 'needs-options' {
  const options = OPTION_TYPES.test(component.type) ? context.options(component) : undefined;
  if (OPTION_TYPES.test(component.type) && !options) {
    return 'needs-options';
  }
  const title = titleOf(component);
  return valueFor(context, {
    component,
    componentType: options
      ? component.type
      : component.type === 'Datepicker'
        ? 'Datepicker'
        : 'Input',
    field,
    // The label is the app's text in the form's own facts, as the user reads it.
    label: appText(title, context.oracle.facts) ?? title,
    facts,
    dataType,
    options,
    attempt,
    data,
  });
}

/** The fields on the page a user would fill in now: shown, fillable, not read-only, outside repeating groups, empty. */
export function fillableFields(
  { set, facts }: Oracle,
  check: PageCheck,
): { check: ComponentCheck; field: string }[] {
  const data = facts.data?.models[set.dataType];
  return check.components.flatMap((component) => {
    const layoutComponent = set.layout.component(component.id);
    const binding = layoutComponent && set.layout.binding(layoutComponent);
    const fillableHere =
      component.visible === true &&
      component.renderedId === component.id &&
      rulesOf(component.type).fill !== undefined &&
      binding !== undefined &&
      binding.dataType === set.dataType &&
      !isTrue(layoutComponent?.readOnly, facts) &&
      isEmpty(readField(data, binding.field));
    return fillableHere && binding ? [{ check: component, field: binding.field }] : [];
  });
}

/** The fields to fill in next on the page, leaving out those tried already. */
export function nextFields(
  oracle: Oracle,
  page: string,
  tried: ReadonlySet<string>,
): { check: ComponentCheck; field: string }[] {
  const check = pageCheck(oracle, page);
  return check ? fillableFields(oracle, check).filter(({ field }) => !tried.has(field)) : [];
}

/** The components a field is filled in with in the browser need their options to choose from. */
const choosesAnOption = (type: string) => {
  const kind = rulesOf(type).fill;
  return kind === 'radio' || kind === 'checkboxes' || kind === 'dropdown';
};

export type BrowserFill =
  | { kind: 'gone' }
  | { kind: 'needs-options'; component: LayoutComponent }
  | {
      kind: 'fill';
      check: ComponentCheck;
      component: LayoutComponent;
      generated?: GeneratedValue;
      /** The text the user sees for the value, such as `Ja` for the option `true`. */
      valueText?: string;
    };

/**
 * The value to fill in a field with in the browser for the attempt, if the component is still shown: an earlier answer
 * on the page can have hidden it.
 */
export function planBrowserFill(
  context: FillContext,
  page: string,
  componentId: string,
  field: string,
  attempt: number,
): BrowserFill {
  const { oracle } = context;
  const check = pageCheck(oracle, page)?.components.find(
    (candidate) => candidate.renderedId === componentId,
  );
  if (!check || check.visible !== true) {
    return { kind: 'gone' };
  }
  const component = oracle.set.layout.component(check.id)!;
  const options = choosesAnOption(check.type) ? context.options(component) : undefined;
  if (choosesAnOption(check.type) && !options) {
    return { kind: 'needs-options', component };
  }
  const generated = valueFor(context, {
    component,
    componentType: check.type,
    field,
    label: check.label,
    facts: oracle.facts,
    dataType: oracle.set.dataType,
    options,
    attempt,
    data: oracle.facts.data?.models[oracle.set.dataType],
  });
  if (!generated) {
    return { kind: 'fill', check, component };
  }
  const chosen = (Array.isArray(generated.value) ? generated.value : [generated.value]).map(String);
  const texts = (options ?? [])
    .filter((option) => chosen.includes(String(option.value)))
    .map((option) => appText(String(option.label), oracle.facts) ?? String(option.label));
  return {
    kind: 'fill',
    check,
    component,
    generated,
    ...(texts.length > 0 ? { valueText: texts.join(', ') } : {}),
  };
}

/** The file endings a FileUpload limits uploads to, which app-frontend checks only when `hasCustomFileEndings` is set. */
function customFileEndings(component: LayoutComponent): string[] | undefined {
  const endings = component.validFileEndings as string | string[] | undefined;
  if (component.hasCustomFileEndings !== true || endings === undefined) {
    return undefined;
  }
  return typeof endings === 'string' ? endings.split(',') : endings;
}

/** The files to upload to a FileUpload: `count` of a type its data type accepts, each with its own name. */
function uploadAction(
  map: AppMap,
  check: ComponentCheck,
  component: LayoutComponent,
  count: number,
): FillAction {
  const allowed =
    map.metadata.dataTypes?.find((type) => type.id === check.id)?.allowedContentTypes ?? [];
  const file = testFileFor(allowed, customFileEndings(component));
  const files =
    file &&
    Array.from({ length: count }, (_, index) =>
      index === 0 ? file : { ...file, name: file.name.replace('.', `-${index + 1}.`) },
    );
  return { kind: 'upload', check, component, allowed, ...(files ? { files } : {}) };
}

/** A plan, and the components whose options it needs before it can be relied on. */
export interface Planned<T> {
  plan: T;
  needs: LayoutComponent[];
}

/**
 * What the test does on the page besides filling in fields as a user does: saves through the API the fields of shown
 * components it cannot fill in, and the empty fields of required read-only ones, and uploads to each shown FileUpload
 * as many files as it needs. The fields it plans for are added to `tried`.
 */
export function planExtras(
  context: FillContext,
  page: string,
  tried: Set<string>,
): Planned<FillAction[]> {
  const { map, oracle } = context;
  const { set, facts } = oracle;
  const data = facts.data?.models[set.dataType];
  const actions: FillAction[] = [];
  const needs: LayoutComponent[] = [];
  for (const check of shownOn(oracle, page)) {
    const component = set.layout.component(check.id)!;
    const readOnly = isTrue(component.readOnly, facts);
    const required = isTrue(component.required, facts);
    const upload = check.type === 'FileUpload' || check.type === 'FileUploadWithTag';
    // A required field the user cannot change is empty here because the app fills it in from a register or a prefill
    // that is not there locally, so the test saves a value in its place.
    if (readOnly && (!required || upload)) {
      continue;
    }
    if (upload) {
      const uploaded = facts.instance?.dataTypes.filter((type) => type === check.id).length ?? 0;
      const { value: minimum } = evaluateProperty(
        component.minNumberOfAttachments,
        facts,
        'number',
        1,
      );
      // With tags to choose, one attachment for each tag, for apps that want one of each, within the most allowed.
      let tags = 0;
      if (check.type === 'FileUploadWithTag') {
        const options = context.options(component);
        if (!options) {
          needs.push(component);
        }
        tags = options?.length ?? 0;
      }
      const most = Number(component.maxNumberOfAttachments ?? Infinity);
      const wanted = Math.min(
        Math.max(1, typeof minimum === 'number' ? minimum : 1, tags),
        Number.isFinite(most) && most > 0 ? most : Infinity,
      );
      if (wanted - uploaded > 0) {
        actions.push(uploadAction(map, check, component, wanted - uploaded));
      }
      continue;
    }
    if (!readOnly && rulesOf(check.type).fill !== undefined) {
      continue;
    }
    const bindings = Object.keys((component.dataModelBindings as Record<string, unknown>) ?? {})
      .filter((key) => key !== 'list' && key !== 'group')
      .map((key) => ({ key, reference: set.layout.binding(component, key) }))
      .filter(
        (binding): binding is { key: string; reference: { dataType: string; field: string } } =>
          binding.reference !== undefined &&
          binding.reference.dataType === set.dataType &&
          isEmpty(readField(data, binding.reference.field)) &&
          !tried.has(binding.reference.field),
      );
    if (bindings.length === 0) {
      continue;
    }
    const withOptions = /Select|Likert|Dropdown|RadioButtons|Checkboxes/.test(check.type);
    const options = withOptions ? context.options(component) : undefined;
    if (withOptions && !options) {
      needs.push(component);
    }
    const values: Record<string, unknown> = {};
    const byKey: Record<string, unknown> = {};
    for (const { key, reference } of bindings) {
      tried.add(reference.field);
      const generated = valueFor(context, {
        component,
        componentType: options ? 'Dropdown' : check.type === 'Datepicker' ? 'Datepicker' : 'Input',
        field: reference.field,
        label: `${check.label ?? ''} ${bindingWords[key] ?? key}`,
        facts,
        dataType: set.dataType,
        options,
        attempt: 0,
        data,
      });
      if (generated) {
        values[reference.field] = generated.value;
        byKey[key] = generated.value;
      }
    }
    if (Object.keys(values).length > 0) {
      actions.push({ kind: 'save', check, values, byKey });
    }
  }
  return { plan: actions, needs };
}

/**
 * Rows of the shown repeating groups, saved through the API since the test does not open rows as a user does: a first
 * row, with every field it shows, when the group asks for at least one and has none, and the required fields left
 * empty in the rows there are. Whether a field is required or hidden is decided in its row. The fields it plans for
 * are added to `tried`.
 */
export function planRows(
  context: FillContext,
  page: string,
  tried: Set<string>,
): Planned<FillAction[]> {
  const { map, oracle } = context;
  const { set, facts } = oracle;
  const data = facts.data?.models[set.dataType];
  const schemaRoot = dataModelSchema(map, set.dataType) as SchemaNode | undefined;
  const actions: FillAction[] = [];
  const needs: LayoutComponent[] = [];
  const groups = shownOn(oracle, page).filter(
    (check) => repeatingBindingKey(set.layout.component(check.id)!) === 'group',
  );
  for (const check of groups) {
    const component = set.layout.component(check.id)!;
    const group = set.layout.binding(component, 'group');
    if (!group || group.dataType !== set.dataType) {
      continue;
    }
    const existing = readField(data, group.field);
    const count = Array.isArray(existing) ? existing.length : 0;
    const { value: minimum } = evaluateProperty(component.minCount, facts, 'number', 0);
    const rows =
      count > 0
        ? [...Array(Math.min(count, MAX_ROWS)).keys()]
        : typeof minimum === 'number' && minimum >= 1
          ? [0]
          : [];
    const values: Record<string, unknown> = {};
    for (const row of rows) {
      const rowField = `${group.field}[${row}]`;
      const rowFacts: Facts = { ...facts, location: { dataType: set.dataType, field: rowField } };
      for (const childId of set.layout.childrenOf(component.id)) {
        const child = set.layout.component(childId);
        // Attachments in a row are uploaded, not saved as data, and a nested group has rows of its own.
        if (!child || repeatingBindingKey(child) || UPLOAD_TYPES.test(child.type)) {
          continue;
        }
        const hidden = visibilityOf({ ...oracle, facts: rowFacts }, childId).visible === false;
        // A new row gets every field it shows, an existing row only the required ones left empty.
        if (hidden || (count > 0 && !isTrue(child.required, rowFacts))) {
          continue;
        }
        for (const key of Object.keys(child.dataModelBindings ?? {})) {
          const reference = set.layout.binding(child, key);
          if (
            !reference ||
            reference.dataType !== set.dataType ||
            !reference.field.startsWith(`${group.field}.`)
          ) {
            continue;
          }
          const field = `${rowField}${reference.field.slice(group.field.length)}`;
          const schema = schemaRoot ? schemaAt(schemaRoot, field) : undefined;
          const list = schema !== undefined && typeOf(schema) === 'array';
          if (list || !isEmpty(readField(data, field)) || tried.has(field)) {
            continue;
          }
          tried.add(field);
          const generated = savedValueFor(context, child, field, rowFacts, set.dataType, data);
          if (generated === 'needs-options') {
            needs.push(child);
          } else if (generated) {
            values[field] = generated.value;
          }
        }
      }
    }
    if (count === 0 && rows.length > 0 && Object.keys(values).length === 0) {
      values[`${group.field}[0]`] = {};
    }
    if (Object.keys(values).length > 0) {
      actions.push({ kind: 'save', check, values, byKey: values });
    }
  }
  return { plan: actions, needs };
}

/** A shown subform on the page, with the layout set of its entries and how many entries the instance has. */
export interface SubformOnPage {
  check: ComponentCheck;
  subform: LayoutSetMap;
  entries: number;
  minCount: number;
}

/** The shown subforms on the page. The runner fetches the data of those with entries before it plans for them. */
export function subformsOn(
  { map, oracle }: Omit<FillContext, 'options'>,
  page: string,
): SubformOnPage[] {
  const { set, facts } = oracle;
  return shownOn(oracle, page)
    .filter((check) => check.type === 'Subform')
    .flatMap((check) => {
      const component = set.layout.component(check.id)!;
      const subform = map.layoutSets.find((other) => other.id === component.layoutSet);
      if (!subform) {
        return [];
      }
      const { dataType } = subform;
      return [
        {
          check,
          subform,
          entries: facts.instance?.dataTypes.filter((type) => type === dataType).length ?? 0,
          minCount: map.metadata.dataTypes?.find((type) => type.id === dataType)?.minCount ?? 0,
        },
      ];
    });
}

/**
 * The data for a subform entry: a value in each field its layout set shows and requires and the entry leaves empty,
 * page by page, starting from the entry's data.
 */
export function subformData(
  context: FillContext,
  subform: LayoutSetMap,
  start: Record<string, unknown> = {},
): Planned<Record<string, unknown>> {
  const { facts } = context.oracle;
  const needs: LayoutComponent[] = [];
  let data: Record<string, unknown> = start;
  const factsWith = (current: Record<string, unknown>): Facts => ({
    ...facts,
    layout: subform.layout,
    data: {
      defaultDataType: subform.dataType,
      models: { ...facts.data?.models, [subform.dataType]: current },
    },
  });
  for (const pageName of subform.pageOrder) {
    for (const component of subform.layout.page(pageName)?.components ?? []) {
      const entryFacts = factsWith(data);
      const hidden =
        visibilityOf({ set: subform, facts: entryFacts }, component.id).visible === false;
      if (!isTrue(component.required, entryFacts) || hidden || repeatingBindingKey(component)) {
        continue;
      }
      for (const key of Object.keys(component.dataModelBindings ?? {})) {
        const reference = subform.layout.binding(component, key);
        if (
          !reference ||
          reference.dataType !== subform.dataType ||
          !isEmpty(readField(data, reference.field))
        ) {
          continue;
        }
        const generated = savedValueFor(
          context,
          component,
          reference.field,
          entryFacts,
          subform.dataType,
          data,
        );
        if (generated === 'needs-options') {
          needs.push(component);
        } else if (generated) {
          data = withField(data, reference.field, generated.value);
        }
      }
    }
  }
  return { plan: data, needs };
}

/**
 * What to do with a shown subform: add an entry when its data type asks for at least one and has none, or fill in
 * the required fields an entry the app made left empty, such as at instantiation. `existing` is that entry's data.
 */
export function planSubform(
  context: FillContext,
  { check, subform, entries, minCount }: SubformOnPage,
  existing?: Record<string, unknown>,
): Planned<FillAction | undefined> {
  if (entries > 0) {
    if (!existing) {
      return { plan: undefined, needs: [] };
    }
    const { plan: data, needs } = subformData(context, subform, existing);
    const changed = JSON.stringify(data) !== JSON.stringify(existing);
    return {
      plan: changed ? { kind: 'replace-data', check, dataType: subform.dataType, data } : undefined,
      needs,
    };
  }
  if (minCount < 1) {
    return { plan: undefined, needs: [] };
  }
  const { plan: data, needs } = subformData(context, subform);
  return { plan: { kind: 'add-entry', check, dataType: subform.dataType, data }, needs };
}

/** A field the backend reports an error on, by its path in a data element. */
export interface InvalidField {
  field: string;
  dataType?: string;
}

/** What to fill in again after the backend refused fields of the form's own data type. */
export interface Retry {
  /** Fields filled in in the browser before, to fill in there again with the next value. */
  refill: { id: string; field: string }[];
  /** Any other field, saved through the API with the value for the component bound to it. */
  save?: FillAction;
}

/**
 * Fills in again, with the next value, the fields the app's backend reports an error on in the form's own data. The
 * backend names each field by its path, so this reaches the rules the app has in its own code, fields in repeating
 * rows and fields the test saved through the API. `filledInBrowser` is the last component each field was filled in
 * with in the browser, and fields in `done` were filled in again already.
 */
export function planRetry(
  context: FillContext,
  issues: InvalidField[],
  filledInBrowser: Map<string, string>,
  attempt: number,
  done: ReadonlySet<string>,
): Planned<Retry> {
  const { set, facts } = context.oracle;
  const needs: LayoutComponent[] = [];
  const retry: Retry = { refill: [] };
  const values: Record<string, unknown> = {};
  let saved: LayoutComponent | undefined;
  const fields = issues
    .filter(({ dataType }) => !dataType || dataType === set.dataType)
    .map(({ field }) => field)
    .filter((field) => !done.has(field));
  for (const field of fields) {
    const earlier = filledInBrowser.get(field);
    if (earlier) {
      retry.refill.push({ id: earlier, field });
      continue;
    }
    const component = componentsBoundTo(set, field.replace(/\[\d+\]/g, ''))[0];
    if (!component || UPLOAD_TYPES.test(component.type)) {
      continue;
    }
    const row = /^(.*\[\d+\])\./.exec(field)?.[1];
    const fieldFacts: Facts = row
      ? { ...facts, location: { dataType: set.dataType, field: row } }
      : facts;
    const generated = savedValueFor(
      context,
      component,
      field,
      fieldFacts,
      set.dataType,
      facts.data?.models[set.dataType],
      attempt,
    );
    if (generated === 'needs-options') {
      needs.push(component);
    } else if (generated) {
      values[field] = generated.value;
      saved ??= component;
    }
  }
  if (saved) {
    const check: ComponentCheck = {
      id: saved.id,
      renderedId: saved.id,
      type: saved.type,
      visible: true,
      rules: [],
    };
    retry.save = { kind: 'save', check, values, byKey: values };
  }
  return { plan: retry, needs };
}

/** The data types other than the form's own that the backend reports errors in, such as a subform's entries. */
export const otherDataTypes = ({ set }: Oracle, issues: InvalidField[]): string[] => [
  ...new Set(
    issues.flatMap(({ dataType }) => (dataType && dataType !== set.dataType ? [dataType] : [])),
  ),
];

/**
 * The data of an element of another data type with new values in the fields the backend reports errors on, with the
 * component its own layout set binds to each field. Undefined when there is nothing to change.
 */
export function planRetryIn(
  context: FillContext,
  dataType: string,
  existing: Record<string, unknown>,
  issues: InvalidField[],
  attempt: number,
): Planned<FillAction | undefined> {
  const { facts } = context.oracle;
  const other = context.map.layoutSets.find((candidate) => candidate.dataType === dataType);
  if (!other) {
    return { plan: undefined, needs: [] };
  }
  const needs: LayoutComponent[] = [];
  let data = existing;
  for (const { field } of issues.filter((issue) => issue.dataType === dataType)) {
    const component = componentsBoundTo(other, field.replace(/\[\d+\]/g, ''))[0];
    if (!component || UPLOAD_TYPES.test(component.type)) {
      continue;
    }
    const otherFacts: Facts = {
      ...facts,
      layout: other.layout,
      data: { defaultDataType: dataType, models: { ...facts.data?.models, [dataType]: data } },
    };
    const generated = savedValueFor(context, component, field, otherFacts, dataType, data, attempt);
    if (generated === 'needs-options') {
      needs.push(component);
    } else if (generated) {
      data = withField(data, field, generated.value);
    }
  }
  if (data === existing) {
    return { plan: undefined, needs };
  }
  const check: ComponentCheck = {
    id: dataType,
    renderedId: dataType,
    type: 'Subform',
    visible: true,
    rules: [],
  };
  return { plan: { kind: 'replace-data', check, dataType, data }, needs };
}

/** The fields the test fills in again after validation stopped it: text, number and date fields, not choices. */
export const refillsAfterMessage = (type: string): boolean =>
  ['text', 'textArea', 'date'].includes(rulesOf(type).fill ?? '');

/**
 * How to leave the page: Next when it is not the last shown page and has navigation buttons, then a button that
 * submits, then Next on the last page. With neither, the buttons the app hides, and the rule that hides each.
 */
export function chooseMove(
  oracle: Oracle,
  page: string,
): { action: MoveAction; hiddenButtons: string[] } {
  const check = pageCheck(oracle, page);
  const shownPages = planSmoke(oracle.set, oracle.facts, oracle.runLegacyRule)
    .filter((candidate) => candidate.visible === true)
    .map((candidate) => candidate.page);
  const onPage = (type: string) =>
    check?.components.some((component) => component.type === type && component.visible === true);
  const isLast = shownPages.at(-1) === page;
  const action: MoveAction =
    !isLast && onPage('NavigationButtons')
      ? 'next'
      : onPage('Button') || onPage('ActionButton')
        ? 'submit'
        : onPage('NavigationButtons')
          ? 'next'
          : 'none';
  // A Next or submit button the app hides, often because a call the app makes at the start failed locally.
  const hiddenButtons = (check?.components ?? [])
    .filter(
      (component) =>
        ['NavigationButtons', 'Button', 'ActionButton'].includes(component.type) &&
        component.visible !== true &&
        component.because,
    )
    .map((component) => `${component.id} is hidden by ${component.because}`);
  return { action, hiddenButtons };
}

/** Why the test cannot leave a page with no way to move on. */
export const noWayOn = (hiddenButtons: string[]): string =>
  hiddenButtons.length > 0
    ? `The app hides the buttons that move on: ${hiddenButtons.join('; ')}`
    : 'The page has neither a Next button nor a button that submits';

/**
 * The validation messages in the error the session throws when validation stops Next or submit, one per line after
 * the first. Undefined for any other error.
 */
export function validationMessages(message: string): string[] | undefined {
  if (!/stopped with validation errors/.test(message)) {
    return undefined;
  }
  return message
    .split('\n')
    .slice(1)
    .map((line) => line.trim())
    .filter(Boolean);
}

/** How the run ends when the test could not leave a page. */
export const outcomeOfFailedMove = (action: MoveAction, messages?: string[]): FillOutcome =>
  messages ? 'blocked' : action === 'none' ? 'stuck' : 'error';
