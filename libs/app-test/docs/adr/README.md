# Architecture decisions

Each file records one decision that shapes app-test, why it was made and what it costs. A decision that a check
enforces says which check. To change a decision, write a new record that replaces the old one, rather than editing it.

| Record                                           | Decision                                                               | Status   |
| ------------------------------------------------ | ---------------------------------------------------------------------- | -------- |
| [0001](0001-functional-core-imperative-shell.md) | The core decides and does no I/O; the adapters carry it out            | Accepted |
| [0002](0002-unknown-instead-of-a-guess.md)       | The oracle answers Unknown instead of guessing                         | Accepted |
| [0003](0003-app-frontend-dom-contract.md)        | What app-test reads from app-frontend's page is kept in one file       | Accepted |
| [0004](0004-tests-written-as-data.md)            | Tests are written as data, and the smoke test is one of them           | Accepted |
| [0005](0005-independent-oracle.md)               | The oracle evaluates expressions itself instead of asking app-frontend | Proposed |
