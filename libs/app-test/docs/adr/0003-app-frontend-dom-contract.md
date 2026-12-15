# 0003. What app-test reads from app-frontend's page is kept in one file

Status: Accepted

## Context

app-test drives apps through the page app-frontend renders. app-frontend does not document that page as an API, so
app-test depends on details such as `data-componentid`, the `form-content-` ids and the `summary-` prefix. A change to
any of them breaks every test.

## Decision

Every selector and every fact read from app-frontend's DOM lives in `src/adapters/app-frontend.ts`, and every URL it
routes with in `src/adapters/routes.ts`, each with a comment that says why app-test needs it. Nothing else in app-test
writes a selector for app-frontend's markup.

## Consequences

- A change in app-frontend is fixed in one place.
- The contract is still informal. Running `app-test smoke` in app-frontend's pipeline would make it a consumer-driven
  contract test, so that a change that breaks app-test fails there before it merges. That needs agreement with the
  app-frontend team.
