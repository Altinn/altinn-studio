import type { LayoutSetMap } from './app-map/app-map.ts';
import { describeExpression } from './app-map/describe.ts';
import { evaluateProperty } from './expressions/evaluate.ts';
import type { Facts } from './expressions/facts.ts';
import { isUnknown } from './expressions/values.ts';
import { type ComponentInstance, componentTree, renderedId } from './layout/component-tree.ts';
import { rulesOf } from './layout/components.ts';
import { repeatingBindingKey } from './layout/layout.ts';
import type { RuleFunctionRunner } from './oracle/legacy-rules.ts';
import type { Step } from './scenario.ts';
import { appText } from './user-actions.ts';
import { type RuleResult, ruleResult } from './oracle/explain.ts';
import { type Visible, type VisibilityVerdict, visibilityOf } from './oracle/visibility.ts';

export interface ComponentCheck {
  id: string;
  renderedId: string;
  type: string;
  visible: Visible;
  /** The rule that hides the component, or why the oracle cannot decide. Left out when it is shown. */
  because?: string;
  /** The app's text for the component, such as its title, for people to recognize it by. */
  label?: string;
  /** Every rule that can hide the component, with what it evaluated to and the values it read. */
  rules: RuleResult[];
}

export interface PageCheck {
  page: string;
  /** The app's text for the page name, when it has one. */
  label?: string;
  visible: Visible;
  /** The rule that hides the page, or why the oracle cannot decide. Left out when it is shown. */
  because?: string;
  components: ComponentCheck[];
}

const LABEL_LENGTH = 120;

/** An app text as plain words: without markup, on one line and cut short. */
function plain(text: string | undefined): string | undefined {
  const words = text
    ?.replace(/<[^>]*>/g, ' ')
    .replace(/[*_#`]/g, '')
    .replace(/\s+/g, ' ')
    .trim();
  if (!words) {
    return undefined;
  }
  return words.length > LABEL_LENGTH ? `${words.slice(0, LABEL_LENGTH - 1)}…` : words;
}

/** The text a user sees for a component: its title, or for a summary the title of what it summarizes. */
function labelOf(set: LayoutSetMap, componentId: string, facts: Facts): string | undefined {
  const component = set.layout.component(componentId);
  const title = (component?.textResourceBindings as { title?: string } | undefined)?.title;
  const own = plain(appText(title, facts));
  if (own || !component) {
    return own;
  }
  const target =
    (component.componentRef as string | undefined) ??
    (component.target as { id?: string } | undefined)?.id;
  return target && target !== componentId ? labelOf(set, target, facts) : undefined;
}

const sourceWords: Record<string, string> = {
  page: 'hidden on the page',
  hidden: 'hidden on',
  hiddenRow: 'hiddenRow on',
  tableColumn: 'the table columns of',
  legacyRule: 'a legacy rule on',
  pageOrder: 'the page order, which leaves out',
  summaryTarget: 'the summary of the hidden component',
  summaryEmpty: 'hideEmptyFields, and no value in',
};

/** The reason that decided a verdict, in words: the rule that hides the component, or why it cannot be decided. */
function because({ visible, reasons }: VisibilityVerdict): string | undefined {
  const deciding =
    visible === 'unknown'
      ? reasons.find(({ outcome }) => isUnknown(outcome))
      : visible === false
        ? reasons.find(({ outcome }) => outcome === true)
        : undefined;
  if (!deciding) {
    return undefined;
  }
  const { source, outcome } = deciding;
  const rule = 'expression' in source ? `: ${describeExpression(source.expression)}` : '';
  const owner = `${sourceWords[source.kind] ?? source.kind} ${source.ownerId}${rule}`;
  return isUnknown(outcome) ? `${owner}, which cannot be decided: ${outcome.reason}` : owner;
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

function pageVisibility(
  set: LayoutSetMap,
  page: string,
  facts: Facts,
): { visible: Visible; because?: string } {
  const hidden = set.layout.page(page)?.hidden;
  const { value } = evaluateProperty(hidden, facts, 'boolean', false);
  if (isUnknown(value)) {
    return {
      visible: 'unknown',
      because: `hidden = ${describeExpression(hidden)}, which cannot be decided: ${value.reason}`,
    };
  }
  return value === true
    ? { visible: false, because: `hidden = ${describeExpression(hidden)}` }
    : { visible: true };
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
      ...(plain(appText(page, facts)) ? { label: plain(appText(page, facts)) } : {}),
      ...pageVisibility(set, page, facts),
      components: checkedInstances(set, tree[page] ?? []).map((instance) => {
        const oracle = { set, facts: { ...facts, location: instance.location }, runLegacyRule };
        const verdict = visibilityOf(oracle, instance.id);
        const label = labelOf(set, instance.id, facts);
        return {
          id: instance.id,
          renderedId: renderedId(instance),
          type: set.layout.component(instance.id)!.type,
          ...(label ? { label } : {}),
          visible: verdict.visible,
          ...(verdict.visible === true ? {} : { because: because(verdict) }),
          rules: verdict.reasons.map((reason) => ruleResult(oracle, reason)),
        };
      }),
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
