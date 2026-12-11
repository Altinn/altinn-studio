import type { LayoutSetMap } from './app-map/app-map.ts';
import { evaluateProperty } from './expressions/evaluate.ts';
import type { Facts } from './expressions/facts.ts';
import { isUnknown } from './expressions/values.ts';
import { type ComponentInstance, componentTree, renderedId } from './layout/component-tree.ts';
import { rulesOf } from './layout/components.ts';
import { repeatingBindingKey } from './layout/layout.ts';
import type { RuleFunctionRunner } from './oracle/legacy-rules.ts';
import type { Step } from './scenario.ts';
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

function checkedInstances(set: LayoutSetMap, instances: ComponentInstance[]): ComponentInstance[] {
  return instances.flatMap((instance) => {
    const component = set.layout.component(instance.id)!;
    const showsChildren =
      rulesOf(component.type).rendersAllChildren === true &&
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

/** The smoke test as steps: open each page the oracle says is shown, and check each component it can decide. */
export const smokeSteps = (checks: PageCheck[]): Step[] =>
  checks
    .filter((check) => check.visible === true)
    .map((check) => ({
      page: check.page,
      components: Object.fromEntries(
        check.components
          .filter((component) => component.visible !== 'unknown')
          .map((component) => [component.renderedId, component.visible === true]),
      ),
    }));
