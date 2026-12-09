import type { Outcome } from '../expressions/values.ts';
import { type Layout, type LayoutComponent, repeatsChild } from './layout.ts';

export type HiddenSource =
  | { kind: 'page' | 'hidden' | 'hiddenRow'; ownerId: string; expression: unknown }
  | { kind: 'tableColumn'; ownerId: string; hidden: boolean };

interface TableColumn {
  showInExpandedEdit?: boolean;
  editInTable?: boolean;
}

/**
 * A RepeatingGroup hides a child from its edit container, without a `hidden` on the child, when the child's table
 * column is not shown there and cannot be edited in the table either.
 */
function hiddenByTableColumn(parent: LayoutComponent, childId: string): boolean {
  const column = (parent.tableColumns as Record<string, TableColumn> | undefined)?.[childId];
  const mode = (parent.edit as { mode?: string } | undefined)?.mode;
  return (
    column?.showInExpandedEdit === false &&
    !column.editInTable &&
    mode !== 'onlyTable' &&
    mode !== 'showAll'
  );
}

function parentSources(parent: LayoutComponent, childId: string): HiddenSource[] {
  const sources: HiddenSource[] = [];
  if (parent.type === 'RepeatingGroup') {
    sources.push({
      kind: 'tableColumn',
      ownerId: parent.id,
      hidden: hiddenByTableColumn(parent, childId),
    });
    if (parent.hiddenRow !== undefined && repeatsChild(parent, childId)) {
      sources.push({ kind: 'hiddenRow', ownerId: parent.id, expression: parent.hiddenRow });
    }
  }
  if (parent.hidden !== undefined) {
    sources.push({ kind: 'hidden', ownerId: parent.id, expression: parent.hidden });
  }
  return sources;
}

/** Everything that can hide a component, from its page down to the component itself, in app-frontend's order. */
export function hiddenSources(layout: Layout, componentId: string): HiddenSource[] {
  const component = layout.component(componentId);
  const sources: HiddenSource[] = [];
  if (component?.hidden !== undefined) {
    sources.push({ kind: 'hidden', ownerId: componentId, expression: component.hidden });
  }
  for (
    let childId = componentId, parent = layout.parentOf(childId);
    parent;
    childId = parent.id, parent = layout.parentOf(childId)
  ) {
    sources.push(...parentSources(parent, childId));
  }
  const page = layout.pageOf(componentId);
  if (page?.hidden !== undefined) {
    sources.push({ kind: 'page', ownerId: page.name, expression: page.hidden });
  }
  return sources.reverse();
}

export interface HiddenVerdict {
  hidden: boolean | 'unknown';
  /** The source that hides the component, or the ones the oracle could not decide. */
  because: HiddenSource[];
}

/** Hidden when any source hides it. Unknown when none does, but one of them cannot be decided. */
export function judgeHidden(
  sources: HiddenSource[],
  evaluateHidden: (expression: unknown) => Outcome,
): HiddenVerdict {
  const outcomes = sources.map((source) => ({
    source,
    outcome: source.kind === 'tableColumn' ? source.hidden : evaluateHidden(source.expression),
  }));
  const hiding = outcomes.find(({ outcome }) => outcome === true);
  if (hiding) {
    return { hidden: true, because: [hiding.source] };
  }
  const undecided = outcomes
    .filter(({ outcome }) => typeof outcome !== 'boolean')
    .map(({ source }) => source);
  return undecided.length > 0
    ? { hidden: 'unknown', because: undecided }
    : { hidden: false, because: [] };
}
