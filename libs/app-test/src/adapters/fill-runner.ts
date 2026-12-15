import type { Browser } from '@playwright/test';

import {
  type AppMap,
  dataModelSchema,
  expressionValidationsOf,
  layoutSetForTask,
} from '../domain/app-map/app-map.ts';
import type { LayoutSetMap } from '../domain/app-map/app-map.ts';
import type { Finding } from '../domain/app-map/findings.ts';
import { evaluateProperty } from '../domain/expressions/evaluate.ts';
import type { Facts } from '../domain/expressions/facts.ts';
import { type FieldValue, withField } from '../domain/form-data.ts';
import { rulesOf } from '../domain/layout/components.ts';
import { type LayoutComponent, repeatingBindingKey } from '../domain/layout/layout.ts';
import { readField } from '../domain/layout/data-reference.ts';
import type { RuleFunctionRunner } from '../domain/oracle/legacy-rules.ts';
import { visibilityOf } from '../domain/oracle/visibility.ts';
import { componentsBoundTo } from '../domain/oracle/explain.ts';
import { type ComponentCheck, type PageCheck, planSmoke } from '../domain/smoke-plan.ts';
import { generateValue, type ValueSource } from '../domain/test-data/generate.ts';
import { type SchemaNode, schemaAt, typeOf } from '../domain/test-data/schema.ts';
import { datesIn, withDeclaredLimits } from '../domain/test-data/declared-limits.ts';
import { valueRules } from '../domain/test-data/expression-validations.ts';
import { testFileFor } from '../domain/test-data/test-file.ts';
import { appText } from '../domain/user-actions.ts';
import { appMap } from './app-directory.ts';
import { AppSession, type SessionOptions } from './app-session.ts';
import { appFrontend } from './app-frontend.ts';
import { type Evidence, screenshotChecked } from './evidence.ts';
import { runSteps } from './scenario-runner.ts';
import { type ComponentResult, componentResults } from './smoke-runner.ts';

/** A component as a report names it. */
export interface ComponentRef {
  id: string;
  type: string;
  label?: string;
}

/** One field the test filled in, and what the app showed or hid because of it. */
export interface FillEvent extends ComponentRef {
  field: string;
  value?: FieldValue;
  /** The text the user sees for the value, such as `Ja` for the option `true`. */
  valueText?: string;
  /** Where the value came from: an option, the data model's type or pattern, or what the field is about. */
  source?: ValueSource;
  /** What the field was taken to be, such as `email`, when `source` is `kind`. */
  kind?: string;
  /** 0 for the first value tried, higher when the app refused the earlier ones. */
  attempt: number;
  /**
   * How the value got in: typed and chosen in the browser as a user does, saved through the app's API for a component
   * the test cannot fill in yet, or uploaded as a file.
   */
  via: 'browser' | 'api' | 'upload';
  /** The values saved through the API, by binding, such as `zipCode`, when `via` is `api`. */
  values?: Record<string, unknown>;
  /** Why the field could not be filled in. */
  error?: string;
  appeared: ComponentRef[];
  disappeared: ComponentRef[];
}

/** How the test left a page: with Next, by submitting the task, or not at all. */
export interface FillMove {
  action: 'next' | 'submit' | 'none';
  ok: boolean;
  /** How many times the test tried, with new values after the app's validation stopped it. */
  attempts: number;
  /** The app's validation messages from the last attempt that it stopped. */
  messages?: string[];
  error?: string;
  /** Where the move led: the next page, or the task the process went on to. */
  to?: string;
}

export interface FillPage {
  page: string;
  label?: string;
  task?: string;
  filled: FillEvent[];
  /** Every component on the page after filling in, what the oracle expected and whether the app did so. */
  components: ComponentResult[];
  /** Console errors and 5xx responses while the page was filled in and checked. */
  problems: string[];
  screenshot?: string;
  move: FillMove;
}

export type FillOutcome = 'process-ended' | 'submitted' | 'blocked' | 'stuck' | 'error';

export interface FillReport {
  kind: 'fill';
  app: string;
  appDir: string;
  /** The test filled in every page, submitted, and the app showed and hid what the oracle expected throughout. */
  ok: boolean;
  seconds: number;
  party?: string;
  instance?: string;
  pages: FillPage[];
  /**
   * How far the test got: the process ended, the task was submitted and the process went on to a task the test
   * cannot fill in, validation blocked it, it found no way on, or it broke.
   */
  outcome: FillOutcome;
  /** The task the process went on to when the test stopped there. */
  endedIn?: string;
  findings: Finding[];
  fatal?: string;
}

const MAX_PAGE_VISITS = 40;
const MAX_FILL_ROUNDS = 4;
const MAX_RETRIES = 2;

interface Oracle {
  set: LayoutSetMap;
  facts: Facts;
  runLegacyRule?: RuleFunctionRunner;
}

const refOf = (check: ComponentCheck): ComponentRef => ({
  id: check.renderedId,
  type: check.type,
  ...(check.label ? { label: check.label } : {}),
});

function pageCheck({ set, facts, runLegacyRule }: Oracle, page: string): PageCheck | undefined {
  return planSmoke(set, facts, runLegacyRule).find((check) => check.page === page);
}

function visibleOn(oracle: Oracle, page: string): Map<string, ComponentRef> {
  const check = pageCheck(oracle, page);
  return new Map(
    (check?.components ?? [])
      .filter((component) => component.visible === true)
      .map((component) => [component.renderedId, refOf(component)]),
  );
}

/** Words for the bindings of components such as Address, so a value can be made for what each one is. */
const bindingWords: Record<string, string> = {
  address: 'adresse',
  zipCode: 'postnummer',
  postPlace: 'poststed',
  careOf: 'c/o',
  houseNumber: 'bolignummer',
};

/** The file endings a FileUpload limits uploads to, which app-frontend checks only when `hasCustomFileEndings` is set. */
function customFileEndings(component: LayoutComponent): string[] | undefined {
  const endings = component.validFileEndings as string | string[] | undefined;
  if (component.hasCustomFileEndings !== true || endings === undefined) {
    return undefined;
  }
  return typeof endings === 'string' ? endings.split(',') : endings;
}

// The most rows of a repeating group the test fills in.
const MAX_ROWS = 5;

const isEmpty = (value: unknown) => value === null || value === undefined || value === '';

/** The fields on the page a user would fill in now: shown, fillable, not read-only, outside repeating groups, empty. */
function fillable(
  { set, facts }: Oracle,
  check: PageCheck,
): { check: ComponentCheck; field: string }[] {
  const data = facts.data?.models[set.dataType];
  return check.components.flatMap((component) => {
    const layoutComponent = set.layout.component(component.id);
    const binding = layoutComponent && set.layout.binding(layoutComponent);
    const readOnly =
      evaluateProperty(layoutComponent?.readOnly, facts, 'boolean', false).value === true;
    const fillableHere =
      component.visible === true &&
      component.renderedId === component.id &&
      rulesOf(component.type).fill !== undefined &&
      binding !== undefined &&
      binding.dataType === set.dataType &&
      !readOnly &&
      isEmpty(readField(data, binding.field));
    return fillableHere && binding ? [{ check: component, field: binding.field }] : [];
  });
}

const messageOf = (error: unknown) =>
  error instanceof Error ? error.message.split('\nCall log:')[0].trim() : String(error);

class FillRun {
  readonly report: FillReport;
  readonly #session: AppSession;
  readonly #map: AppMap;
  readonly #evidence?: Evidence;

  constructor(session: AppSession, map: AppMap, report: FillReport, evidence?: Evidence) {
    this.#session = session;
    this.#map = map;
    this.report = report;
    this.#evidence = evidence;
  }

  /**
   * Fills in a field with the value for the attempt, if it is still shown: an earlier answer on the page can have hidden
   * it. Returns undefined when it was not shown any more.
   */
  async #fill(
    page: string,
    componentId: string,
    field: string,
    attempt: number,
  ): Promise<FillEvent | undefined> {
    const oracle = await this.#session.oracle();
    const before = visibleOn(oracle, page);
    const check = pageCheck(oracle, page)?.components.find(
      (candidate) => candidate.renderedId === componentId,
    );
    if (!check || !before.has(componentId)) {
      return undefined;
    }
    const component = oracle.set.layout.component(check.id)!;
    const schemaRoot = dataModelSchema(this.#map, oracle.set.dataType) as SchemaNode | undefined;
    const kind = rulesOf(check.type).fill;
    const options =
      kind === 'radio' || kind === 'checkboxes' || kind === 'dropdown'
        ? await this.#session.optionsOf(component).catch(() => [])
        : undefined;
    const generated = generateValue({
      componentType: check.type,
      component: withDeclaredLimits(component, oracle.facts),
      field,
      label: check.label,
      schema: schemaRoot ? schemaAt(schemaRoot, field) : undefined,
      options,
      attempt,
      businessRegister: this.#map.businessRegister,
      datesInForm: [...new Set(datesIn(oracle.facts.data?.models[oracle.set.dataType]))],
      rules: valueRules(
        expressionValidationsOf(this.#map, oracle.set.dataType),
        field,
        oracle.facts,
        oracle.set.dataType,
      ),
    });
    const event: FillEvent = {
      ...refOf(check),
      field,
      attempt,
      via: 'browser',
      appeared: [],
      disappeared: [],
    };
    if (!generated) {
      return {
        ...event,
        error: 'No value could be made: the options or the type of the field are not known',
      };
    }
    Object.assign(event, generated);
    const chosen = (Array.isArray(generated.value) ? generated.value : [generated.value]).map(
      String,
    );
    const texts = (options ?? [])
      .filter((option) => chosen.includes(String(option.value)))
      .map((option) => appText(String(option.label), oracle.facts) ?? String(option.label));
    if (texts.length > 0) {
      event.valueText = texts.join(', ');
    }
    try {
      await this.#session.fill(field, generated.value);
    } catch (error) {
      return { ...event, error: messageOf(error) };
    }
    const after = visibleOn(await this.#session.oracle(), page);
    event.appeared = [...after].filter(([id]) => !before.has(id)).map(([, ref]) => ref);
    event.disappeared = [...before].filter(([id]) => !after.has(id)).map(([, ref]) => ref);
    return event;
  }

  async #fillRounds(page: string, filled: FillEvent[], tried: Set<string>) {
    for (let round = 0; round < MAX_FILL_ROUNDS; round += 1) {
      const oracle = await this.#session.oracle();
      const check = pageCheck(oracle, page);
      const next = check ? fillable(oracle, check).filter(({ field }) => !tried.has(field)) : [];
      if (next.length === 0) {
        return;
      }
      for (const { check: component, field } of next) {
        tried.add(field);
        const event = await this.#fill(page, component.renderedId, field, 0);
        if (event) {
          filled.push(event);
        }
      }
    }
  }

  async #fillPage(page: string, filled: FillEvent[]) {
    const tried = new Set<string>();
    await this.#fillRounds(page, filled, tried);
    for (const extra of [
      ...(await this.#extras(page, tried)),
      ...(await this.#rows(page, tried)),
      ...(await this.#subforms(page)),
    ]) {
      filled.push(await extra());
    }
    await this.#fillRounds(page, filled, tried);
  }

  /**
   * What the test does on the page besides filling in fields as a user does: saves through the API the fields of shown
   * components it cannot fill in, and the empty fields of required read-only ones, and uploads to each shown
   * FileUpload as many files as it needs.
   */
  async #extras(page: string, tried: Set<string>): Promise<(() => Promise<FillEvent>)[]> {
    const oracle = await this.#session.oracle();
    const { set, facts } = oracle;
    const data = facts.data?.models[set.dataType];
    const schemaRoot = dataModelSchema(this.#map, set.dataType) as SchemaNode | undefined;
    const shown = (pageCheck(oracle, page)?.components ?? []).filter(
      (check) => check.visible === true && check.renderedId === check.id,
    );
    const extras: (() => Promise<FillEvent>)[] = [];
    for (const check of shown) {
      const component = set.layout.component(check.id)!;
      const readOnly = evaluateProperty(component.readOnly, facts, 'boolean', false).value === true;
      const required = evaluateProperty(component.required, facts, 'boolean', false).value === true;
      const upload = check.type === 'FileUpload' || check.type === 'FileUploadWithTag';
      // A required field the user cannot change is empty here because the app fills it in from a register or a
      // prefill that is not there locally, so the test saves a value in its place.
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
        const tags =
          check.type === 'FileUploadWithTag'
            ? (await this.#session.optionsOf(component).catch(() => [])).length
            : 0;
        const most = Number(component.maxNumberOfAttachments ?? Infinity);
        const wanted = Math.min(
          Math.max(1, typeof minimum === 'number' ? minimum : 1, tags),
          Number.isFinite(most) && most > 0 ? most : Infinity,
        );
        const needed = wanted - uploaded;
        if (needed > 0) {
          extras.push(() => this.#upload(page, check, component, needed));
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
          ({ reference }) =>
            reference !== undefined &&
            reference.dataType === set.dataType &&
            isEmpty(readField(data, reference.field)) &&
            !tried.has(reference.field),
        );
      if (bindings.length === 0) {
        continue;
      }
      const options = /Select|Likert|Dropdown|RadioButtons|Checkboxes/.test(check.type)
        ? await this.#session.optionsOf(component).catch(() => [])
        : undefined;
      const values: Record<string, unknown> = {};
      for (const { key, reference } of bindings) {
        tried.add(reference!.field);
        const generated = generateValue({
          componentType: options
            ? 'Dropdown'
            : check.type === 'Datepicker'
              ? 'Datepicker'
              : 'Input',
          component: withDeclaredLimits(component, facts),
          field: reference!.field,
          label: `${check.label ?? ''} ${bindingWords[key] ?? key}`,
          schema: schemaRoot ? schemaAt(schemaRoot, reference!.field) : undefined,
          options,
          attempt: 0,
          businessRegister: this.#map.businessRegister,
          datesInForm: [...new Set(datesIn(data))],
          rules: valueRules(
            expressionValidationsOf(this.#map, set.dataType),
            reference!.field,
            facts,
            set.dataType,
          ),
        });
        if (generated) {
          values[reference!.field] = generated.value;
        }
      }
      if (Object.keys(values).length > 0) {
        extras.push(() => this.#saveThroughApi(page, check, values, bindings));
      }
    }
    return extras;
  }

  /**
   * Rows of the shown repeating groups, saved through the API since the test does not open rows as a user does: a
   * first row, with every field it shows, when the group asks for at least one and has none, and the required fields
   * left empty in the rows there are. Whether a field is required or hidden is decided in its row.
   */
  async #rows(page: string, tried: Set<string>): Promise<(() => Promise<FillEvent>)[]> {
    const oracle = await this.#session.oracle();
    const { set, facts } = oracle;
    const data = facts.data?.models[set.dataType];
    const schemaRoot = dataModelSchema(this.#map, set.dataType) as SchemaNode | undefined;
    const rules = expressionValidationsOf(this.#map, set.dataType);
    const groups = (pageCheck(oracle, page)?.components ?? []).filter(
      (check) =>
        check.visible === true &&
        check.renderedId === check.id &&
        repeatingBindingKey(set.layout.component(check.id)!) === 'group',
    );
    const extras: (() => Promise<FillEvent>)[] = [];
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
          if (!child || repeatingBindingKey(child) || /FileUpload|ImageUpload/.test(child.type)) {
            continue;
          }
          const required =
            evaluateProperty(child.required, rowFacts, 'boolean', false).value === true;
          const hidden = visibilityOf({ ...oracle, facts: rowFacts }, childId).visible === false;
          // A new row gets every field it shows, an existing row only the required ones left empty.
          if (hidden || (count > 0 && !required)) {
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
            const options = /Dropdown|RadioButtons|Checkboxes|Select/.test(child.type)
              ? await this.#session.optionsOf(child).catch(() => [])
              : undefined;
            const title = (child.textResourceBindings as { title?: string } | undefined)?.title;
            const generated = generateValue({
              componentType: options
                ? child.type
                : child.type === 'Datepicker'
                  ? 'Datepicker'
                  : 'Input',
              component: withDeclaredLimits(child, rowFacts),
              field,
              label: appText(title, facts) ?? title,
              schema: schemaRoot ? schemaAt(schemaRoot, field) : undefined,
              options,
              attempt: 0,
              businessRegister: this.#map.businessRegister,
              datesInForm: [...new Set(datesIn(data))],
              rules: valueRules(rules, field, rowFacts, set.dataType),
            });
            if (generated) {
              values[field] = generated.value;
            }
          }
        }
      }
      if (count === 0 && rows.length > 0 && Object.keys(values).length === 0) {
        values[`${group.field}[0]`] = {};
      }
      if (Object.keys(values).length > 0) {
        const bindings = Object.keys(values).map((field) => ({ key: field, reference: { field } }));
        extras.push(() => this.#saveThroughApi(page, check, values, bindings));
      }
    }
    return extras;
  }

  /**
   * Entries of the shown subforms whose data type asks for at least one (`minCount` in applicationmetadata.json) and
   * has none. Each is added through the API as app-frontend adds one, with the fields its own layout set requires
   * filled in, decided with the entry's own data as it is built.
   */
  async #subforms(page: string): Promise<(() => Promise<FillEvent>)[]> {
    const oracle = await this.#session.oracle();
    const { set, facts } = oracle;
    const shown = (pageCheck(oracle, page)?.components ?? []).filter(
      (check) =>
        check.visible === true && check.renderedId === check.id && check.type === 'Subform',
    );
    const extras: (() => Promise<FillEvent>)[] = [];
    for (const check of shown) {
      const component = set.layout.component(check.id)!;
      const subform = this.#map.layoutSets.find((other) => other.id === component.layoutSet);
      if (!subform) {
        continue;
      }
      const { dataType } = subform;
      const minCount =
        this.#map.metadata.dataTypes?.find((type) => type.id === dataType)?.minCount ?? 0;
      const entries = facts.instance?.dataTypes.filter((type) => type === dataType).length ?? 0;
      if (entries > 0) {
        // An entry the app made, such as at instantiation: the required fields it left empty are filled in.
        const existing = await this.#session.dataOf(dataType).catch(() => undefined);
        if (!existing) {
          continue;
        }
        const data = await this.#subformData(subform, facts, existing);
        if (JSON.stringify(data) === JSON.stringify(existing)) {
          continue;
        }
        extras.push(async () => {
          const event: FillEvent = {
            ...refOf(check),
            field: dataType,
            attempt: 0,
            via: 'api',
            values: data,
            appeared: [],
            disappeared: [],
          };
          try {
            await this.#session.replaceData(dataType, data);
          } catch (error) {
            return { ...event, error: messageOf(error) };
          }
          return event;
        });
        continue;
      }
      if (minCount < 1) {
        continue;
      }
      const data = await this.#subformData(subform, facts);
      extras.push(async () => {
        const event: FillEvent = {
          ...refOf(check),
          field: dataType,
          attempt: 0,
          via: 'api',
          values: data,
          appeared: [],
          disappeared: [],
        };
        try {
          await this.#session.addSubformEntry(dataType, data);
        } catch (error) {
          return { ...event, error: messageOf(error) };
        }
        return event;
      });
    }
    return extras;
  }

  /**
   * The data for a subform entry: a value in each field its layout set shows and requires and the entry leaves empty,
   * page by page, starting from the entry's data.
   */
  async #subformData(
    subform: LayoutSetMap,
    facts: Facts,
    start: Record<string, unknown> = {},
  ): Promise<Record<string, unknown>> {
    const schemaRoot = dataModelSchema(this.#map, subform.dataType) as SchemaNode | undefined;
    const rules = expressionValidationsOf(this.#map, subform.dataType);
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
        const required =
          evaluateProperty(component.required, entryFacts, 'boolean', false).value === true;
        const hidden =
          visibilityOf({ set: subform, facts: entryFacts }, component.id).visible === false;
        if (!required || hidden || repeatingBindingKey(component)) {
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
          const options = /Dropdown|RadioButtons|Checkboxes|Select/.test(component.type)
            ? await this.#session.optionsOf(component).catch(() => [])
            : undefined;
          const title = (component.textResourceBindings as { title?: string } | undefined)?.title;
          const generated = generateValue({
            componentType: options
              ? component.type
              : component.type === 'Datepicker'
                ? 'Datepicker'
                : 'Input',
            component: withDeclaredLimits(component, entryFacts),
            field: reference.field,
            label: appText(title, facts) ?? title,
            schema: schemaRoot ? schemaAt(schemaRoot, reference.field) : undefined,
            options,
            attempt: 0,
            businessRegister: this.#map.businessRegister,
            datesInForm: [...new Set(datesIn(data))],
            rules: valueRules(rules, reference.field, entryFacts, subform.dataType),
          });
          if (generated) {
            data = withField(data, reference.field, generated.value);
          }
        }
      }
    }
    return data;
  }

  async #saveThroughApi(
    page: string,
    check: ComponentCheck,
    values: Record<string, unknown>,
    bindings: { key: string; reference?: { field: string } }[],
  ): Promise<FillEvent> {
    const before = visibleOn(await this.#session.oracle(), page);
    const byKey = Object.fromEntries(
      bindings
        .filter(({ reference }) => reference && reference.field in values)
        .map(({ key, reference }) => [key, values[reference!.field]]),
    );
    const event: FillEvent = {
      ...refOf(check),
      field: Object.keys(values).join(', '),
      attempt: 0,
      via: 'api',
      values: byKey,
      appeared: [],
      disappeared: [],
    };
    try {
      await this.#session.saveFields(values);
    } catch (error) {
      return { ...event, error: messageOf(error) };
    }
    const after = visibleOn(await this.#session.oracle(), page);
    event.appeared = [...after].filter(([id]) => !before.has(id)).map(([, ref]) => ref);
    event.disappeared = [...before].filter(([id]) => !after.has(id)).map(([, ref]) => ref);
    return event;
  }

  async #upload(
    page: string,
    check: ComponentCheck,
    component: LayoutComponent,
    count: number,
  ): Promise<FillEvent> {
    const allowed =
      this.#map.metadata.dataTypes?.find((type) => type.id === check.id)?.allowedContentTypes ?? [];
    const file = testFileFor(allowed, customFileEndings(component));
    const event: FillEvent = {
      ...refOf(check),
      field: check.id,
      attempt: 0,
      via: 'upload',
      appeared: [],
      disappeared: [],
    };
    if (!file) {
      return {
        ...event,
        error: `No test file of a type the data type accepts: ${allowed.join(', ')}`,
      };
    }
    const files = Array.from({ length: count }, (_, index) =>
      index === 0 ? file : { ...file, name: file.name.replace('.', `-${index + 1}.`) },
    );
    event.value = files.map(({ name }) => name).join(', ');
    const before = visibleOn(await this.#session.oracle(), page);
    try {
      for (const each of files) {
        await this.#session.upload(check.renderedId, check.id, each);
      }
      // A FileUploadWithTag asks the user to choose a tag for each attachment after the upload.
      if (check.type === 'FileUploadWithTag') {
        const tags = await this.#session.tagAttachments(component, check.id);
        if (tags.length > 0) {
          event.valueText = `${event.value} (${[...new Set(tags)].join(', ')})`;
        }
      }
    } catch (error) {
      return { ...event, error: messageOf(error) };
    }
    const after = visibleOn(await this.#session.oracle(), page);
    event.appeared = [...after].filter(([id]) => !before.has(id)).map(([, ref]) => ref);
    event.disappeared = [...before].filter(([id]) => !after.has(id)).map(([, ref]) => ref);
    return event;
  }

  /** Whether app-frontend shows one of the validation messages inside the component, next to the field. */
  async #hasMessage(componentId: string, messages: string[]): Promise<boolean> {
    const text = await this.#session.page
      .locator(appFrontend.component(componentId))
      .first()
      .innerText({ timeout: 2_000 })
      .catch(() => '');
    return messages.some((message) => text.includes(message));
  }

  /**
   * Fills in again, with the next value, the text, number and date fields the app shows a validation message for.
   * Fields the app accepted and choices stay as they are, so the page keeps its shape.
   */
  async #refill(
    page: string,
    filled: FillEvent[],
    attempt: number,
    messages: string[],
  ): Promise<Set<string>> {
    const latest = new Map(
      filled.filter((event) => event.value !== undefined).map((event) => [event.id, event]),
    );
    const again: FillEvent[] = [];
    for (const event of latest.values()) {
      const textLike = ['text', 'textArea', 'date'].includes(rulesOf(event.type).fill ?? '');
      if (textLike && (await this.#hasMessage(event.id, messages))) {
        again.push(event);
      }
    }
    for (const earlier of again) {
      const event = await this.#fill(page, earlier.id, earlier.field, attempt);
      if (event) {
        filled.push(event);
      }
    }
    return new Set(again.map(({ field }) => field));
  }

  /**
   * Fills in again, with the next value, the fields the app's backend reports an error on. The backend names each
   * field by its path, so this reaches the rules the app has in its own code, fields in repeating rows and fields the
   * test saved through the API: a field filled in on the page is filled in there again, any other is saved through the
   * API with the value for the component bound to it.
   */
  async #retryInvalid(page: string, filled: FillEvent[], attempt: number, done: Set<string>) {
    const issues = await this.#session.invalidFields();
    const oracle = await this.#session.oracle();
    const { set, facts } = oracle;
    const fields = issues
      .filter(({ dataType }) => !dataType || dataType === set.dataType)
      .map(({ field }) => field)
      .filter((field) => !done.has(field));
    await this.#retryInOtherElements(
      page,
      filled,
      attempt,
      issues.filter(({ dataType }) => dataType && dataType !== set.dataType),
      facts,
    );
    const schemaRoot = dataModelSchema(this.#map, set.dataType) as SchemaNode | undefined;
    const rules = expressionValidationsOf(this.#map, set.dataType);
    const values: Record<string, unknown> = {};
    let saved: LayoutComponent | undefined;
    for (const field of fields) {
      const earlier = filled.findLast((event) => event.field === field && event.via === 'browser');
      if (earlier) {
        const event = await this.#fill(page, earlier.id, field, attempt);
        if (event) {
          filled.push(event);
        }
        continue;
      }
      const component = componentsBoundTo(set, field.replace(/\[\d+\]/g, ''))[0];
      if (!component || /FileUpload|ImageUpload/.test(component.type)) {
        continue;
      }
      const row = /^(.*\[\d+\])\./.exec(field)?.[1];
      const fieldFacts: Facts = row
        ? { ...facts, location: { dataType: set.dataType, field: row } }
        : facts;
      const options = /Dropdown|RadioButtons|Checkboxes|Select/.test(component.type)
        ? await this.#session.optionsOf(component).catch(() => [])
        : undefined;
      const title = (component.textResourceBindings as { title?: string } | undefined)?.title;
      const generated = generateValue({
        componentType: options
          ? component.type
          : component.type === 'Datepicker'
            ? 'Datepicker'
            : 'Input',
        component: withDeclaredLimits(component, fieldFacts),
        field,
        label: appText(title, facts) ?? title,
        schema: schemaRoot ? schemaAt(schemaRoot, field) : undefined,
        options,
        attempt,
        businessRegister: this.#map.businessRegister,
        datesInForm: [...new Set(datesIn(facts.data?.models[set.dataType]))],
        rules: valueRules(rules, field, fieldFacts, set.dataType),
      });
      if (generated) {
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
      const bindings = Object.keys(values).map((field) => ({ key: field, reference: { field } }));
      filled.push(await this.#saveThroughApi(page, check, values, bindings));
    }
  }

  /**
   * Fills in again, with the next value, fields the backend reports an error on in other data elements of the form,
   * such as a subform's entry: in that element's data, with the component its own layout set binds to the field.
   */
  async #retryInOtherElements(
    page: string,
    filled: FillEvent[],
    attempt: number,
    issues: { field: string; dataType?: string }[],
    facts: Facts,
  ) {
    const dataTypes = [...new Set(issues.map(({ dataType }) => dataType!))];
    for (const dataType of dataTypes) {
      const other = this.#map.layoutSets.find((candidate) => candidate.dataType === dataType);
      const existing = other
        ? await this.#session.dataOf(dataType).catch(() => undefined)
        : undefined;
      if (!other || !existing) {
        continue;
      }
      const schemaRoot = dataModelSchema(this.#map, dataType) as SchemaNode | undefined;
      const rules = expressionValidationsOf(this.#map, dataType);
      let data = existing;
      for (const { field } of issues.filter((issue) => issue.dataType === dataType)) {
        const component = componentsBoundTo(other, field.replace(/\[\d+\]/g, ''))[0];
        if (!component || /FileUpload|ImageUpload/.test(component.type)) {
          continue;
        }
        const otherFacts: Facts = {
          ...facts,
          layout: other.layout,
          data: { defaultDataType: dataType, models: { ...facts.data?.models, [dataType]: data } },
        };
        const options = /Dropdown|RadioButtons|Checkboxes|Select/.test(component.type)
          ? await this.#session.optionsOf(component).catch(() => [])
          : undefined;
        const title = (component.textResourceBindings as { title?: string } | undefined)?.title;
        const generated = generateValue({
          componentType: options
            ? component.type
            : component.type === 'Datepicker'
              ? 'Datepicker'
              : 'Input',
          component: withDeclaredLimits(component, otherFacts),
          field,
          label: appText(title, facts) ?? title,
          schema: schemaRoot ? schemaAt(schemaRoot, field) : undefined,
          options,
          attempt,
          businessRegister: this.#map.businessRegister,
          datesInForm: [...new Set(datesIn(data))],
          rules: valueRules(rules, field, otherFacts, dataType),
        });
        if (generated) {
          data = withField(data, field, generated.value);
        }
      }
      if (data === existing) {
        continue;
      }
      const event: FillEvent = {
        id: dataType,
        type: 'Subform',
        field: dataType,
        attempt,
        via: 'api',
        values: data,
        appeared: [],
        disappeared: [],
      };
      try {
        await this.#session.replaceData(dataType, data);
      } catch (error) {
        event.error = messageOf(error);
      }
      filled.push(event);
    }
  }

  async #move(
    action: FillMove['action'],
    page: string,
    filled: FillEvent[],
    hiddenButtons: string[] = [],
  ): Promise<FillMove> {
    if (action === 'none') {
      return {
        action,
        ok: false,
        attempts: 0,
        error:
          hiddenButtons.length > 0
            ? `The app hides the buttons that move on: ${hiddenButtons.join('; ')}`
            : 'The page has neither a Next button nor a button that submits',
      };
    }
    for (let attempt = 0; ; attempt += 1) {
      try {
        await (action === 'next' ? this.#session.next() : this.#session.submit());
        return { action, ok: true, attempts: attempt + 1 };
      } catch (error) {
        const message = messageOf(error);
        const blocked = /stopped with validation errors/.test(message);
        if (!blocked || attempt >= MAX_RETRIES) {
          const messages = blocked
            ? message
                .split('\n')
                .slice(1)
                .map((line) => line.trim())
                .filter(Boolean)
            : undefined;
          return {
            action,
            ok: false,
            attempts: attempt + 1,
            ...(messages ? { messages } : { error: message }),
          };
        }
        const messages = message
          .split('\n')
          .slice(1)
          .map((line) => line.trim())
          .filter(Boolean);
        const refilled = await this.#refill(page, filled, attempt + 1, messages);
        await this.#retryInvalid(page, filled, attempt + 1, refilled);
      }
    }
  }

  async run(): Promise<void> {
    let lastPage: string | undefined;
    for (let visit = 0; visit < MAX_PAGE_VISITS; visit += 1) {
      const oracle = await this.#session.oracle();
      const page = oracle.facts.currentPage!;
      const task = oracle.facts.task?.taskId;
      const problemsBefore = this.#session.problems.length;
      const filled: FillEvent[] = [];
      await this.#fillPage(page, filled);

      const settled = await this.#session.oracle();
      const check = pageCheck(settled, page);
      const expected = Object.fromEntries(
        (check?.components ?? [])
          .filter((component) => component.visible !== 'unknown')
          .map((component) => [component.renderedId, component.visible === true]),
      );
      let screenshot: string | undefined;
      const { steps } = await runSteps(this.#session, [{ components: expected }], async (step) => {
        if (this.#evidence) {
          const name = `${String(visit + 1).padStart(2, '0')}-${page}`;
          screenshot = await screenshotChecked(
            this.#session.page,
            this.#evidence,
            name,
            step.failures,
            expected,
          );
        }
      });
      const pageReport: FillPage = {
        page,
        ...(check?.label ? { label: check.label } : {}),
        ...(task ? { task } : {}),
        filled,
        components: check ? componentResults({ ...check, visible: true }, steps[0]) : [],
        problems: [...new Set(this.#session.problems.slice(problemsBefore))],
        ...(screenshot ? { screenshot } : {}),
        move: { action: 'none', ok: false, attempts: 0 },
      };
      this.report.pages.push(pageReport);

      const shownPages = planSmoke(settled.set, settled.facts, settled.runLegacyRule)
        .filter((candidate) => candidate.visible === true)
        .map((candidate) => candidate.page);
      const onPage = (type: string) =>
        check?.components.some(
          (component) => component.type === type && component.visible === true,
        );
      const isLast = shownPages.at(-1) === page;
      const action: FillMove['action'] =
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
      pageReport.move = await this.#move(action, page, filled, hiddenButtons);
      if (!pageReport.move.ok) {
        this.report.outcome = pageReport.move.messages
          ? 'blocked'
          : action === 'none'
            ? 'stuck'
            : 'error';
        return;
      }
      if (action === 'submit') {
        const state = await this.#session.processState();
        if (state.ended) {
          pageReport.move.to = 'the end of the process';
          this.report.outcome = 'process-ended';
          return;
        }
        pageReport.move.to = state.taskId;
        if (!state.taskId || !layoutSetForTask(this.#map, state.taskId) || state.taskId === task) {
          this.report.outcome = 'submitted';
          this.report.endedIn = state.taskId;
          return;
        }
      } else {
        const now = (await this.#session.oracle()).facts.currentPage;
        pageReport.move.to = now;
        if (now === page || now === lastPage) {
          this.report.outcome = 'stuck';
          pageReport.move.ok = false;
          pageReport.move.error = `Next did not lead to a new page: the test is on ${now}`;
          return;
        }
      }
      lastPage = page;
    }
    this.report.outcome = 'stuck';
    this.report.fatal = `The test visited ${MAX_PAGE_VISITS} pages without reaching the end`;
  }
}

/**
 * Starts the app in its own browser context and fills it in from start to end as a user would: on each page it
 * fills in what is shown with values made from the options and the data model, notes what appears and disappears,
 * checks what is shown against the oracle, and moves on with Next or submit, trying new values when validation stops
 * it. With `evidence`, it saves a screenshot of each page with what was checked outlined.
 */
export async function runFillThrough(
  browser: Browser,
  appDir: string,
  options: SessionOptions,
  evidence?: Evidence,
): Promise<FillReport> {
  const started = Date.now();
  const map = appMap(appDir);
  const report: FillReport = {
    kind: 'fill',
    app: map.id,
    appDir,
    ok: false,
    seconds: 0,
    pages: [],
    outcome: 'error',
    findings: map.findings,
  };
  // An app with its own frontend has no layouts: there is nothing the test can derive a test from.
  if (map.layoutSets.length === 0) {
    report.fatal = 'The app has no layouts in App/ui, so there is nothing to test it from';
    return report;
  }
  const context = await browser.newContext();
  try {
    const session = new AppSession(await context.newPage(), map, options);
    await session.start();
    report.party = `${session.party!.userId}.${session.party!.partyId}`;
    report.instance = `${session.route.partyId}/${session.route.instanceGuid}`;
    await new FillRun(session, map, report, evidence).run();
  } catch (error) {
    report.outcome = 'error';
    report.fatal = messageOf(error);
  } finally {
    await context.close();
    report.seconds = Math.round((Date.now() - started) / 100) / 10;
  }
  const consistent = report.pages.every(
    (page) =>
      page.components.every((component) => component.ok !== false) && page.problems.length === 0,
  );
  report.ok = (report.outcome === 'process-ended' || report.outcome === 'submitted') && consistent;
  return report;
}
