---
name: studio-validation
description: Choose and set up validation of form data. Covers data model constraints, required fields, expression validation in validation.json, C# validators, when messages show, where their texts come from, and what the backend checks on process/next.
---

Use the first of these that can express the rule:

1. `required` on the component.
2. A limit in the data model, such as `pattern` or `maximum`.
3. A rule in `App/models/<data type ID>.validation.json`, for rules across fields.
4. A validator in C#. The studio-app-lib skill has the interfaces.

## Turn on the backend checks

In v8, the backend checks `required` and `validation.json` only when `App/appsettings.json` has both settings:

```json
"AppSettings": {
  "RequiredValidation": true,
  "ExpressionValidation": true
}
```

They are on by default in v9. Do not add them, and do not remove a `RemoveHiddenData: false` that the app has.

## validation.json

```json
{
  "$schema": "<the app's schema address>/validation/validation.schema.v1.json",
  "validations": {
    "Kontakt.Epost": [
      {
        "message": "kontakt.epost.feil-domene",
        "severity": "error",
        "condition": [
          "and",
          ["greaterThan", ["stringLength", ["dataModel", ["argv", 0]]], 0],
          ["not", ["endsWith", ["dataModel", ["argv", 0]], "@altinn.no"]]
        ]
      }
    ]
  }
}
```

- `condition` is `true` when the value is wrong.
- `["argv", 0]` is the path of the field, with the row index. The backend does not have `["value"]`.
- Make the condition `false` for an empty field, as above. `required` handles empty fields.
- The outer function gives `true` or `false`, such as a comparison, `and`, `or` or `not`.
- Use a field that a visible component binds as the key. Otherwise the user sees the message only after a submit.

## Messages

- Add each message as a text key in every language. The app fills in `{0}` only in its own standard messages, so write
  the name of the field or the limit in yours.
- `errorMessage` in the data model goes in the schema object with the limit. With a `$ref`, that is the definition.
- A hidden component is never required, so do not repeat the `hidden` condition in `required`.
- In C#, set both `Field` and `DataElementId` on the issue. Otherwise the message does not show at the component.
- A C# validator also gets the data of hidden fields.

## When the form checks

`triggers` does nothing in v8 and v9. The app checks a page on "Next" only with
`"validateOnNext": { "page": "current", "show": ["All"] }` on `NavigationButtons`, and a row of a `RepeatingGroup` only
with `"validateOnSaveRow": ["All"]`.

A C# validator runs when the form opens. If an empty form fails it, set `NoIncrementalValidation` to `true`. Otherwise
the user sees the error before they have written anything.

## Docs

- v8: [validation](https://docs.altinn.studio/nb/altinn-studio/v8/reference/logic/validation/),
  [expressions](https://docs.altinn.studio/nb/altinn-studio/v8/reference/logic/validation/expression-validation/),
  [C#](https://docs.altinn.studio/nb/altinn-studio/v8/reference/logic/validation/csharp/)
- v9: [validation](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/data/validation/),
  [expressions](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/data/validation/expression-validation/),
  [C#](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/data/validation/csharp/)
