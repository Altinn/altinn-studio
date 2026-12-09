import {
  type DataReference,
  type RawBinding,
  toReference,
  withoutIndexes,
} from './data-reference.ts';

export interface LayoutComponent {
  id: string;
  type: string;
  hidden?: unknown;
  required?: unknown;
  dataModelBindings?: Record<string, RawBinding | undefined>;
  [property: string]: unknown;
}

export interface LayoutPage {
  name: string;
  hidden?: unknown;
  components: LayoutComponent[];
}

export interface Layout {
  readonly defaultDataType: string;
  readonly pages: LayoutPage[];
  component(id: string): LayoutComponent | undefined;
  page(name: string): LayoutPage | undefined;
  pageOf(id: string): LayoutPage | undefined;
  parentOf(id: string): LayoutComponent | undefined;
  childrenOf(id: string): string[];
  topLevel(page: LayoutPage): LayoutComponent[];
  binding(component: LayoutComponent, key?: string): DataReference | undefined;
  /** The components that repeat this one for each row in the data, the outermost first. */
  repeatingAncestors(id: string): LayoutComponent[];
}

const LEGACY_REPEATING_MIN_COUNT = 1;
const multiPageChild = /^\d+:/;

/** Old app-frontend versions repeat a Group with maxCount above 1. Newer ones have RepeatingGroup. */
const isLegacyRepeatingGroup = (component: LayoutComponent) =>
  component.type === 'Group' && Number(component.maxCount ?? 0) > LEGACY_REPEATING_MIN_COUNT;

export function repeatingBindingKey(component: LayoutComponent): string | undefined {
  if (component.type === 'RepeatingGroup' || isLegacyRepeatingGroup(component)) {
    return 'group';
  }
  return component.type === 'Likert' ? 'questions' : undefined;
}

const stringsIn = (value: unknown): string[] =>
  Array.isArray(value) ? value.filter((item): item is string => typeof item === 'string') : [];

const listOf = (value: unknown): Record<string, unknown>[] => (Array.isArray(value) ? value : []);

const gridCellIds = (rows: unknown): string[] =>
  listOf(rows).flatMap((row) => listOf(row.cells).flatMap((cell) => stringsIn([cell?.component])));

function repeatedChildIds(component: LayoutComponent): string[] {
  const children = stringsIn(component.children);
  const multiPage = (component.edit as { multiPage?: boolean } | undefined)?.multiPage === true;
  return multiPage ? children.map((id) => id.replace(multiPageChild, '')) : children;
}

function declaredChildIds(component: LayoutComponent): string[] {
  switch (component.type) {
    case 'RepeatingGroup':
      return [
        ...repeatedChildIds(component),
        ...gridCellIds(component.rowsBefore),
        ...gridCellIds(component.rowsAfter),
      ];
    case 'Grid':
      return gridCellIds(component.rows);
    case 'Tabs':
      return listOf(component.tabs).flatMap((tab) => stringsIn(tab.children));
    case 'Cards':
      return listOf(component.cards).flatMap((card) => [
        ...stringsIn([card.media]),
        ...stringsIn(card.children),
      ]);
    default:
      return stringsIn(component.children);
  }
}

export function repeatsChild(parent: LayoutComponent, childId: string): boolean {
  if (repeatingBindingKey(parent) === undefined) {
    return false;
  }
  return parent.type !== 'RepeatingGroup' || repeatedChildIds(parent).includes(childId);
}

export function createLayout(pages: LayoutPage[], defaultDataType: string): Layout {
  const components = new Map(
    pages.flatMap((page) => page.components.map((component) => [component.id, component])),
  );
  const pageOfComponent = new Map(
    pages.flatMap((page) => page.components.map((component) => [component.id, page])),
  );
  const parentOfComponent = claimChildren(pages);

  const layout: Layout = {
    defaultDataType,
    pages,
    component: (id) => components.get(id),
    page: (name) => pages.find((page) => page.name === name),
    pageOf: (id) => pageOfComponent.get(id),
    parentOf: (id) => components.get(parentOfComponent.get(id) ?? ''),
    childrenOf: (id) =>
      [...parentOfComponent].filter(([, parent]) => parent === id).map(([child]) => child),
    topLevel: (page) => page.components.filter((component) => !parentOfComponent.has(component.id)),
    binding(component, key = 'simpleBinding') {
      const binding = component.dataModelBindings?.[key];
      return binding === undefined ? undefined : toReference(binding, defaultDataType);
    },
    repeatingAncestors(id) {
      const ancestors: LayoutComponent[] = [];
      for (
        let childId = id, parent = layout.parentOf(id);
        parent;
        childId = parent.id, parent = layout.parentOf(childId)
      ) {
        if (repeatsChild(parent, childId)) {
          ancestors.unshift(parent);
        }
      }
      return ancestors;
    },
  };
  return layout;
}

/** Each child belongs to the first container on its page that claims it, as in app-frontend. */
function claimChildren(pages: LayoutPage[]): Map<string, string> {
  const parentOf = new Map<string, string>();
  for (const page of pages) {
    const idsOnPage = new Set(page.components.map((component) => component.id));
    for (const container of page.components) {
      for (const childId of declaredChildIds(container)) {
        if (idsOnPage.has(childId) && childId !== container.id && !parentOf.has(childId)) {
          parentOf.set(childId, container.id);
        }
      }
    }
  }
  return parentOf;
}

/**
 * Where in the data a component in a repeating row reads from, such as `Companies[1].Employees[0]` for row 1 of
 * the companies and row 0 of their employees. Undefined when the component does not repeat that deep.
 */
export function rowLocation(
  layout: Layout,
  componentId: string,
  rowIndices: number[],
): DataReference | undefined {
  const ancestors = layout.repeatingAncestors(componentId);
  if (ancestors.length !== rowIndices.length || ancestors.length === 0) {
    return undefined;
  }
  const segments: string[] = [];
  for (const [level, ancestor] of ancestors.entries()) {
    const binding = layout.binding(ancestor, repeatingBindingKey(ancestor));
    if (!binding) {
      return undefined;
    }
    const parentPath = withoutIndexes(segments.join('.'));
    const relative =
      parentPath && binding.field.startsWith(`${parentPath}.`)
        ? binding.field.slice(parentPath.length + 1)
        : binding.field;
    segments.push(`${relative}[${rowIndices[level]}]`);
  }
  return {
    dataType: layout.binding(ancestors[0], repeatingBindingKey(ancestors[0]))!.dataType,
    field: segments.join('.'),
  };
}
