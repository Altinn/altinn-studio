import type { Locator, Page } from '@playwright/test';

import { type AppMap, type LayoutSetMap, layoutSetForTask } from '../domain/app-map/app-map.ts';
import type { Facts } from '../domain/expressions/facts.ts';
import { resolveText } from '../domain/expressions/texts.ts';
import { readField } from '../domain/layout/data-reference.ts';
import type { LayoutComponent } from '../domain/layout/layout.ts';
import { componentsBoundTo, explain } from '../domain/oracle/explain.ts';
import type { RuleFunctionRunner } from '../domain/oracle/legacy-rules.ts';
import type { Oracle } from '../domain/oracle/visibility.ts';
import { chooseParty, type PartyKind, policyRoleCodes, type TestParty } from '../domain/parties.ts';
import { type AppApi, appApi } from './app-api.ts';
import { canFill, type FieldValue, fillComponent } from './form-filler.ts';
import { logIn, testParties } from './localtest.ts';
import { type InstanceRoute, pageUrl, parseInstanceRoute } from './routes.ts';
import { ruleHandlerRunner } from './rule-handler-sandbox.ts';

export interface StartOptions {
  /** `person` or `org`, or a party id. Chosen from the app's allowed party types and policy when left out. */
  party?: PartyKind | string;
  /** Data to merge into the form data before the first page shows. */
  data?: Record<string, unknown>;
  page?: string;
}

export interface SessionOptions {
  localtestUrl: string;
  timeout?: number;
}

const DEFAULT_TIMEOUT = 30_000;
// The language apps fall back to when the user has not chosen one.
const APP_DEFAULT_LANGUAGE = 'nb';
const SAVE_POLL_INTERVAL = 250;
const NEXT_BUTTON_FALLBACK = /^(neste|next)$/i;
const ERROR_REPORT = '[data-testid="ErrorReport"]';

const isPartyKind = (party: string): party is PartyKind => party === 'person' || party === 'org';

function isMerged(target: unknown): target is Record<string, unknown> {
  return typeof target === 'object' && target !== null && !Array.isArray(target);
}

function deepMerge(target: unknown, source: Record<string, unknown>): Record<string, unknown> {
  const merged = isMerged(target) ? { ...target } : {};
  for (const [key, value] of Object.entries(source)) {
    merged[key] = isMerged(value) ? deepMerge(merged[key], value) : value;
  }
  return merged;
}

function sameValue(saved: unknown, wanted: FieldValue, component: LayoutComponent): boolean {
  if (component.type === 'Checkboxes') {
    const sorted = (value: unknown) =>
      String(value ?? '')
        .split(',')
        .map((item) => item.trim())
        .sort()
        .join(',');
    return sorted(saved) === sorted(Array.isArray(wanted) ? wanted.join(',') : wanted);
  }
  if (component.type === 'Datepicker') {
    return String(saved ?? '').startsWith(String(wanted));
  }
  return String(saved ?? '') === String(wanted);
}

/** A running instance of an app, driven through the browser like a user, and checked against the oracle. */
export class AppSession {
  readonly page: Page;
  readonly map: AppMap;
  /** Console errors and 5xx responses since the session started. */
  readonly problems: string[] = [];
  party?: TestParty;
  #route?: InstanceRoute;
  #lastLayoutSet?: LayoutSetMap;
  readonly #api: AppApi;
  readonly #options: SessionOptions;
  readonly #ruleRunners = new Map<string, RuleFunctionRunner>();

  constructor(page: Page, map: AppMap, options: SessionOptions) {
    this.page = page;
    this.map = map;
    this.#options = options;
    this.#api = appApi(page.context().request, options.localtestUrl, map.id);
    page.on(
      'console',
      (message) =>
        message.type() === 'error' &&
        this.problems.push(`console: ${message.text().slice(0, 300)}`),
    );
    page.on(
      'response',
      (response) =>
        response.status() >= 500 && this.problems.push(`${response.status()} ${response.url()}`),
    );
  }

  get route(): InstanceRoute {
    if (!this.#route) {
      throw new Error('The app has not started. Call app.start() first.');
    }
    return this.#route;
  }

  get #timeout() {
    return this.#options.timeout ?? DEFAULT_TIMEOUT;
  }

  async start({ party, data, page }: StartOptions = {}): Promise<void> {
    this.party = await this.#chooseParty(party);
    await logIn(this.page.context().request, this.#options.localtestUrl, this.party, this.map.id);
    this.#route = await this.#openInstance(this.party);
    if (data) {
      const { dataType } = await this.layoutSet();
      await this.#api.replaceFormData(
        this.route,
        dataType,
        deepMerge(await this.savedData(), data),
      );
      await this.page.reload();
      await this.#waitUntilReady();
    }
    if (page) {
      await this.goToPage(page);
    }
  }

  /** The components bound to a data model field, such as `Person.Name`, as one locator. */
  field(field: string): Locator {
    const ids = componentsBoundTo(this.#currentLayoutSet(), field).map(
      (component) => `[data-componentid="${component.id}"]`,
    );
    if (ids.length === 0) {
      throw new Error(`No component is bound to ${field}`);
    }
    return this.page.locator(ids.join(', ')).first();
  }

  async fill(field: string, value: FieldValue): Promise<void> {
    const facts = await this.facts();
    const component = this.#fillableComponent(field, facts.currentPage);
    const options = await this.#optionsOf(component, facts);
    await fillComponent({
      root: this.page.locator(`[data-componentid="${component.id}"]`),
      component,
      value,
      optionLabel: (optionValue) => {
        const option = options.find((candidate) => String(candidate.value) === optionValue);
        return option && (this.#text(option.label, facts) ?? option.label);
      },
    });
    await this.#waitUntilSaved(field, value, component);
  }

  async goToPage(name: string): Promise<void> {
    const set = await this.layoutSet();
    if (!set.layout.page(name)) {
      throw new Error(
        `Layout set ${set.id} has no page ${name}. Pages: ${set.pageOrder.join(', ')}`,
      );
    }
    const { taskId } = await this.#api.instance(this.route);
    await this.page.goto(`${this.#options.localtestUrl}${pageUrl(this.route, taskId!, name)}`);
    if (this.route.hashRouting) {
      await this.page.reload();
    }
    await this.#waitUntilReady();
  }

  /** Clicks Next like a user. Throws with the app's validation messages when they stop it. */
  async next(): Promise<void> {
    const facts = await this.facts();
    const navigation = this.#componentsOnPage(facts.currentPage, 'NavigationButtons')[0];
    if (!navigation) {
      throw new Error(`Page ${facts.currentPage} has no NavigationButtons`);
    }
    const label = this.#text(
      (navigation.textResourceBindings as { next?: string } | undefined)?.next,
      facts,
    );
    const button = this.page
      .locator(`[data-componentid="${navigation.id}"]`)
      .getByRole('button', { name: label ?? NEXT_BUTTON_FALLBACK });
    const before = this.page.url();
    await this.#clickAndExpectProgress(button, () =>
      this.page.waitForURL((url) => url.href !== before, { timeout: this.#timeout }),
    );
  }

  /** Clicks the submit button like a user, and waits until the process moves on. */
  async submit(): Promise<void> {
    const facts = await this.facts();
    const button = this.#componentsOnPage(facts.currentPage, 'Button')[0];
    if (!button) {
      throw new Error(`Page ${facts.currentPage} has no submit Button`);
    }
    const before = await this.#api.instance(this.route);
    await this.#clickAndExpectProgress(
      this.page.locator(`[data-componentid="${button.id}"]`).getByRole('button').first(),
      () =>
        this.#poll(async () => {
          const now = await this.#api.instance(this.route);
          return now.ended || now.taskId !== before.taskId;
        }, 'the process to move on'),
    );
  }

  async savedData(): Promise<Record<string, unknown>> {
    const { dataType } = await this.layoutSet();
    return (await this.#api.formData(this.route, dataType)) as Record<string, unknown>;
  }

  /** Why the components bound to a field are shown or hidden, according to the oracle. */
  async explain(field: string): Promise<string> {
    return explain(await this.oracle(), field);
  }

  async oracle(): Promise<Oracle> {
    const set = await this.layoutSet();
    return { set, facts: await this.facts(), runLegacyRule: this.#ruleRunner(set) };
  }

  /** The layout set of the task the instance is in, or of the last task it was in when the process has ended. */
  async layoutSet(): Promise<LayoutSetMap> {
    const { taskId } = await this.#api.instance(this.route);
    const set = taskId ? layoutSetForTask(this.map, taskId) : this.#lastLayoutSet;
    if (!set) {
      throw new Error(`The app has no layout set for the task ${taskId}`);
    }
    this.#lastLayoutSet = set;
    return set;
  }

  /** What the oracle knows about the app right now. */
  async facts(): Promise<Facts> {
    const set = await this.layoutSet();
    const language = (await this.page.locator('html').getAttribute('lang')) ?? undefined;
    const [instance, task, frontendSettings, textResources, data] = await Promise.all([
      this.#api.instance(this.route),
      this.#api.task(this.route),
      this.#api.frontendSettings(),
      language ? this.#api.texts(language) : undefined,
      this.savedData(),
    ]);
    return {
      data: { defaultDataType: set.dataType, models: { [set.dataType]: data } },
      layout: set.layout,
      currentPage: parseInstanceRoute(this.page.url(), this.map.id)?.page ?? set.pageOrder[0],
      instance: instance.facts,
      task,
      frontendSettings,
      textResources,
      language,
      options: this.map.codeLists,
    };
  }

  async #chooseParty(party: StartOptions['party']): Promise<TestParty> {
    const candidates = await testParties(
      this.page.context().request,
      this.#options.localtestUrl,
      this.map.id,
    );
    const chosen =
      party && !isPartyKind(party)
        ? candidates.find((candidate) => candidate.partyId === party)
        : chooseParty(
            candidates,
            this.map.metadata.partyTypesAllowed,
            policyRoleCodes(this.map.policyXml ?? ''),
            party as PartyKind | undefined,
          );
    if (!chosen) {
      throw new Error(
        `No localtest user can act for ${party ?? 'a party'} with a role the policy of ${this.map.id} names`,
      );
    }
    return chosen;
  }

  /**
   * Opens the app as a user does, which creates an instance. When the app shows a choice first, such as instance
   * selection or party selection, the instance is created through the app's API instead.
   */
  async #openInstance(party: TestParty): Promise<InstanceRoute> {
    await this.page.goto(`${this.#options.localtestUrl}/${this.map.id}/`);
    await this.#waitUntilReady();
    const landed = parseInstanceRoute(this.page.url(), this.map.id);
    if (landed) {
      return landed;
    }
    const hashRouting = new URL(this.page.url()).hash.startsWith('#/');
    const created = await this.#createInstance(party);
    const route = {
      appId: this.map.id,
      partyId: party.partyId,
      instanceGuid: created,
      hashRouting,
    };
    await this.page.goto(
      `${this.#options.localtestUrl}/${this.map.id}/${hashRouting ? '#/' : ''}instance/${party.partyId}/${created}`,
    );
    await this.#waitUntilReady();
    return { ...route, ...parseInstanceRoute(this.page.url(), this.map.id) };
  }

  async #createInstance(party: TestParty): Promise<string> {
    const request = this.page.context().request;
    const cookies = await request.storageState();
    const xsrf = cookies.cookies.find((cookie) => cookie.name === 'XSRF-TOKEN')?.value ?? '';
    const response = await request.post(
      `${this.#options.localtestUrl}/${this.map.id}/instances?instanceOwnerPartyId=${party.partyId}`,
      {
        headers: { 'X-XSRF-TOKEN': xsrf, Accept: 'application/json' },
      },
    );
    if (!response.ok()) {
      throw new Error(
        `The app did not create an instance: ${response.status()} ${(await response.text()).slice(0, 300)}`,
      );
    }
    const { id } = (await response.json()) as { id: string };
    return id.split('/')[1];
  }

  async #waitUntilReady(): Promise<void> {
    await this.page
      .locator('#finishedLoading')
      .waitFor({ state: 'attached', timeout: this.#timeout });
    await this.page.waitForFunction(
      () => document.body.dataset.unsavedChanges !== 'true',
      undefined,
      { timeout: this.#timeout },
    );
  }

  async #waitUntilSaved(
    field: string,
    value: FieldValue,
    component: LayoutComponent,
  ): Promise<void> {
    await this.#poll(
      async () => sameValue(readField(await this.savedData(), field), value, component),
      `${field} to be saved as ${JSON.stringify(value)}`,
    );
  }

  async #poll(condition: () => Promise<boolean>, what: string): Promise<void> {
    const deadline = Date.now() + this.#timeout;
    while (!(await condition())) {
      if (Date.now() > deadline) {
        throw new Error(`Timed out waiting for ${what}`);
      }
      await new Promise((resolve) => setTimeout(resolve, SAVE_POLL_INTERVAL));
    }
  }

  async #clickAndExpectProgress(button: Locator, progress: () => Promise<unknown>): Promise<void> {
    await button.click();
    const errorReport = this.page.locator(ERROR_REPORT);
    const outcome = await Promise.race([
      progress().then(() => 'moved' as const),
      errorReport.waitFor({ timeout: this.#timeout }).then(() => 'blocked' as const),
    ]);
    if (outcome === 'blocked') {
      throw new Error(
        `The app stopped with validation errors:\n${(await errorReport.innerText()).trim()}`,
      );
    }
    await this.#waitUntilReady();
  }

  #fillableComponent(field: string, currentPage: string | undefined): LayoutComponent {
    const set = this.#currentLayoutSet();
    const bound = componentsBoundTo(this.#currentLayoutSet(), field).filter((component) =>
      canFill(component.type),
    );
    const onPage = bound.find((component) => set.layout.pageOf(component.id)?.name === currentPage);
    const component = onPage ?? bound[0];
    if (!component) {
      throw new Error(`No component that can be filled is bound to ${field}`);
    }
    return component;
  }

  #componentsOnPage(pageName: string | undefined, type: string): LayoutComponent[] {
    const page =
      pageName === undefined ? undefined : this.#currentLayoutSet().layout.page(pageName);
    return page?.components.filter((component) => component.type === type) ?? [];
  }

  async #optionsOf(
    component: LayoutComponent,
    facts: Facts,
  ): Promise<{ value: unknown; label: string }[]> {
    if (Array.isArray(component.options)) {
      return component.options as { value: unknown; label: string }[];
    }
    const optionsId = component.optionsId as string | undefined;
    if (!optionsId) {
      return [];
    }
    return (
      this.map.codeLists[optionsId] ??
      this.#api.options(optionsId, facts.language ?? APP_DEFAULT_LANGUAGE)
    );
  }

  /** The app's text for a key. Undefined when the app has none and app-frontend would use its own. */
  #text(key: string | undefined, facts: Facts): string | undefined {
    const text = key === undefined ? undefined : resolveText(key, { ...facts, builtInTexts: {} });
    return typeof text === 'string' && text !== key ? text : undefined;
  }

  /** The layout set of the current task, from the URL, for lookups that do not need the app's state. */
  #currentLayoutSet(): LayoutSetMap {
    const taskId = parseInstanceRoute(this.page.url(), this.map.id)?.taskId ?? this.route.taskId;
    return (taskId && layoutSetForTask(this.map, taskId)) || this.map.layoutSets[0];
  }

  #ruleRunner(set: LayoutSetMap): RuleFunctionRunner | undefined {
    if (!set.ruleHandlerSource) {
      return undefined;
    }
    if (!this.#ruleRunners.has(set.id)) {
      this.#ruleRunners.set(set.id, ruleHandlerRunner(set.ruleHandlerSource));
    }
    return this.#ruleRunners.get(set.id);
  }
}
