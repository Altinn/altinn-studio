import type { Locator, Page, Request, Response } from '@playwright/test';

import {
  allowsAnonymous,
  type AppMap,
  type LayoutSetMap,
  layoutSetForTask,
  statelessLayoutSet,
} from '../domain/app-map/app-map.ts';
import { evaluateProperty } from '../domain/expressions/evaluate.ts';
import type { Facts } from '../domain/expressions/facts.ts';
import { isUnknown } from '../domain/expressions/values.ts';
import { deepMerge, type FieldValue, isSavedAs, withField } from '../domain/form-data.ts';
import { readField } from '../domain/layout/data-reference.ts';
import type { LayoutComponent } from '../domain/layout/layout.ts';
import { componentsBoundTo, explain } from '../domain/oracle/explain.ts';
import type { RuleFunctionRunner } from '../domain/oracle/legacy-rules.ts';
import type { Oracle } from '../domain/oracle/visibility.ts';
import type { TestFile } from '../domain/test-data/test-file.ts';
import {
  instantiatedByServiceOwner,
  missingGrants,
  partiesInOrder,
  minimumAuthenticationLevel,
  type PartyKind,
  policyGrants,
  type TestParty,
} from '../domain/parties.ts';
import {
  appText,
  backButtonText,
  fillableComponent,
  nextButton,
  submitButton,
} from '../domain/user-actions.ts';
import { type AppApi, appApi } from './app-api.ts';
import { appFrontend } from './app-frontend.ts';
import { fillComponent } from './form-filler.ts';
import { logIn, serviceOwnerToken, testParties } from './localtest.ts';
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
  /**
   * How long a check waits for a component to be shown or hidden as expected once the app has settled, before it calls
   * a mismatch. 1 second by default.
   */
  renderTimeout?: number;
}

const DEFAULT_TIMEOUT = 30_000;
/** The level a test user logs in at when the app's policy asks for no higher one. */
const DEFAULT_AUTHENTICATION_LEVEL = 2;

// The most parties the test tries when the app refuses to create an instance for one.
const MAX_PARTIES = 6;
// The language apps fall back to when the user has not chosen one.
const APP_DEFAULT_LANGUAGE = 'nb';
const SAVE_POLL_INTERVAL = 250;
const DEFAULT_RENDER_TIMEOUT = 1_000;
const SETTLE_POLL_INTERVAL = 50;
/** How many polls in a row must find the app idle before it counts as settled. */
const SETTLE_QUIET_POLLS = 3;

/**
 * The browser's own console line for a 4xx response. A 4xx is not a problem in itself, such as the 401 app-frontend
 * gets when it asks for the profile of an anonymous user; 5xx responses are recorded from the responses themselves.
 */
const CLIENT_ERROR_ECHO = /^Failed to load resource: the server responded with a status of 4\d\d\b/;

const isPartyKind = (party: string): party is PartyKind => party === 'person' || party === 'org';

/** A running instance of an app, driven through the browser like a user, and checked against the oracle. */
export class AppSession {
  readonly page: Page;
  readonly map: AppMap;
  /** Console errors and 5xx responses since the session started. */
  readonly problems: string[] = [];
  party?: TestParty;
  #route?: InstanceRoute;
  /** Whether the app routes with `#/`, learned from its first page. */
  #hashRouting?: boolean;
  #lastLayoutSet?: LayoutSetMap;
  /** The layout set the app shows without an instance, and the data app-frontend got for it, once started so. */
  #stateless?: { set: LayoutSetMap; data: Record<string, unknown>; hashRouting: boolean };
  readonly #api: AppApi;
  readonly #options: SessionOptions;
  readonly #ruleRunners = new Map<string, RuleFunctionRunner>();
  /** The app's API calls app-frontend has made that have not ended. */
  readonly #inFlight = new Set<Request>();

  constructor(page: Page, map: AppMap, options: SessionOptions) {
    this.page = page;
    this.map = map;
    this.#options = options;
    this.#api = appApi(
      page.context().request,
      options.localtestUrl,
      map.id,
      options.timeout ?? DEFAULT_TIMEOUT,
    );
    page.on(
      'console',
      (message) =>
        message.type() === 'error' &&
        !CLIENT_ERROR_ECHO.test(message.text()) &&
        this.problems.push(`console: ${message.text().slice(0, 300)}`),
    );
    page.on(
      'response',
      (response) =>
        response.status() >= 500 && this.problems.push(`${response.status()} ${response.url()}`),
    );
    page.on('request', (request) => this.#isAppCall(request) && this.#inFlight.add(request));
    page.on('requestfinished', (request) => this.#inFlight.delete(request));
    page.on('requestfailed', (request) => this.#inFlight.delete(request));
  }

  #isAppCall(request: Request): boolean {
    const type = request.resourceType();
    return (
      (type === 'fetch' || type === 'xhr') &&
      new URL(request.url()).pathname.startsWith(`/${this.map.id}/`)
    );
  }

  /** How long a check waits for a component to render as expected once the app has settled. */
  get renderTimeout(): number {
    return this.#options.renderTimeout ?? DEFAULT_RENDER_TIMEOUT;
  }

  /**
   * Waits until app-frontend has saved its changes and has no calls to the app in flight, for a few polls in a row. It
   * gives up quietly after the session's timeout, so a call that never ends, such as a long poll, only makes it slow.
   */
  async settle(): Promise<void> {
    const deadline = Date.now() + this.#timeout;
    let quiet = 0;
    while (quiet < SETTLE_QUIET_POLLS && Date.now() < deadline) {
      const idle =
        this.#inFlight.size === 0 &&
        (await this.page.evaluate(appFrontend.isSaved).catch(() => true));
      quiet = idle ? quiet + 1 : 0;
      await new Promise((resolve) => setTimeout(resolve, SETTLE_POLL_INTERVAL));
    }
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
    const parties = await this.#partiesToTry(party);
    const refusals: string[] = [];
    for (const [index, candidate] of parties.entries()) {
      this.party = candidate;
      try {
        await logIn(
          this.page.context().request,
          this.#options.localtestUrl,
          candidate,
          this.map.id,
          Math.max(
            DEFAULT_AUTHENTICATION_LEVEL,
            minimumAuthenticationLevel(this.map.policyXml ?? '') ?? 0,
          ),
        );
        // After a refusal the instance is created through the API, since the app's first page would only show the
        // refusal again.
        this.#route = instantiatedByServiceOwner(this.map.policyXml ?? '')
          ? await this.#openAsServiceOwner(candidate)
          : await this.#openInstance(candidate, index > 0);
        break;
      } catch (error) {
        // The app or the platform refused this party, such as for its organisation form or the user's roles for it,
        // or localtest could not log the user in for it.
        const message = error instanceof Error ? error.message : String(error);
        const refused =
          /did not create an instance: 403|localtest refused to log in|403 from \S+\/instances\//.test(
            message,
          );
        if (!refused || candidate === parties.at(-1)) {
          const missing = refused
            ? missingGrants(parties, policyGrants(this.map.policyXml ?? ''))
            : undefined;
          throw refusals.length > 0 || missing
            ? new Error(
                [
                  message,
                  ...(refusals.length > 0
                    ? [`Also refused: ${refusals.length} other parties (${refusals.join(', ')})`]
                    : []),
                  ...(missing ? [missing] : []),
                ].join('\n'),
              )
            : error;
        }
        refusals.push(candidate.partyId);
      }
    }
    if (data) {
      const { dataType } = await this.layoutSet();
      await this.#api.replaceFormData(
        this.route,
        dataType,
        deepMerge(await this.savedData(), data),
      );
      await this.page.reload({ waitUntil: 'domcontentloaded' });
      await this.#waitUntilReady();
    }
    if (page) {
      await this.goToPage(page);
    }
  }

  /**
   * Opens the app on the layout set it shows on entry, before the user has an instance, as `onEntry.show` names it. The
   * user logs in first unless the data type allows anonymous users. The oracle and `savedData` then use the data
   * app-frontend got when the page loaded, since a stateless app saves none.
   */
  async startStateless(): Promise<void> {
    const set = statelessLayoutSet(this.map);
    if (!set) {
      throw new Error(
        `${this.map.id} names no layout set in onEntry.show in applicationmetadata.json`,
      );
    }
    if (!allowsAnonymous(this.map, set.dataType)) {
      const [party] = await this.#partiesToTry(undefined);
      this.party = party;
      await logIn(
        this.page.context().request,
        this.#options.localtestUrl,
        party,
        this.map.id,
        Math.max(
          DEFAULT_AUTHENTICATION_LEVEL,
          minimumAuthenticationLevel(this.map.policyXml ?? '') ?? 0,
        ),
      );
    }
    let data: Record<string, unknown> | undefined;
    // app-frontend v9 gets the data with the layouts, and v4 from the app's stateless data endpoint, with GET when it
    // loads and POST when it runs calculations.
    const onResponse = async (response: Response) => {
      const url = new URL(response.url());
      const bootstrap = url.pathname.endsWith(`/api/bootstrap-form/${set.id}`);
      const made =
        /\/v1\/data(\/anonymous)?$/.test(url.pathname) &&
        url.searchParams.get('dataType') === set.dataType;
      if ((bootstrap || made) && response.ok()) {
        const body = (await response.json().catch(() => undefined)) as
          Record<string, unknown> | undefined;
        data = bootstrap
          ? ((body?.dataModels as Record<string, { initialData?: Record<string, unknown> }>)?.[
              set.dataType
            ]?.initialData ?? data)
          : body;
      }
    };
    this.page.on('response', onResponse);
    try {
      await this.#open(`${this.#options.localtestUrl}/${this.map.id}/`);
      await this.#waitUntilReady();
    } finally {
      this.page.off('response', onResponse);
    }
    if (!data) {
      throw new Error(`The app showed ${set.id} without the data for ${set.dataType}`);
    }
    this.#stateless = { set, data, hashRouting: new URL(this.page.url()).hash.startsWith('#/') };
  }

  /**
   * The element of a component, by the id app-frontend renders it with. A Summary2 that app-frontend v4 renders without
   * its own id is found by what it summarizes, when that is visible, since a summary that hides empty fields hides
   * them with CSS.
   */
  componentLocator(renderedId: string): Locator {
    const own = this.page.locator(appFrontend.component(renderedId));
    const fallback = this.#otherSelectorOf(renderedId);
    return fallback ? own.or(this.page.locator(`${fallback}:visible`)) : own;
  }

  /**
   * What app-frontend says is wrong with a component's configuration, when it shows an error in its place, or with the
   * configuration of a component it is inside, which app-frontend then shows in place of both. `componentId` names the
   * component whose configuration it is.
   */
  async configErrors(
    renderedId: string,
  ): Promise<{ componentId: string; errors: string[] } | undefined> {
    const { layout } = this.#currentLayoutSet();
    for (
      let id: string | undefined = renderedId.replace(/(-\d+)+$/, '');
      id;
      id = layout.parentOf(id)?.id
    ) {
      const errors = await this.page.evaluate(appFrontend.configErrorsOf, id);
      if (errors.length > 0) {
        return { componentId: id, errors };
      }
    }
    return undefined;
  }

  /** The CSS selector of a component's element, as `componentLocator` finds it, but visible or not. */
  componentSelector(renderedId: string): string {
    const fallback = this.#otherSelectorOf(renderedId);
    return [appFrontend.component(renderedId), ...(fallback ? [fallback] : [])].join(', ');
  }

  #otherSelectorOf(renderedId: string): string | undefined {
    const { layout } = this.#currentLayoutSet();
    const component =
      layout.component(renderedId) ?? layout.component(renderedId.replace(/(-\d+)+$/, ''));
    if (component?.renderAsSummary === true) {
      return appFrontend.renderedAsSummary(renderedId);
    }
    return component?.type === 'Summary2'
      ? appFrontend.summary2Target(component.target as { type?: string; id?: string } | undefined)
      : undefined;
  }

  /** The page app-frontend shows now, from the URL. */
  currentPage(): string | undefined {
    return this.#stateless
      ? this.#statelessPage()
      : parseInstanceRoute(this.page.url(), this.map.id)?.page;
  }

  /** The components bound to a data model field, such as `Person.Name`, as one locator. */
  field(field: string): Locator {
    const ids = componentsBoundTo(this.#currentLayoutSet(), field).map((component) =>
      appFrontend.component(component.id),
    );
    if (ids.length === 0) {
      throw new Error(`No component is bound to ${field}`);
    }
    return this.page.locator(ids.join(', ')).first();
  }

  async fill(field: string, value: FieldValue): Promise<void> {
    const facts = await this.facts();
    const component = fillableComponent(this.#currentLayoutSet(), field, facts.currentPage);
    const options = await this.#optionsOf(component, facts);
    await fillComponent({
      root: this.page.locator(appFrontend.component(component.id)),
      component,
      value,
      optionLabel: (optionValue) => {
        const option = options.find((candidate) => String(candidate.value) === optionValue);
        return option && (appText(option.label, facts) ?? option.label);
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
    if (this.#stateless) {
      const { hashRouting } = this.#stateless;
      if (!hashRouting) {
        // The app serves no page of its own for a stateless page, so app-frontend has to be told to go there.
        await this.page.evaluate(
          (path) => {
            history.pushState(null, '', path);
            dispatchEvent(new PopStateEvent('popstate'));
          },
          `/${this.map.id}/${encodeURIComponent(name)}`,
        );
        await this.page.evaluate(
          () => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done))),
        );
        await this.#waitUntilReady();
        return;
      }
      await this.#open(
        `${this.#options.localtestUrl}/${this.map.id}/${hashRouting ? '#/' : ''}${encodeURIComponent(name)}`,
      );
      if (hashRouting) {
        await this.page.reload({ waitUntil: 'domcontentloaded' });
      }
      await this.#waitUntilReady();
      return;
    }
    const { taskId } = await this.#api.instance(this.route);
    await this.#open(`${this.#options.localtestUrl}${pageUrl(this.route, taskId!, name)}`);
    if (this.route.hashRouting) {
      await this.page.reload({ waitUntil: 'domcontentloaded' });
    }
    await this.#waitUntilReady();
  }

  /** Clicks Next like a user. Throws with the app's validation messages when they stop it. */
  async next(): Promise<void> {
    const facts = await this.facts();
    const { component, text } = nextButton(this.#currentLayoutSet(), facts);
    const navigation = this.page.locator(appFrontend.component(component.id));
    const named = navigation.getByRole('button', { name: text ?? appFrontend.nextButtonText });
    // When the text of Next is not known, Next is the button that is not Back. app-frontend v4 and v9 order them
    // differently.
    const back = backButtonText(component, facts);
    const notBack = navigation
      .getByRole('button')
      .filter({ hasNotText: back ?? appFrontend.backButtonText });
    const button = (await named.count()) > 0 ? named.first() : notBack.first();
    const before = this.page.url();
    await this.#clickAndExpectProgress(button, () =>
      this.page.waitForURL((url) => url.href !== before, { timeout: this.#timeout }),
    );
  }

  /** Clicks the submit button like a user, and waits until the process moves on. */
  async submit(): Promise<void> {
    const facts = await this.facts();
    const button = submitButton(this.#currentLayoutSet(), facts);
    const before = await this.#api.instance(this.route);
    let ended = false;
    await this.#clickAndExpectProgress(
      this.page.locator(appFrontend.component(button.id)).getByRole('button').first(),
      () =>
        this.#poll(async () => {
          const now = await this.#api.instance(this.route);
          ended = now.ended;
          return now.ended || now.taskId !== before.taskId;
        }, 'the process to move on'),
      // The receipt app-frontend shows when the process has ended does not mark when it has loaded.
      () => (ended ? this.page.waitForLoadState('load') : this.#waitUntilReady()),
    );
  }

  /**
   * The data model fields the app's backend reports an error on, such as `Barn[0].Navn`, each with the data type of
   * the data element it is in, such as a subform's.
   */
  async invalidFields(): Promise<{ field: string; dataType?: string }[]> {
    const facts = await this.facts();
    const issues = await this.#api
      .validationIssues(this.route, facts.language ?? APP_DEFAULT_LANGUAGE)
      .catch(() => []);
    const errors = issues.filter(
      ({ severity, field }) => (severity === 1 || severity === 'Error') && field,
    );
    const types = errors.length > 0 ? await this.#api.dataTypesById(this.route) : {};
    const unique = new Map(
      errors.map(({ field, dataElementId }) => {
        const dataType = dataElementId ? types[dataElementId] : undefined;
        return [`${dataType}/${field}`, { field: field!, ...(dataType ? { dataType } : {}) }];
      }),
    );
    return [...unique.values()];
  }

  /** The options a component offers: its own, from a code list in App/options, or from the app's API. */
  async optionsOf(component: LayoutComponent): Promise<{ value: unknown; label: string }[]> {
    return this.#optionsOf(component, await this.facts());
  }

  /**
   * Tags the attachments of a FileUploadWithTag that have no tag yet, as a user chooses one after uploading: each the
   * next of its options in turn, so that apps that want an attachment for each of several tags get as many as there
   * are attachments. Loads the page again, and returns the tags, or none when the component has no options.
   */
  async tagAttachments(component: LayoutComponent, dataType: string): Promise<string[]> {
    const options = await this.optionsOf(component).catch(() => []);
    const tags = options
      .map(({ value }) => value)
      .filter((value) => value !== null && value !== undefined && value !== '')
      .map(String);
    if (tags.length === 0) {
      return [];
    }
    const untagged = await this.#api.untaggedDataElements(this.route, dataType);
    const chosen = untagged.map((id, index) => ({ id, tag: tags[index % tags.length] }));
    for (const { id, tag } of chosen) {
      await this.#api.tagDataElement(this.route, id, tag);
    }
    await this.page.reload({ waitUntil: 'domcontentloaded' });
    await this.#waitUntilReady();
    return chosen.map(({ tag }) => tag);
  }

  /** The data of the first data element of the type, such as a subform's entry. */
  async dataOf(dataType: string): Promise<Record<string, unknown>> {
    return ((await this.#api.formData(this.route, dataType)) ?? {}) as Record<string, unknown>;
  }

  /** Replaces the data of the first data element of the type through the app's API, and loads the page again. */
  async replaceData(dataType: string, data: Record<string, unknown>): Promise<void> {
    await this.#api.replaceFormData(this.route, dataType, data);
    await this.page.reload({ waitUntil: 'domcontentloaded' });
    await this.#waitUntilReady();
  }

  /** Adds an entry with the data to a subform, through the app's API as app-frontend does, and loads the page again. */
  async addSubformEntry(dataType: string, data: Record<string, unknown>): Promise<void> {
    await this.#api.addDataElement(this.route, dataType, data);
    await this.page.reload({ waitUntil: 'domcontentloaded' });
    await this.#waitUntilReady();
  }

  /**
   * Saves fields in the form data through the app's API and loads the page again, for components the test cannot fill
   * in as a user does. `values` are by data model field, such as `Person.Adresse.Postnr`.
   */
  async saveFields(values: Record<string, unknown>): Promise<void> {
    const { dataType } = await this.layoutSet();
    let data: Record<string, unknown> = await this.savedData();
    for (const [field, value] of Object.entries(values)) {
      data = withField(data, field, value);
    }
    await this.#api.replaceFormData(this.route, dataType, data);
    await this.page.reload({ waitUntil: 'domcontentloaded' });
    await this.#waitUntilReady();
  }

  /** Puts a file in a FileUpload component's file input, as a user picking it does, and waits until the app has saved it. */
  async upload(componentId: string, dataType: string, file: TestFile) {
    const count = async () =>
      (await this.#api.instance(this.route)).facts.dataTypes.filter((type) => type === dataType)
        .length;
    const before = await count();
    // The file is made with the browser's own File API, so its type is exactly the content type the data type
    // expects: app-frontend sends it as the Content-Type, and the backend refuses it unless it matches.
    await this.page
      .locator(appFrontend.component(componentId))
      .locator('input[type="file"]')
      .first()
      .evaluate((input: HTMLInputElement, { name, mimeType, base64 }) => {
        const bytes = Uint8Array.from(atob(base64), (char) => char.charCodeAt(0));
        const transfer = new DataTransfer();
        transfer.items.add(new File([bytes], name, { type: mimeType }));
        input.files = transfer.files;
        input.dispatchEvent(new Event('change', { bubbles: true }));
      }, file);
    await this.#poll(
      async () => (await count()) > before,
      `the upload of ${file.name} to be saved`,
    );
    await this.#waitUntilReady();
  }

  /** The task the instance is in, or that the process has ended. */
  async processState(): Promise<{ taskId?: string; ended: boolean }> {
    const { taskId, ended } = await this.#api.instance(this.route);
    return { taskId, ended };
  }

  async savedData(): Promise<Record<string, unknown>> {
    if (this.#stateless) {
      return this.#stateless.data;
    }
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
    if (this.#stateless) {
      return this.#stateless.set;
    }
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
    if (this.#stateless) {
      const [frontendSettings, textResources] = await Promise.all([
        this.#api.frontendSettings(),
        language ? this.#api.texts(language) : undefined,
      ]);
      return {
        data: { defaultDataType: set.dataType, models: { [set.dataType]: this.#stateless.data } },
        layout: set.layout,
        currentPage: this.#statelessPage() ?? set.pageOrder[0],
        instance: null,
        frontendSettings,
        textResources,
        language,
        options: this.map.codeLists,
      };
    }
    const [instance, task, frontendSettings, textResources, data] = await Promise.all([
      this.#api.instance(this.route),
      this.#api.task(this.route),
      this.#api.frontendSettings(),
      language ? this.#api.texts(language) : undefined,
      this.savedData(),
    ]);
    return {
      data: {
        defaultDataType: set.dataType,
        models: {
          ...(await this.#otherFormData(instance.facts.dataTypes, set.dataType)),
          [set.dataType]: data,
        },
      },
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

  /**
   * The form data of the instance's other data models, which expressions read with `dataModel` and a data type, as
   * app-frontend loads them: each data type with a model class that the instance has one data element of.
   */
  async #otherFormData(
    dataTypes: string[],
    except: string,
  ): Promise<Record<string, Record<string, unknown>>> {
    const withModel = new Set(
      (this.map.metadata.dataTypes ?? [])
        .filter((type) => (type.appLogic as { classRef?: string } | null | undefined)?.classRef)
        .map((type) => type.id),
    );
    const single = [...new Set(dataTypes)].filter(
      (type) =>
        type !== except &&
        withModel.has(type) &&
        dataTypes.filter((other) => other === type).length === 1,
    );
    const models = await Promise.all(
      single.map(async (type) => [type, await this.#api.formData(this.route, type)] as const),
    );
    return Object.fromEntries(models) as Record<string, Record<string, unknown>>;
  }

  /** The parties to try, in order: the one asked for, or those `partiesInOrder` gives, at most `MAX_PARTIES`. */
  async #partiesToTry(party: StartOptions['party']): Promise<TestParty[]> {
    const candidates = await testParties(
      this.page.context().request,
      this.#options.localtestUrl,
      this.map.id,
    );
    const ordered =
      party && !isPartyKind(party)
        ? candidates.filter((candidate) => candidate.partyId === party).slice(0, 1)
        : partiesInOrder(
            candidates,
            this.map.metadata.partyTypesAllowed,
            policyGrants(this.map.policyXml ?? ''),
            party as PartyKind | undefined,
          );
    const unique = ordered.filter(
      (candidate, index) =>
        ordered.findIndex((other) => other.partyId === candidate.partyId) === index,
    );
    if (unique.length === 0) {
      throw new Error(
        `No localtest user can act for a party of a type ${this.map.id} allows${party ? `, as ${party}` : ''}. Add one to the app's testData.json.`,
      );
    }
    return unique.slice(0, MAX_PARTIES);
  }

  /**
   * Opens the app as a user does, which creates an instance. When the app shows a choice first, such as instance
   * selection or party selection, the instance is created through the app's API instead.
   */
  async #openInstance(party: TestParty, throughApi = false): Promise<InstanceRoute> {
    // An app that expects form data with the request gets it through the API, since app-frontend sends none.
    const withFormData = this.map.formDataAtInstantiation.length > 0;
    // The first page tells whether the app routes with `#/`, so it is opened until the test knows that.
    if (!withFormData && (!throughApi || this.#hashRouting === undefined)) {
      await this.#open(`${this.#options.localtestUrl}/${this.map.id}/`);
      await this.#waitUntilReady();
      const landed = parseInstanceRoute(this.page.url(), this.map.id);
      if (landed) {
        return landed;
      }
    }
    const hashRouting =
      this.#hashRouting ??
      (withFormData
        ? (this.map.routesWithHash ?? false)
        : new URL(this.page.url()).hash.startsWith('#/'));
    this.#hashRouting = hashRouting;
    const created = await this.#createInstance(party);
    const route = {
      appId: this.map.id,
      partyId: party.partyId,
      instanceGuid: created,
      hashRouting,
    };
    await this.#open(
      `${this.#options.localtestUrl}/${this.map.id}/${hashRouting ? '#/' : ''}instance/${party.partyId}/${created}`,
    );
    await this.#waitUntilReady();
    return { ...route, ...parseInstanceRoute(this.page.url(), this.map.id) };
  }

  /**
   * Creates the instance as the service owner, for an app whose policy lets only the service owner instantiate, and
   * opens it as the user, who fills it in.
   */
  async #openAsServiceOwner(party: TestParty): Promise<InstanceRoute> {
    const token = await serviceOwnerToken(this.#options.localtestUrl, this.map.id);
    const parts = this.map.formDataAtInstantiation;
    const body = parts.length > 0 ? new FormData() : undefined;
    for (const { dataType, xml } of parts) {
      body!.append(dataType, new Blob([xml], { type: 'application/xml' }), `${dataType}.xml`);
    }
    const response = await fetch(
      `${this.#options.localtestUrl}/${this.map.id}/instances?instanceOwnerPartyId=${party.partyId}`,
      {
        method: 'POST',
        headers: { Authorization: `Bearer ${token}`, Accept: 'application/json' },
        body,
      },
    );
    if (!response.ok) {
      throw new Error(
        `The app did not create an instance: ${response.status} ${(await response.text()).slice(0, 300)}`,
      );
    }
    const { id } = (await response.json()) as { id: string };
    const hashRouting = this.#hashRouting ?? this.map.routesWithHash ?? false;
    this.#hashRouting = hashRouting;
    await this.#open(
      `${this.#options.localtestUrl}/${this.map.id}/${hashRouting ? '#/' : ''}instance/${party.partyId}/${id.split('/')[1]}`,
    );
    await this.#waitUntilReady();
    const route = parseInstanceRoute(this.page.url(), this.map.id);
    if (!route) {
      throw new Error(
        `The app did not open the instance it created as the service owner: ${this.page.url()}`,
      );
    }
    return route;
  }

  async #createInstance(party: TestParty): Promise<string> {
    const request = this.page.context().request;
    // The app's page sets the XSRF cookie the request needs, for the user logged in now: the token of an earlier login,
    // such as for a party the app refused, fails the app's antiforgery check with 400. Fetched without app-frontend,
    // the page creates no instance.
    await request.get(`${this.#options.localtestUrl}/${this.map.id}/`, { timeout: this.#timeout });
    const cookies = await request.storageState();
    const xsrf = cookies.cookies.find((cookie) => cookie.name === 'XSRF-TOKEN')?.value ?? '';
    const parts = this.map.formDataAtInstantiation;
    const response = await request.post(
      `${this.#options.localtestUrl}/${this.map.id}/instances?instanceOwnerPartyId=${party.partyId}`,
      {
        headers: { 'X-XSRF-TOKEN': xsrf, Accept: 'application/json' },
        timeout: this.#timeout,
        ...(parts.length > 0
          ? {
              multipart: Object.fromEntries(
                parts.map(({ dataType, xml }) => [
                  dataType,
                  {
                    name: `${dataType}.xml`,
                    mimeType: 'application/xml',
                    buffer: Buffer.from(xml),
                  },
                ]),
              ),
            }
          : {}),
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

  /**
   * Opens the URL and returns once the document is read. Whether the app is ready is for `#waitUntilReady` to tell from
   * app-frontend's own signal: the browser's load event also waits for fonts and images from the CDN, which can take
   * longer than the app.
   */
  async #open(url: string): Promise<void> {
    await this.page.goto(url, { waitUntil: 'domcontentloaded', timeout: this.#timeout });
  }

  async #waitUntilReady(): Promise<void> {
    const problemsBefore = this.problems.length;
    try {
      await this.page
        .locator(appFrontend.finishedLoading)
        .waitFor({ state: 'attached', timeout: this.#timeout });
    } catch (error) {
      // Say what kept the page from loading, such as the app's 5xx responses, rather than which element was missing.
      const failed = [...new Set(this.problems.slice(problemsBefore))].filter(
        (problem) => !problem.startsWith('console:'),
      );
      throw new Error(
        [
          `app-frontend did not finish loading ${this.page.url()} in ${this.#timeout / 1000}s`,
          ...(failed.length > 0
            ? [`Responses that failed while it loaded: ${failed.join(', ')}`]
            : []),
        ].join('. '),
        { cause: error },
      );
    }
    await this.page.waitForFunction(appFrontend.isSaved, undefined, { timeout: this.#timeout });
    const errorPage = this.page.locator(appFrontend.errorPage);
    if ((await errorPage.count()) > 0) {
      const text = (await errorPage.first().innerText()).replace(/\s+/g, ' ').trim();
      const failed = [...new Set(this.problems.slice(problemsBefore))].filter(
        (problem) => !problem.startsWith('console:'),
      );
      throw new Error(
        [
          `app-frontend showed its error page at ${this.page.url()}: ${text.slice(0, 200)}`,
          ...(failed.length > 0 ? [`Responses that failed: ${failed.join(', ')}`] : []),
        ].join('. '),
      );
    }
  }

  async #waitUntilSaved(
    field: string,
    value: FieldValue,
    component: LayoutComponent,
  ): Promise<void> {
    await this.#poll(
      async () => isSavedAs(readField(await this.savedData(), field), value, component.type),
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

  async #clickAndExpectProgress(
    button: Locator,
    progress: () => Promise<unknown>,
    afterProgress: () => Promise<unknown> = () => this.#waitUntilReady(),
  ): Promise<void> {
    // An error the app answers the process with, such as a service it calls at the end that is not set up locally.
    // app-frontend shows no error report for it, so the test says what the app answered instead of timing out.
    let failed: string | undefined;
    const onResponse = async (response: Response) => {
      if (response.status() >= 500 && /\/process\/next/.test(response.url())) {
        const body = await response.text().catch(() => '');
        failed = `The app answered ${response.status()} when the process moved on: ${body.slice(0, 300)}`;
      }
    };
    this.page.on('response', onResponse);
    await button.click();
    const errorReport = this.page.locator(appFrontend.errorReport);
    const outcome = await Promise.race([
      progress().then(() => 'moved' as const),
      errorReport.waitFor({ timeout: this.#timeout }).then(() => 'blocked' as const),
    ])
      .catch((error: unknown) => {
        throw failed ? new Error(failed) : error;
      })
      .finally(() => this.page.off('response', onResponse));
    if (outcome === 'blocked') {
      throw new Error(
        `The app stopped with validation errors:\n${(await errorReport.innerText()).trim()}`,
      );
    }
    await afterProgress();
  }

  async #optionsOf(
    component: LayoutComponent,
    facts: Facts,
  ): Promise<{ value: unknown; label: string }[]> {
    if (Array.isArray(component.options)) {
      return component.options as { value: unknown; label: string }[];
    }
    // Options from the data model: one per row of a repeating group, with `{0}` in the paths standing for the row.
    const source = component.source as
      { group?: string; label?: string; value?: string } | undefined;
    if (source?.group && source.value) {
      const data = facts.data?.models[this.#currentLayoutSet().dataType];
      const rows = readField(data, source.group);
      return (Array.isArray(rows) ? rows : [])
        .map((_, row) => ({
          value: readField(data, source.value!.replace('{0}', String(row))),
          label: source.label ?? '',
        }))
        .filter(({ value }) => value !== null && value !== undefined && value !== '');
    }
    const optionsId = component.optionsId as string | undefined;
    if (!optionsId) {
      return [];
    }
    // Options the app's code makes depend on the query parameters and the mapped fields, as app-frontend sends them.
    const query: Record<string, string> = {};
    const parameters = (component.queryParameters as Record<string, unknown> | undefined) ?? {};
    for (const [name, expression] of Object.entries(parameters)) {
      const { value } = evaluateProperty(expression, facts, 'string', null);
      if (value !== null && !isUnknown(value)) {
        query[name] = String(value);
      }
    }
    const data = facts.data?.models[this.#currentLayoutSet().dataType];
    const mapping = (component.mapping as Record<string, string> | undefined) ?? {};
    for (const [field, name] of Object.entries(mapping)) {
      const value = readField(data, field);
      if (value !== null && value !== undefined) {
        query[name] = String(value);
      }
    }
    const secure = component.secure === true;
    const fixed = !secure && Object.keys(query).length === 0;
    return (
      (fixed ? this.map.codeLists[optionsId] : undefined) ??
      this.#api.options(
        optionsId,
        facts.language ?? APP_DEFAULT_LANGUAGE,
        query,
        secure ? this.route : undefined,
      )
    );
  }

  /** The layout set of the current task, from the URL, for lookups that do not need the app's state. */
  #currentLayoutSet(): LayoutSetMap {
    if (this.#stateless) {
      return this.#stateless.set;
    }
    const taskId = parseInstanceRoute(this.page.url(), this.map.id)?.taskId ?? this.route.taskId;
    return (taskId && layoutSetForTask(this.map, taskId)) || this.map.layoutSets[0];
  }

  /** The page of the stateless app the browser is on: the last part of the path, or of the hash for v4. */
  #statelessPage(): string | undefined {
    const url = new URL(this.page.url());
    const path = this.#stateless?.hashRouting
      ? url.hash.slice(1)
      : url.pathname.slice(`/${this.map.id}`.length);
    const page = path.split(/[/?]/).filter(Boolean).at(-1);
    return page && decodeURIComponent(page);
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
