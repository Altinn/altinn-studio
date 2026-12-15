import {
  type ExpressionValidation,
  parseExpressionValidations,
} from '../test-data/expression-validations.ts';
import type { Option, TextResource } from '../expressions/facts.ts';
import { canonicalType } from '../layout/components.ts';
import {
  firstTaskIn,
  formDataAtInstantiation,
  type InstantiationPart,
  xmlRootsIn,
} from './instantiation.ts';
import {
  createLayout,
  type Layout,
  type LayoutComponent,
  type LayoutPage,
} from '../layout/layout.ts';
import { type LegacyRule, parseLegacyRules } from '../oracle/legacy-rules.ts';
import type { AppFiles, ApplicationMetadata, BusinessRegister, RawLayoutSet } from './app-files.ts';
import { findDefects, type Finding } from './findings.ts';

export interface LayoutSetMap {
  id: string;
  dataType: string;
  tasks: string[];
  /** The pages in the order the user sees them. Pages left out of the order are never shown. */
  pageOrder: string[];
  layout: Layout;
  legacyRules: LegacyRule[];
  /** RuleHandler.js, which the legacy rules call. Running it is up to the caller. */
  ruleHandlerSource?: string;
}

export interface AppMap {
  id: string;
  metadata: ApplicationMetadata;
  layoutSets: LayoutSetMap[];
  textResources: Record<string, TextResource[]>;
  codeLists: Record<string, Option[]>;
  policyXml?: string;
  /** The JSON Schemas of the data models, by file name without `.schema.json`. */
  dataModelSchemas: Record<string, unknown>;
  /** The expression validations of each data type, from `models/<data type>.validation.json`. */
  expressionValidations: Record<string, ExpressionValidation[]>;
  /** The Business Register the app looks organisation numbers up in, when the test could tell. */
  businessRegister?: BusinessRegister;
  /** Whether app-frontend routes with `#/`, as v4 does for Altinn.App v8 apps, when the test could tell. */
  routesWithHash?: boolean;
  /** Form data the app expects with the request that creates an instance, since it does not create it itself. */
  formDataAtInstantiation: InstantiationPart[];
  /** Defects in the app's configuration, found without running it. */
  findings: Finding[];
}

/** The JSON Schema of a data type: the file named after it, in any case, or the only schema the app has. */
export function dataModelSchema(map: AppMap, dataType: string): unknown {
  const schemas = Object.entries(map.dataModelSchemas);
  const named = schemas.find(([name]) => name.toLowerCase() === dataType.toLowerCase());
  return named?.[1] ?? (schemas.length === 1 ? schemas[0][1] : undefined);
}

/** The rules in the data type's `validation.json`, found by file name in any case. */
export function expressionValidationsOf(map: AppMap, dataType: string): ExpressionValidation[] {
  const named = Object.entries(map.expressionValidations).find(
    ([name]) => name.toLowerCase() === dataType.toLowerCase(),
  );
  return named?.[1] ?? [];
}

export function buildAppMap(files: AppFiles): AppMap {
  const layoutSets = files.layoutSets.map((set) => layoutSetMap(set, files.metadata));
  return {
    id: files.metadata.id,
    metadata: files.metadata,
    layoutSets,
    textResources: files.textResources,
    codeLists: files.codeLists,
    policyXml: files.policyXml,
    dataModelSchemas: files.dataModelSchemas ?? {},
    ...(files.businessRegister ? { businessRegister: files.businessRegister } : {}),
    ...(files.altinnAppMajor ? { routesWithHash: files.altinnAppMajor < 9 } : {}),
    expressionValidations: Object.fromEntries(
      Object.entries(files.expressionValidations ?? {}).map(([dataType, config]) => [
        dataType,
        parseExpressionValidations(config),
      ]),
    ),
    formDataAtInstantiation: formDataAtInstantiation(
      files.metadata,
      files.processXml ? firstTaskIn(files.processXml) : undefined,
      xmlRootsIn(files.code ?? []),
    ),
    findings: layoutSets.flatMap(findDefects),
  };
}

function layoutSetMap(set: RawLayoutSet, metadata: ApplicationMetadata): LayoutSetMap {
  const dataType =
    set.dataType ?? set.settings.defaultDataType ?? formDataTypeOf(metadata, set.tasks);
  return {
    id: set.id,
    dataType,
    tasks: set.tasks,
    pageOrder: pageOrderOf(set),
    layout: createLayout(pagesOf(set.layouts), dataType),
    legacyRules: set.legacyRules ? parseLegacyRules(set.legacyRules.configuration) : [],
    ruleHandlerSource: set.legacyRules?.handlerSource,
  };
}

function pageOrderOf({ settings, layouts }: RawLayoutSet): string[] {
  const pages = settings.pages;
  if (pages?.order) {
    return pages.order;
  }
  return pages?.groups ? pages.groups.flatMap((group) => group.order ?? []) : Object.keys(layouts);
}

function formDataTypeOf(metadata: ApplicationMetadata, tasks: string[]): string {
  const formTypes = (metadata.dataTypes ?? []).filter((type) => type.appLogic);
  const forTask = formTypes.find((type) =>
    tasks.some((task) => type.taskId === task || type.taskIds?.includes(task)),
  );
  return (forTask ?? formTypes[0])?.id ?? 'default';
}

interface RawLayoutFile {
  data?: { layout?: LayoutComponent[]; hidden?: unknown };
}

/**
 * The pages in the order app-frontend gets them: the app sends them sorted by name, ordinally, and the browser puts
 * names that are array indexes, such as `1`, first. A component id that more than one page uses stays only on the
 * first, as app-frontend removes it from the others.
 */
function pagesOf(layouts: Record<string, unknown>): LayoutPage[] {
  const seen = new Set<string>();
  return Object.keys(
    Object.fromEntries(
      Object.keys(layouts)
        .sort(byOrdinal)
        .map((name) => [name, true]),
    ),
  ).map((name) => {
    const data = (layouts[name] as RawLayoutFile)?.data;
    const components = (data?.layout ?? [])
      .filter((component) => component?.id && !seen.has(component.id))
      .map((component) => {
        seen.add(component.id);
        return { ...component, type: canonicalType(component.type) };
      });
    return { name, hidden: data?.hidden, components };
  });
}

const byOrdinal = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0);

/** The layout set the app shows on entry, before the user has an instance, when `onEntry.show` names one. */
export function statelessLayoutSet(map: AppMap): LayoutSetMap | undefined {
  const show = map.metadata.onEntry?.show;
  return show ? map.layoutSets.find((set) => set.id === show) : undefined;
}

/** Whether a user who has not logged in can fill in the data type without an instance. */
export const allowsAnonymous = (map: AppMap, dataType: string): boolean =>
  (
    map.metadata.dataTypes?.find((type) => type.id === dataType)?.appLogic as
      { allowAnonymousOnStateless?: boolean } | null | undefined
  )?.allowAnonymousOnStateless === true;
/** The layout set the app shows in a process task. An app without layout sets has one for every task. */
export function layoutSetForTask(map: AppMap, taskId: string): LayoutSetMap | undefined {
  const onlySet =
    map.layoutSets.length === 1 && map.layoutSets[0].tasks.length === 0
      ? map.layoutSets[0]
      : undefined;
  return map.layoutSets.find((set) => set.tasks.includes(taskId)) ?? onlySet;
}
