import type { LayoutSetMap } from './app-map/app-map.ts';
import { evaluateProperty } from './expressions/evaluate.ts';
import type { Facts } from './expressions/facts.ts';
import { isUnknown } from './expressions/values.ts';
import { type ComponentInstance, componentTree, renderedId } from './layout/component-tree.ts';
import { repeatingBindingKey } from './layout/layout.ts';
import type { RuleFunctionRunner } from './oracle/legacy-rules.ts';
import { type Visible, visibilityOf } from './oracle/visibility.ts';

export interface ComponentCheck {
  id: string;
  renderedId: string;
  type: string;
  visible: Visible;
}

export interface PageCheck {
  page: string;
  visible: Visible;
  components: ComponentCheck[];
}

/**
 * Containers that render all their children, so the children can be checked too. A repeating group renders its
 * children only for the row being edited, and tabs only for the open tab.
 */
const containersShowingAllChildren = new Set(['Group', 'Grid']);

function checkedInstances(set: LayoutSetMap, instances: ComponentInstance[]): ComponentInstance[] {
  return instances.flatMap((instance) => {
    const component = set.layout.component(instance.id)!;
    const showsChildren =
      containersShowingAllChildren.has(component.type) &&
      repeatingBindingKey(component) === undefined;
    return [instance, ...(showsChildren ? checkedInstances(set, instance.children) : [])];
  });
}

function pageVisibility(set: LayoutSetMap, page: string, facts: Facts): Visible {
  const { value } = evaluateProperty(set.layout.page(page)?.hidden, facts, 'boolean', false);
  return isUnknown(value) ? 'unknown' : value !== true;
}

/** What the smoke test expects on each page in the page order, according to the oracle. */
export function planSmoke(
  set: LayoutSetMap,
  facts: Facts,
  runLegacyRule?: RuleFunctionRunner,
): PageCheck[] {
  const tree = componentTree(set.layout, facts.data?.models ?? {});
  return set.pageOrder
    .filter((page) => set.layout.page(page))
    .map((page) => ({
      page,
      visible: pageVisibility(set, page, facts),
      components: checkedInstances(set, tree[page] ?? []).map((instance) => ({
        id: instance.id,
        renderedId: renderedId(instance),
        type: set.layout.component(instance.id)!.type,
        visible: visibilityOf(
          { set, facts: { ...facts, location: instance.location }, runLegacyRule },
          instance.id,
        ).visible,
      })),
    }));
}
