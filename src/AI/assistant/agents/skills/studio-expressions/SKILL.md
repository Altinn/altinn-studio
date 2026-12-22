---
name: studio-expressions
description: Write dynamic expressions, the JSON arrays that set hidden, required, readOnly and texts in layouts and drive expression validation and gateway conditions. Covers types, comparisons, functions and common mistakes.
---

```json
"hidden": ["notEquals", ["component", "har-barn"], "ja"]
```

- `hidden` is `true` to hide. A validation `condition` is `true` when the value is wrong.
- Read a field with `["dataModel", "Person.Navn"]`. A path alone is only text.
- `component` gives `null` when the component is hidden. `dataModel` gives the stored value.
- `equals` compares as text: `true` equals `"true"`, but not `1` or `"ja"`. Compare with the value that the data holds.
- Test one answer of `Checkboxes` with `["commaContains", <value>, "x"]`, and compare dates with `compare`.
- `if` is `["if", condition, value, "else", other]`.
- Every array is a function call, so there are no literal lists.
- Leave out the index to read the same row of a repeating group. From outside the group, `component` cannot read a row.
- To hide many components with one condition, hide their group or page.

## In the backend

The backend also evaluates `hidden`, `required`, validation, calculations and gateways. In these:

- Do not use `displayValue`, `formatNumber`, `optionLabel`, `linkToPage`, `linkToComponent`, `value`, `authContext` or
  `externalApi`. The backend does not have them.
- Do not compare the result of `round`. The backend gives text such as `"1,234.50"`.
- Make sure that the expression works when a value is `null`. An expression that fails can stop the user from
  submitting. In the browser, a `hidden` that fails shows the component.

`readOnly` does not stop a change through the API.

## v8 and v9

- v8 has no `formatNumber`, and its frontend has no `list`, `object`, `jmespath`, `sum`, `average` or `count`.
- A stored, computed value goes in `App/models/<data type ID>.calculation.json`, not in the layout. `calculations` is an
  object with the field as key in v8, from 8.12.4, and a list in v9.

## Docs

- v8: [expressions and functions](https://docs.altinn.studio/nb/altinn-studio/v8/reference/logic/expressions/),
  [calculations](https://docs.altinn.studio/nb/altinn-studio/v8/reference/logic/dataprocessing/calculation/)
- v9: [functions](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/expressions/reference/functions/),
  [calculations](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/data/dataprocessing/calculation/)
