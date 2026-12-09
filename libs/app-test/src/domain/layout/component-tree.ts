import { type DataReference, readField, transpose } from './data-reference.ts';
import { type Layout, type LayoutComponent, repeatingBindingKey, repeatsChild } from './layout.ts';

/** A component as it is rendered: once, or once per row of each repeating group around it. */
export interface ComponentInstance {
  id: string;
  page: string;
  /** The row in each repeating group around the component, the outermost first. */
  rowIndices: number[];
  /** The row the component's expressions are evaluated in. */
  location?: DataReference;
  children: ComponentInstance[];
}

/** The id app-frontend renders the instance with, in `data-componentid`: `name-0-1` for row 0, then row 1. */
export const renderedId = (instance: Pick<ComponentInstance, 'id' | 'rowIndices'>) =>
  [instance.id, ...instance.rowIndices].join('-');

export type DataModels = Record<string, unknown>;

interface Position {
  page: string;
  rowIndices: number[];
  location?: DataReference;
}

export function componentTree(
  layout: Layout,
  models: DataModels,
): Record<string, ComponentInstance[]> {
  return Object.fromEntries(
    layout.pages.map((page) => [
      page.name,
      layout
        .topLevel(page)
        .map((component) =>
          instanceOf(layout, models, component, { page: page.name, rowIndices: [] }),
        ),
    ]),
  );
}

function instanceOf(
  layout: Layout,
  models: DataModels,
  component: LayoutComponent,
  position: Position,
): ComponentInstance {
  return {
    id: component.id,
    ...position,
    children: childrenOf(layout, models, component, position),
  };
}

function childrenOf(
  layout: Layout,
  models: DataModels,
  parent: LayoutComponent,
  position: Position,
): ComponentInstance[] {
  const childIds = layout.childrenOf(parent.id);
  const repeated = childIds.filter((id) => repeatsChild(parent, id));
  const once = (ids: string[]) =>
    ids.map((id) => instanceOf(layout, models, layout.component(id)!, position));
  if (repeated.length === 0) {
    return once(childIds);
  }
  const rows = rowLocations(layout, models, parent, position.location);
  const perRow = rows.flatMap((location, row) =>
    repeated.map((id) =>
      instanceOf(layout, models, layout.component(id)!, {
        ...position,
        rowIndices: [...position.rowIndices, row],
        location,
      }),
    ),
  );
  const before = staticRowIds(parent.rowsBefore, childIds);
  const after = staticRowIds(parent.rowsAfter, childIds);
  return [...once(before), ...perRow, ...once(after)];
}

function staticRowIds(rows: unknown, childIds: string[]): string[] {
  const cellIds = new Set(
    (Array.isArray(rows) ? rows : []).flatMap((row) =>
      (row?.cells ?? []).map((cell: { component?: string } | null) => cell?.component),
    ),
  );
  return childIds.filter((id) => cellIds.has(id));
}

function rowLocations(
  layout: Layout,
  models: DataModels,
  parent: LayoutComponent,
  location: DataReference | undefined,
): DataReference[] {
  const binding = layout.binding(parent, repeatingBindingKey(parent));
  if (!binding) {
    return [];
  }
  const { dataType, field } = location ? transpose(binding, location) : binding;
  const rows = readField(models[dataType], field);
  return Array.isArray(rows) ? rows.map((_, row) => ({ dataType, field: `${field}[${row}]` })) : [];
}
