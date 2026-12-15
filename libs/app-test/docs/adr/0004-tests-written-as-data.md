# 0004. Tests are written as data, and the smoke test is one of them

Status: Accepted

## Context

Most end-to-end tests of an app are the same few actions: go to a page, fill in fields, check what is shown, move on.
Writing them as code invites selectors and sleeps, and every test reimplements the same waiting.

## Decision

A test is a `Scenario` of `Step`s, as JSON or in a Playwright spec through `scenario()`. A step does its parts in a
fixed order: page, fill, checks, then next or submit. `parseScenario` turns JSON into a `Scenario` and reports every
problem at once. One engine, `runSteps`, runs steps for tests written by people and for the steps the smoke test plans
from the oracle.

## Consequences

- People and agents can write tests without code, and `app-test run` runs them from `<appDir>/app-test`.
- How a step waits and checks is decided once, in `scenario-runner.ts`.
- A step cannot express what the fixed order does not allow. Tests that need more use `AppSession` directly.
