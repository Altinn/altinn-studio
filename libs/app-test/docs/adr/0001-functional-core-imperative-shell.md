# 0001. The core decides and does no I/O; the adapters carry it out

Status: Accepted

## Context

app-test decides a great deal: what an app should show, which component a field is filled in with, which party to log
in as, what value to try next. It also does a great deal of I/O: it reads the app's files, calls localtest and the
app's API, and drives a browser. Mixing the two makes the decisions testable only with a running app.

## Decision

`src/domain` holds the decisions as pure functions over data. It imports nothing that does I/O: not `node:*`, not
Playwright, not `src/adapters`, `src/cli` or `src/report`. `src/adapters` gathers the data, calls the core and carries
out what it decides. `src/cli` reads arguments and chooses an adapter. `src/report` turns results into text.

This is "functional core, imperative shell", not domain-driven design: there are no entities, aggregates or
repositories, because app-test reads a model that the app owns rather than keeping state of its own.

The core asks for the outside world only where it cannot do without it, and then as a function it is given, such as
`RuleFunctionRunner`. It does not get an interface per adapter.

## Consequences

- The core is tested with vitest and no browser: most of the tests are there.
- ESLint enforces the rule with `no-restricted-imports` in `eslint.config.mjs`, and `import/no-cycle` keeps the
  dependencies one-way.
- A decision made in an adapter is a defect in the design. `fill-plan.ts` decides what the fill test does on a page,
  which value to try next and how to move on; `fill-runner.ts` fetches what a plan needs, such as a component's
  options, carries it out and plans again from what came of it.
