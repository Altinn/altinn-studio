import type { Option, TextResource } from '../expressions/facts.ts';
import { canonicalType } from '../layout/component-types.ts';
import {
  createLayout,
  type Layout,
  type LayoutComponent,
  type LayoutPage,
} from '../layout/layout.ts';
import { type LegacyRule, parseLegacyRules } from '../oracle/legacy-rules.ts';
import type { AppFiles, ApplicationMetadata, RawLayoutSet } from './app-files.ts';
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
  /** Defects in the app's configuration, found without running it. */
  findings: Finding[];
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

function pagesOf(layouts: Record<string, unknown>): LayoutPage[] {
  return Object.entries(layouts).map(([name, file]) => {
    const data = (file as RawLayoutFile)?.data;
    const components = (data?.layout ?? [])
      .filter((component) => component?.id)
      .map((component) => ({ ...component, type: canonicalType(component.type) }));
    return { name, hidden: data?.hidden, components };
  });
}

/** The layout set the app shows in a process task. An app without layout sets has one for every task. */
export function layoutSetForTask(map: AppMap, taskId: string): LayoutSetMap | undefined {
  const onlySet =
    map.layoutSets.length === 1 && map.layoutSets[0].tasks.length === 0
      ? map.layoutSets[0]
      : undefined;
  return map.layoutSets.find((set) => set.tasks.includes(taskId)) ?? onlySet;
}
