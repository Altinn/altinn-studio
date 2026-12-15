# 0002. The oracle answers Unknown instead of guessing

Status: Accepted

## Context

The oracle says what an app should show. It cannot always know: an expression may call `externalApi`, read options
that the app's code makes, or use one of app-frontend's built-in texts. A full oracle is rarely possible for a
system like this; a partial one is the norm.

## Decision

Every evaluation returns `Outcome = Value | Unknown`. `Unknown` carries a reason in plain words. A component whose
visibility depends on an `Unknown` gets the verdict `'unknown'` and is not checked. Errors that app-frontend would also
fail on are `ExpressionError`, and the oracle uses the property's default value as app-frontend does.

## Consequences

- The oracle never reports a mismatch it cannot stand behind.
- A green smoke run says nothing about what was not decided. Reports count `undecided` per page; they should also say
  what was skipped and why, such as the rows of repeating groups, tabs and hidden pages.
- The oracle's own correctness is checked against the expression tests that app-frontend and the backend share, in
  `conformance.test.ts`.
