import type { Browser } from '@playwright/test';

import { type AppMap, layoutSetForTask } from '../domain/app-map/app-map.ts';
import type { Finding } from '../domain/app-map/findings.ts';
import type { FieldValue } from '../domain/form-data.ts';
import {
  chooseMove,
  type ComponentRef,
  type FillAction,
  type FillContext,
  type FillOutcome,
  MAX_MOVE_RETRIES,
  type MoveAction,
  nextFields,
  noWayOn,
  type Options,
  otherDataTypes,
  outcomeOfFailedMove,
  pageCheck,
  planBrowserFill,
  type Planned,
  planExtras,
  planRetry,
  planRetryIn,
  planRows,
  planSubform,
  refillsAfterMessage,
  refOf,
  shownChanges,
  subformsOn,
  validationMessages,
  visibleOn,
} from '../domain/fill-plan.ts';
import type { LayoutComponent } from '../domain/layout/layout.ts';
import type { Oracle } from '../domain/oracle/visibility.ts';
import type { ValueSource } from '../domain/test-data/generate.ts';
import { appMap } from './app-directory.ts';
import { AppSession, type SessionOptions } from './app-session.ts';
import { appFrontend } from './app-frontend.ts';
import { type Evidence, screenshotChecked } from './evidence.ts';
import { runSteps } from './scenario-runner.ts';
import { type ComponentResult, componentResults } from './smoke-runner.ts';

export type { ComponentRef, FillOutcome };

/** One field the test filled in, and what the app showed or hid because of it. */
export interface FillEvent extends ComponentRef {
  field: string;
  value?: FieldValue;
  /** The text the user sees for the value, such as `Ja` for the option `true`. */
  valueText?: string;
  /** Where the value came from: an option, the data model's type or pattern, or what the field is about. */
  source?: ValueSource;
  /** What the field was taken to be, such as `email`, when `source` is `kind`. */
  kind?: string;
  /** 0 for the first value tried, higher when the app refused the earlier ones. */
  attempt: number;
  /**
   * How the value got in: typed and chosen in the browser as a user does, saved through the app's API for a component
   * the test cannot fill in yet, or uploaded as a file.
   */
  via: 'browser' | 'api' | 'upload';
  /** The values saved through the API, by binding, such as `zipCode`, when `via` is `api`. */
  values?: Record<string, unknown>;
  /** Why the field could not be filled in. */
  error?: string;
  appeared: ComponentRef[];
  disappeared: ComponentRef[];
}

/** How the test left a page: with Next, by submitting the task, or not at all. */
export interface FillMove {
  action: MoveAction;
  ok: boolean;
  /** How many times the test tried, with new values after the app's validation stopped it. */
  attempts: number;
  /** The app's validation messages from the last attempt that it stopped. */
  messages?: string[];
  error?: string;
  /** Where the move led: the next page, or the task the process went on to. */
  to?: string;
}

export interface FillPage {
  page: string;
  label?: string;
  task?: string;
  filled: FillEvent[];
  /** Every component on the page after filling in, what the oracle expected and whether the app did so. */
  components: ComponentResult[];
  /** Console errors and 5xx responses while the page was filled in and checked. */
  problems: string[];
  screenshot?: string;
  move: FillMove;
}

export interface FillReport {
  kind: 'fill';
  app: string;
  appDir: string;
  /** The test filled in every page, submitted, and the app showed and hid what the oracle expected throughout. */
  ok: boolean;
  seconds: number;
  party?: string;
  instance?: string;
  pages: FillPage[];
  /**
   * How far the test got: the process ended, the task was submitted and the process went on to a task the test
   * cannot fill in, validation blocked it, it found no way on, or it broke.
   */
  outcome: FillOutcome;
  /** The task the process went on to when the test stopped there. */
  endedIn?: string;
  findings: Finding[];
  fatal?: string;
}

const MAX_PAGE_VISITS = 40;
const MAX_FILL_ROUNDS = 4;
/** The most times a plan is made again with the options it asked for. */
const MAX_OPTION_PASSES = 3;

const messageOf = (error: unknown) =>
  error instanceof Error ? error.message.split('\nCall log:')[0].trim() : String(error);

/**
 * Carries out on a running app what src/domain/fill-plan.ts decides: it fetches what a plan needs, such as the options
 * a component offers, does what the plan says in the browser or through the app's API, and reports what came of it.
 */
class FillRun {
  readonly report: FillReport;
  readonly #session: AppSession;
  readonly #map: AppMap;
  readonly #evidence?: Evidence;

  constructor(session: AppSession, map: AppMap, report: FillReport, evidence?: Evidence) {
    this.#session = session;
    this.#map = map;
    this.report = report;
    this.#evidence = evidence;
  }

  /**
   * Makes a plan from the oracle as it is now, and again with the options it asked for, until it asks for none. A
   * component whose options cannot be fetched offers none.
   */
  async #planned<T>(plan: (context: FillContext) => Planned<T>): Promise<T> {
    const oracle = await this.#session.oracle();
    const known = new Map<LayoutComponent, Options>();
    const context: FillContext = {
      map: this.#map,
      oracle,
      options: (component) => known.get(component),
    };
    for (let pass = 0; ; pass += 1) {
      const { plan: result, needs } = plan(context);
      const missing = needs.filter((component) => !known.has(component));
      if (missing.length === 0 || pass >= MAX_OPTION_PASSES) {
        return result;
      }
      for (const component of missing) {
        known.set(component, await this.#session.optionsOf(component).catch(() => []));
      }
    }
  }

  /** Runs the action, and notes on the event what appeared and disappeared on the page because of it. */
  async #observed(page: string, event: FillEvent, action: () => Promise<void>): Promise<FillEvent> {
    const before = visibleOn(await this.#session.oracle(), page);
    try {
      await action();
    } catch (error) {
      return { ...event, error: messageOf(error) };
    }
    Object.assign(event, shownChanges(before, visibleOn(await this.#session.oracle(), page)));
    return event;
  }

  /**
   * Fills in a field in the browser with the value for the attempt, if it is still shown: an earlier answer on the page
   * can have hidden it. Returns undefined when it was not shown any more.
   */
  async #fill(
    page: string,
    componentId: string,
    field: string,
    attempt: number,
  ): Promise<FillEvent | undefined> {
    const planned = await this.#planned((context) => {
      const fill = planBrowserFill(context, page, componentId, field, attempt);
      return {
        plan: fill,
        needs: fill.kind === 'needs-options' ? [fill.component] : [],
      };
    });
    if (planned.kind !== 'fill') {
      return undefined;
    }
    const { check, generated, valueText } = planned;
    const event: FillEvent = {
      ...refOf(check),
      field,
      attempt,
      via: 'browser',
      appeared: [],
      disappeared: [],
    };
    if (!generated) {
      return {
        ...event,
        error: 'No value could be made: the options or the type of the field are not known',
      };
    }
    Object.assign(event, generated, valueText ? { valueText } : {});
    return this.#observed(page, event, () => this.#session.fill(field, generated.value));
  }

  async #fillRounds(page: string, filled: FillEvent[], tried: Set<string>) {
    for (let round = 0; round < MAX_FILL_ROUNDS; round += 1) {
      const next = nextFields(await this.#session.oracle(), page, tried);
      if (next.length === 0) {
        return;
      }
      for (const { check, field } of next) {
        tried.add(field);
        const event = await this.#fill(page, check.renderedId, field, 0);
        if (event) {
          filled.push(event);
        }
      }
    }
  }

  /**
   * A plan that adds the fields it plans for to `tried`, made from a copy each time, so a plan made again with the
   * options it asked for starts from the same fields.
   */
  async #plannedWith(
    tried: Set<string>,
    plan: (context: FillContext, tried: Set<string>) => Planned<FillAction[]>,
  ): Promise<FillAction[]> {
    let latest = new Set(tried);
    const actions = await this.#planned((context) => {
      latest = new Set(tried);
      return plan(context, latest);
    });
    for (const field of latest) {
      tried.add(field);
    }
    return actions;
  }

  async #subformActions(page: string): Promise<FillAction[]> {
    const oracle = await this.#session.oracle();
    const actions: FillAction[] = [];
    for (const shown of subformsOn({ map: this.#map, oracle }, page)) {
      const existing =
        shown.entries > 0
          ? await this.#session.dataOf(shown.subform.dataType).catch(() => undefined)
          : undefined;
      const action = await this.#planned((context) => planSubform(context, shown, existing));
      if (action) {
        actions.push(action);
      }
    }
    return actions;
  }

  async #fillPage(page: string, filled: FillEvent[]) {
    const tried = new Set<string>();
    await this.#fillRounds(page, filled, tried);
    // Planned from the page as the fields left it, and carried out in order, as the test did before.
    const actions = [
      ...(await this.#plannedWith(tried, (context, fields) => planExtras(context, page, fields))),
      ...(await this.#plannedWith(tried, (context, fields) => planRows(context, page, fields))),
      ...(await this.#subformActions(page)),
    ];
    for (const action of actions) {
      filled.push(await this.#carryOut(page, action, 0));
    }
    await this.#fillRounds(page, filled, tried);
  }

  /** Does what the action says, through the app's API or by uploading, and reports it as a fill event. */
  async #carryOut(page: string, action: FillAction, attempt: number): Promise<FillEvent> {
    const base = { ...refOf(action.check), attempt, appeared: [], disappeared: [] };
    switch (action.kind) {
      case 'save': {
        const event: FillEvent = {
          ...base,
          field: Object.keys(action.values).join(', '),
          via: 'api',
          values: action.byKey,
        };
        return this.#observed(page, event, () => this.#session.saveFields(action.values));
      }
      case 'upload': {
        const event: FillEvent = { ...base, field: action.check.id, via: 'upload' };
        const { files } = action;
        if (!files) {
          return {
            ...event,
            error: `No test file of a type the data type accepts: ${action.allowed.join(', ')}`,
          };
        }
        event.value = files.map(({ name }) => name).join(', ');
        return this.#observed(page, event, async () => {
          for (const file of files) {
            await this.#session.upload(action.check.renderedId, action.check.id, file);
          }
          // A FileUploadWithTag asks the user to choose a tag for each attachment after the upload.
          if (action.check.type === 'FileUploadWithTag') {
            const tags = await this.#session.tagAttachments(action.component, action.check.id);
            if (tags.length > 0) {
              event.valueText = `${event.value} (${[...new Set(tags)].join(', ')})`;
            }
          }
        });
      }
      case 'add-entry':
      case 'replace-data': {
        const event: FillEvent = {
          ...base,
          field: action.dataType,
          via: 'api',
          values: action.data,
        };
        try {
          await (action.kind === 'add-entry'
            ? this.#session.addSubformEntry(action.dataType, action.data)
            : this.#session.replaceData(action.dataType, action.data));
        } catch (error) {
          return { ...event, error: messageOf(error) };
        }
        return event;
      }
    }
  }

  /** Whether app-frontend shows one of the validation messages inside the component, next to the field. */
  async #hasMessage(componentId: string, messages: string[]): Promise<boolean> {
    const text = await this.#session.page
      .locator(appFrontend.component(componentId))
      .first()
      .innerText({ timeout: this.#session.renderTimeout })
      .catch(() => '');
    return messages.some((message) => text.includes(message));
  }

  /**
   * Fills in again, with the next value, the text, number and date fields the app shows a validation message for.
   * Fields the app accepted and choices stay as they are, so the page keeps its shape.
   */
  async #refill(
    page: string,
    filled: FillEvent[],
    attempt: number,
    messages: string[],
  ): Promise<Set<string>> {
    const latest = new Map(
      filled.filter((event) => event.value !== undefined).map((event) => [event.id, event]),
    );
    const again: FillEvent[] = [];
    for (const event of latest.values()) {
      if (refillsAfterMessage(event.type) && (await this.#hasMessage(event.id, messages))) {
        again.push(event);
      }
    }
    for (const earlier of again) {
      const event = await this.#fill(page, earlier.id, earlier.field, attempt);
      if (event) {
        filled.push(event);
      }
    }
    return new Set(again.map(({ field }) => field));
  }

  /** Fills in again, with the next value, the fields the app's backend reports an error on. */
  async #retryInvalid(page: string, filled: FillEvent[], attempt: number, done: Set<string>) {
    const issues = await this.#session.invalidFields();
    const oracle: Oracle = await this.#session.oracle();
    for (const dataType of otherDataTypes(oracle, issues)) {
      const existing = await this.#session.dataOf(dataType).catch(() => undefined);
      if (!existing) {
        continue;
      }
      const action = await this.#planned((context) =>
        planRetryIn(context, dataType, existing, issues, attempt),
      );
      if (action) {
        filled.push(await this.#carryOut(page, action, attempt));
      }
    }
    const filledInBrowser = new Map(
      filled.filter((event) => event.via === 'browser').map((event) => [event.field, event.id]),
    );
    const retry = await this.#planned((context) =>
      planRetry(context, issues, filledInBrowser, attempt, done),
    );
    for (const { id, field } of retry.refill) {
      const event = await this.#fill(page, id, field, attempt);
      if (event) {
        filled.push(event);
      }
    }
    if (retry.save) {
      filled.push(await this.#carryOut(page, retry.save, 0));
    }
  }

  async #move(
    action: MoveAction,
    page: string,
    filled: FillEvent[],
    hiddenButtons: string[],
  ): Promise<FillMove> {
    if (action === 'none') {
      return { action, ok: false, attempts: 0, error: noWayOn(hiddenButtons) };
    }
    for (let attempt = 0; ; attempt += 1) {
      try {
        await (action === 'next' ? this.#session.next() : this.#session.submit());
        return { action, ok: true, attempts: attempt + 1 };
      } catch (error) {
        const message = messageOf(error);
        const messages = validationMessages(message);
        if (!messages || attempt >= MAX_MOVE_RETRIES) {
          return {
            action,
            ok: false,
            attempts: attempt + 1,
            ...(messages ? { messages } : { error: message }),
          };
        }
        const refilled = await this.#refill(page, filled, attempt + 1, messages);
        await this.#retryInvalid(page, filled, attempt + 1, refilled);
      }
    }
  }

  async run(): Promise<void> {
    let lastPage: string | undefined;
    for (let visit = 0; visit < MAX_PAGE_VISITS; visit += 1) {
      const oracle = await this.#session.oracle();
      const page = oracle.facts.currentPage!;
      const task = oracle.facts.task?.taskId;
      const problemsBefore = this.#session.problems.length;
      const filled: FillEvent[] = [];
      await this.#fillPage(page, filled);

      const settled = await this.#session.oracle();
      const check = pageCheck(settled, page);
      const expected = Object.fromEntries(
        (check?.components ?? [])
          .filter((component) => component.visible !== 'unknown')
          .map((component) => [component.renderedId, component.visible === true]),
      );
      let screenshot: string | undefined;
      const { steps } = await runSteps(this.#session, [{ components: expected }], async (step) => {
        if (this.#evidence) {
          const name = `${String(visit + 1).padStart(2, '0')}-${page}`;
          screenshot = await screenshotChecked(
            this.#session.page,
            this.#evidence,
            name,
            step.failures,
            expected,
          );
        }
      });
      const pageReport: FillPage = {
        page,
        ...(check?.label ? { label: check.label } : {}),
        ...(task ? { task } : {}),
        filled,
        components: check ? componentResults({ ...check, visible: true }, steps[0]) : [],
        problems: [...new Set(this.#session.problems.slice(problemsBefore))],
        ...(screenshot ? { screenshot } : {}),
        move: { action: 'none', ok: false, attempts: 0 },
      };
      this.report.pages.push(pageReport);

      const { action, hiddenButtons } = chooseMove(settled, page);
      pageReport.move = await this.#move(action, page, filled, hiddenButtons);
      if (!pageReport.move.ok) {
        this.report.outcome = outcomeOfFailedMove(action, pageReport.move.messages);
        return;
      }
      if (action === 'submit') {
        const state = await this.#session.processState();
        if (state.ended) {
          pageReport.move.to = 'the end of the process';
          this.report.outcome = 'process-ended';
          return;
        }
        pageReport.move.to = state.taskId;
        if (!state.taskId || !layoutSetForTask(this.#map, state.taskId) || state.taskId === task) {
          this.report.outcome = 'submitted';
          this.report.endedIn = state.taskId;
          return;
        }
      } else {
        const now = (await this.#session.oracle()).facts.currentPage;
        pageReport.move.to = now;
        if (now === page || now === lastPage) {
          this.report.outcome = 'stuck';
          pageReport.move.ok = false;
          pageReport.move.error = `Next did not lead to a new page: the test is on ${now}`;
          return;
        }
      }
      lastPage = page;
    }
    this.report.outcome = 'stuck';
    this.report.fatal = `The test visited ${MAX_PAGE_VISITS} pages without reaching the end`;
  }
}

/**
 * Starts the app in its own browser context and fills it in from start to end as a user would: on each page it
 * fills in what is shown with values made from the options and the data model, notes what appears and disappears,
 * checks what is shown against the oracle, and moves on with Next or submit, trying new values when validation stops
 * it. With `evidence`, it saves a screenshot of each page with what was checked outlined.
 */
export async function runFillThrough(
  browser: Browser,
  appDir: string,
  options: SessionOptions,
  evidence?: Evidence,
): Promise<FillReport> {
  const started = Date.now();
  const map = appMap(appDir);
  const report: FillReport = {
    kind: 'fill',
    app: map.id,
    appDir,
    ok: false,
    seconds: 0,
    pages: [],
    outcome: 'error',
    findings: map.findings,
  };
  // An app with its own frontend has no layouts: there is nothing the test can derive a test from.
  if (map.layoutSets.length === 0) {
    report.fatal = 'The app has no layouts in App/ui, so there is nothing to test it from';
    return report;
  }
  const context = await browser.newContext();
  try {
    const session = new AppSession(await context.newPage(), map, options);
    await session.start();
    report.party = `${session.party!.userId}.${session.party!.partyId}`;
    report.instance = `${session.route.partyId}/${session.route.instanceGuid}`;
    await new FillRun(session, map, report, evidence).run();
  } catch (error) {
    report.outcome = 'error';
    report.fatal = messageOf(error);
  } finally {
    await context.close();
    report.seconds = Math.round((Date.now() - started) / 100) / 10;
  }
  const consistent = report.pages.every(
    (page) =>
      page.components.every((component) => component.ok !== false) && page.problems.length === 0,
  );
  report.ok = (report.outcome === 'process-ended' || report.outcome === 'submitted') && consistent;
  return report;
}
