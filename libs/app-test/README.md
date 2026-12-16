# @altinn-studio/app-test

End-to-end tests for Altinn apps, written against the data model rather than the DOM. A test names the fields it
fills and checks. The library finds the components bound to them, drives the app in a browser as a user does, and
waits on the app's own signals instead of sleeping. It is built for agents as much as for people: `app-test map`
describes an app in Markdown, and `app.explain` says in plain words why a field is shown or hidden.

The library has an oracle: an evaluator of the app's expressions and legacy rules that says what the app should show.
The smoke test opens every page and checks the app against it. The oracle answers Unknown where the data it has is not
enough to decide, and never guesses.

It runs against apps on [localtest](../../src/Runtime/localtest), started with `studioctl env up` and
`studioctl run -p <appDir> --detach`. It supports v8 apps, which run app-frontend v4, and v9 apps.

## Install

In this repository, add `"@altinn-studio/app-test": "workspace:*"` and `@playwright/test` to the dev dependencies.
The package runs as TypeScript source, so Node.js 24 or later can run its CLI directly.

## Writing tests

```ts
import { test, expect } from '@altinn-studio/app-test';

test.use({ appDir: '../my-app' });

test('ektefelle vises bare for gifte', async ({ app }) => {
  await app.start({ party: 'person', data: { Person: { Navn: 'Ola' } }, page: 'sivilstand' });
  await app.fill('Person.Sivilstand', 'gift');
  await expect(app.field('Ektefelle.Navn')).toBeVisible();
  await app.goToPage('oppsummering');
  await app.next();
  await app.submit();
  expect(await app.savedData()).toMatchObject({ Person: { Sivilstand: 'gift' } });
  console.log(await app.explain('Ektefelle.Navn'));
});
```

- `appDir` is the app's repository folder, the one that holds `App/`. It defaults to `APP_TEST_APP_DIR`, then the
  working directory. `localtestUrl` defaults to `APP_TEST_LOCALTEST_URL`, then `http://local.altinn.cloud:8000`.
- Before a step checks what is shown, it waits for the app to settle: app-frontend has saved its changes and has no
  calls to the app in flight. It then gives each component `renderTimeout` ms, 1 second by default, to be shown or
  hidden as expected before it calls a mismatch.
- `start` logs in through localtest and opens the app, which creates an instance. When the app asks the user to pick
  an instance or a party first, `start` creates the instance through the app's API. Without `party`, it picks a test
  user and party that the app's allowed party types and `policy.xml` accept, from the test users localtest has for
  the app. `party` is `person`, `org` or a party id. `data` is merged into the form data, which `start` saves through
  the app's API before the first page shows.
- `fill` finds the component bound to the field, on the current page first, and uses it the way a user does. It
  supports Input, TextArea, RadioButtons, Checkboxes, Dropdown and Datepicker. Give a Datepicker an ISO date and
  Checkboxes a list. It returns when the app has saved the value.
- `field` is a Playwright locator for the components bound to a field.
- `next` clicks Next and fails with the app's validation messages when they stop it. `submit` clicks the submit
  button and waits until the process moves on.
- `savedData` is the form data the app has saved for the current task, or the last one when the process has ended.
- `explain` lists every rule that can hide the components bound to a field, what it evaluates to and the values it
  read.

[e2e](e2e) has tests against a v8 and a v9 app that show the API in use.

### Tests written as data

Most tests need no code: a test is the steps a user takes, written as data. `scenario` runs one in Playwright, and
`app-test run` runs the same steps from JSON files.

```ts
import { scenario, test } from '@altinn-studio/app-test';

test.use({ appDir: '../my-app' });

scenario('ektefelle vises bare for gifte', {
  party: 'person',
  steps: [
    { page: 'sivilstand', fill: { 'Person.Sivilstand': 'gift' }, visible: ['Ektefelle.Navn'] },
    { page: 'oppsummering', next: true },
    { submit: true },
    { saved: { Person: { Sivilstand: 'gift' } } },
  ],
});
```

A test has `steps` and can have a `name`, a `party` and `data`, which `start` takes. A step does its parts in this
order: it goes to `page`, fills in each field in `fill`, checks `visible`, `hidden`, `components` and `saved`, and
then moves on with `next` or `submit`. To check what follows a move, write the check in the next step. `visible` and
`hidden` name data model fields, `components` names components by the id app-frontend renders them with, and `saved`
names the fields the saved form data must have. A test fails with every check that did not hold, one line each, and
stops at the first part it cannot carry out, such as validation that stops Next.

The smoke test is a test written as data too: for each page the oracle says is shown, a step that goes to the page and
checks each component the oracle can decide.

## CLI

- `app-test run <appDir> [<test.json>...] [--json <file>]` runs tests written as JSON against the app, by default
  every file in `<appDir>/app-test`. A file that is not a valid test is reported with every problem in it.
  [expression-validation-test](../../src/test/apps/expression-validation-test/app-test) has examples.
- `app-test map <appDir> [--json]` prints the pages in their order, the components with their data bindings, the
  rules that hide them or make them required, and defects found in the app's configuration, such as a summary of a
  page that does not exist.
- `app-test smoke <appDir...> [--parallel <n>] [--json <file>]` starts each app in its own browser context, all in
  one browser, and checks that the app creates an instance and that each page the oracle says is shown renders
  without console errors or 5xx responses. On each page it checks that every component, and the children of groups
  and grids, is shown or hidden as the oracle says. A mismatch that an app defect explains is reported with the
  defect, not as a failure of the app. `--parallel` is how many apps run at once, 4 by default.
  - `--fill` fills in each page with values made from the options, the data model and what each field is about, and
    goes on with Next and submit to the end of the process, checking each page against the oracle on the way.
  - `--screenshots <dir>` saves each checked page with what was checked outlined: green as expected, red against the
    oracle, in a folder per app.

`run` and `smoke` also take `--localtest <url>`, which defaults to `APP_TEST_LOCALTEST_URL` and then
`http://local.altinn.cloud:8000`, `--timeout <s>`, how long to wait for a page or the app, 30 seconds by default, and
`--headed`, which shows the browser. Each command takes only its own flags: an unknown flag is an error.

`app-test --help` prints the usage. The exit code is 0 when everything passed, 1 when a test or an app failed, 2 for
wrong usage and 3 when the run could not start, such as for an app folder without `App/`.

## What the oracle knows

The oracle evaluates expressions the way app-frontend does, including how it casts values and the errors it fails
with. It passes the expression tests that app-frontend and the backend share, in
[src/common/expression-tests](../../src/common/expression-tests), except:

- the tests that suite disables for app-frontend, since the oracle follows app-frontend
- `displayValue` of components whose display value depends on more than the data and static options, such as
  Datepicker, Address or the lookups and uploads. The oracle answers Unknown for them, and the tests check that it
  does.

What it reads from a running app: the form data of the current task, the instance, the permissions in the current
task, the frontend settings, the text resources and the language. The layouts, page order and static code lists come
from the app's files. `dataModel` and `component` read relative to the row they are evaluated in, as in repeating
groups.

It answers Unknown, and says why, for:

- `externalApi`, and options that come from the app's code rather than from `App/options`
- app-frontend's built-in texts, such as the default button texts, which `text` and the `a` date token read
- legacy rules in repeating groups, and any legacy rule when RuleHandler.js cannot run. RuleHandler.js runs in a
  separate Node.js context with a time limit.
- a component whose visibility depends on any of the above

The smoke test does not check the children of repeating groups, tabs and accordions, since the app renders them only
for the row being edited or the panel that is open.

## Code

`src/domain` decides and does no I/O: what the app should show, which component a field is filled in with, and what
a test written as data says. `src/adapters` carry it out: `AppSession` drives the browser and calls the app and
localtest, and `scenario-runner.ts` runs steps on it, for tests written as data and for the smoke test alike.
`src/report` turns results into text, and `src/cli` reads the arguments and chooses a command. ESLint enforces that
`src/domain` imports none of the others, nor `node:*` or Playwright. [docs/adr](docs/adr) records why the code is
built this way.

The package exports two entry points. `@altinn-studio/app-test` is for writing and running tests: `test`, `expect`,
`scenario`, `AppSession`, `runScenario`, `runSmoke`, `runFillThrough` and their types.
`@altinn-studio/app-test/experimental` is what app-test knows about apps, such as the app map, the expression
evaluator and the oracle, for tools built on it. It may change in any version before 1.0.

Two files say what the library depends on:

- [components.ts](src/domain/layout/components.ts) lists every component type and what app-test knows about it: how
  `fill` fills it in, whether it has a display value and whether the smoke test checks its children.
- [app-frontend.ts](src/adapters/app-frontend.ts) lists what the library reads from the page app-frontend renders, such
  as `data-componentid` and the element it waits for while the page loads. app-frontend does not document these, so a
  change to them there breaks app-test.

## Checks

`yarn typecheck`, `yarn lint`, `yarn format:check` and `yarn test` need no running apps, and run in CI on every pull
request that touches the package. `yarn test` includes the shared expression tests and the map of every app in
`src/test/apps`, kept as golden files in `src/adapters/__golden__`; `yarn test -u` accepts a changed map. `npx playwright test -c e2e` needs the apps in [e2e](e2e) running on localtest.
