import type { LayoutComponent } from '../layout/layout.ts';
import type { LayoutSetMap } from './app-map.ts';

/** A defect in the app itself, not in the test or the library. */
export interface Finding {
  layoutSet: string;
  page?: string;
  componentId?: string;
  message: string;
}

interface Summary2Target {
  type?: 'page' | 'component' | 'layoutSet';
  id?: string;
  taskId?: string;
}

const referencedIds = (component: LayoutComponent): string[] =>
  Array.isArray(component.children)
    ? component.children.map((id) => String(id).replace(/^\d+:/, ''))
    : [];

function componentDefects(set: LayoutSetMap, component: LayoutComponent): string[] {
  const { layout } = set;
  const defects = referencedIds(component)
    .filter((id) => !layout.component(id))
    .map((id) => `has the child ${id}, which does not exist`);

  const summaryRef =
    component.type === 'Summary' ? (component.componentRef as string | undefined) : undefined;
  if (summaryRef && !layout.component(summaryRef)) {
    defects.push(`summarizes the component ${summaryRef}, which does not exist`);
  }

  const target =
    component.type === 'Summary2' ? (component.target as Summary2Target | undefined) : undefined;
  const inThisSet = target?.id !== undefined && target.taskId === undefined;
  if (inThisSet && target.type === 'page' && !layout.page(target.id!)) {
    defects.push(`summarizes the page ${target.id}, which does not exist`);
  }
  if (inThisSet && (target.type ?? 'component') === 'component' && !layout.component(target.id!)) {
    defects.push(`summarizes the component ${target.id}, which does not exist`);
  }
  return defects;
}

export function findDefects(set: LayoutSetMap): Finding[] {
  const missingPages = set.pageOrder
    .filter((name) => !set.layout.page(name))
    .map((name) => ({
      layoutSet: set.id,
      page: name,
      message: `The page order names ${name}, which has no layout file`,
    }));

  const componentFindings = set.layout.pages.flatMap((page) =>
    page.components.flatMap((component) =>
      componentDefects(set, component).map((defect) => ({
        layoutSet: set.id,
        page: page.name,
        componentId: component.id,
        message: `${component.id} ${defect}`,
      })),
    ),
  );
  return [...missingPages, ...componentFindings];
}
