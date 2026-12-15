import type { LayoutSetMap } from './app-map/app-map.ts';
import type { Facts } from './expressions/facts.ts';
import { resolveText } from './expressions/texts.ts';
import { rulesOf } from './layout/components.ts';
import type { LayoutComponent } from './layout/layout.ts';
import { componentsBoundTo } from './oracle/explain.ts';

/** The component a user fills a field in with: one bound to the field on the current page, else any one. */
export function fillableComponent(
  set: LayoutSetMap,
  field: string,
  currentPage: string | undefined,
): LayoutComponent {
  const bound = componentsBoundTo(set, field).filter(
    (component) => rulesOf(component.type).fill !== undefined,
  );
  const onPage = bound.find((component) => set.layout.pageOf(component.id)?.name === currentPage);
  const component = onPage ?? bound[0];
  if (!component) {
    throw new Error(`No component that can be filled is bound to ${field}`);
  }
  return component;
}

function firstOnPage(set: LayoutSetMap, page: string | undefined, type: string): LayoutComponent {
  const found = (page === undefined ? undefined : set.layout.page(page))?.components.find(
    (component) => component.type === type,
  );
  if (!found) {
    throw new Error(`Page ${page} has no ${type}`);
  }
  return found;
}

/** The app's text for a key. Undefined when the app has none, so app-frontend shows its own. */
export function appText(key: string | undefined, facts: Facts): string | undefined {
  const text = key === undefined ? undefined : resolveText(key, { ...facts, builtInTexts: {} });
  return typeof text === 'string' && text !== key ? text : undefined;
}

/** The text on the Back button of NavigationButtons, so the Next button can be told from it. */
export function backButtonText(component: LayoutComponent, facts: Facts): string | undefined {
  const key = (component.textResourceBindings as { back?: string } | undefined)?.back;
  const literal = key !== undefined && /\s/.test(key.trim()) ? key.trim() : undefined;
  return appText(key, facts) ?? literal;
}

/**
 * The NavigationButtons on the page, and the text on its Next button when the app sets one: the text resource the
 * binding names, or the binding itself when it is text rather than a key, as app-frontend shows it.
 */
export function nextButton(
  set: LayoutSetMap,
  facts: Facts,
): { component: LayoutComponent; text?: string } {
  const component = firstOnPage(set, facts.currentPage, 'NavigationButtons');
  const key = (component.textResourceBindings as { next?: string } | undefined)?.next;
  const literal = key !== undefined && /\s/.test(key.trim()) ? key.trim() : undefined;
  return { component, text: appText(key, facts) ?? literal };
}

/** The Button on the page, which submits the task, or else the ActionButton, which carries out a process action. */
export function submitButton(set: LayoutSetMap, facts: Facts): LayoutComponent {
  try {
    return firstOnPage(set, facts.currentPage, 'Button');
  } catch {
    try {
      return firstOnPage(set, facts.currentPage, 'ActionButton');
    } catch {
      throw new Error(`Page ${facts.currentPage} has no Button or ActionButton`);
    }
  }
}
