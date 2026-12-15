# 0005. The oracle evaluates expressions itself instead of asking app-frontend

Status: Proposed

## Context

The oracle reimplements app-frontend's expression language, its casting and formatting, and how it hides components.
That is most of `src/domain/expressions` and `src/domain/oracle`, kept in step with app-frontend by the shared
expression tests and the skips in `conformance-skips.ts`. It is the largest piece of app-test that exists only because
of how app-test is built, not because of the problem.

There are two ways to have less of it:

1. Read app-frontend's own verdicts, such as through a test hook that app-frontend exposes outside production. Most of
   the evaluator and much of the DOM contract (0003) would go.
2. Share one evaluator, moved out of app-frontend into a package that both use.

## Decision

Keep the independent oracle for now. An oracle that shares app-frontend's code or its verdicts shares its defects:
smoke could then only find faults in how app-frontend renders, not in what it decides. Two independent implementations
that must agree find defects in either.

## Consequences

- The evaluator stays, and so does the cost of keeping it in step with app-frontend.
- Revisit this when the shared expression tests stop catching drift, or when app-frontend's evaluator can be used
  without React and app-frontend's state. How tightly it is bound to them has not been checked.
