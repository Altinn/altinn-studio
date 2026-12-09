# @altinn-studio/app-test-lab

A local dashboard that smoke tests many Altinn apps on one machine and keeps the history. Point it at a folder of
app repositories, such as the ~750 production apps fetched to disk, start a run of all of them or of the ones that
failed, and watch the results come in. It shows which apps pass, which fail and why, and which cannot run on this
machine at all.

It is a first version for one person on one machine. It binds to 127.0.0.1 only and has no login.

## Start it

localtest has to run, since every app runs against it:

```sh
studioctl env up
yarn workspace @altinn-studio/app-test-lab start
```

`start` builds the UI and starts the lab, which prints its address, <http://127.0.0.1:4400> by default. To start it
without building the UI again, run `node src/cli/app-test-lab.ts` in this folder. Options:

- `--apps <dir>`: the folder with one folder per app, by default `~/Documents/fetch-apps/all-apps`.
- `--extra <dir>`: another folder of apps, or one app. Can be given more than once, for example
  `--extra ../../src/test/apps` for the v9 test apps in this repository.
- `--data <dir>`: where the lab keeps its SQLite database, by default `~/.app-test-lab`.
- `--port <port>`, `--concurrency <n>` and `--localtest <url>`.

`yarn dev` starts Vite with the UI and sends `/api` to a lab that runs on port 4400.

## How it relates to @altinn-studio/app-test

[@altinn-studio/app-test](../app-test) tests one app: its smoke test opens every page the oracle says is shown and
checks the app against it. The lab runs that smoke test, `runSmoke`, for many apps. For each app it builds the app
with `dotnet build`, starts it with `studioctl run --skip-build --detach`, runs the smoke test in a browser context of
one shared browser, and stops the app with `studioctl stop`. Builds run in their own, smaller pool while earlier
apps are tested, since `dotnet build` uses several cores of its own. An app that already runs on localtest, started by someone
else, is tested as it runs and left running.

## What it shows

Each app result is one of:

- passed
- failed, with a category: the build failed, the app did not start, login or access was refused, the page logged a
  console error or got a 5xx response, the app showed or hid a component against the oracle, or the test itself broke
  or timed out
- cannot run here, such as an app on .NET 10 when that runtime is not installed, or on an Altinn.App version
  app-test does not support. This is not a failure of the app.

An app is flaky when it both passed and failed within its three latest tests. The lab keeps the smoke report of each
result, and the findings in it: mismatches with the oracle, page errors and defects in the app's configuration.

A run that a restart of the lab interrupted is marked as stopped by the restart. Runs wait in a queue and run one at
a time. Cancelling a run cancels the apps that have not started; the apps under test finish first.

## Code

`src/domain` holds the rules: the catalog of apps, which apps a selection covers, how a smoke report is classified
and how the apps and service owners stand. It does no I/O. `src/application` runs the apps through build, start,
test and stop, and answers the UI's questions, through the ports in `ports.ts`. `src/adapters` implement the ports
with the file system, `dotnet`, `studioctl`, Playwright and `node:sqlite`, and serve the JSON API and the events with
`node:http`. `src/ui` is the React UI, built with Vite and Designsystemet.

## Left out

- AI interpretation of the failures, a view scoped to one service owner, branch coverage, and choosing the
  app-frontend version to run against
- test levels beyond the smoke test
- running more than one run at a time
- stopping the apps of a run when the lab itself is stopped in the middle of it. `studioctl stop --all` stops them.

## Checks

`yarn typecheck`, `yarn lint`, `yarn format:check` and `yarn test` need no running apps.
