---
name: studio-prefill
description: "Prefill form data when the app creates it: the prefill.json file of a data type with the ER, DSF and UserProfile sources, query parameter prefill for stateless apps, data sent at instantiation, and when to write custom prefill code."
---

`App/models/<data type ID>.prefill.json`:

```json
{
  "$schema": "https://altinncdn.no/schemas/json/prefill/prefill.schema.v1.json",
  "allowOverwrite": false,
  "ER": { "OrgNumber": "virksomhet.orgnr", "Name": "virksomhet.navn" },
  "UserProfile": { "Email": "innsender.epost", "Party.Name": "innsender.navn" }
}
```

- The source field is on the left, and the path in the data model on the right. The path cannot go into a list.
- `ER` is the organization that owns the instance, and `DSF` the person who owns it. `UserProfile` is the user who is
  logged in, not the organization that they act for.
- Copy the source fields from the docs page, in the same case. The app cannot create the form when a source field is
  misspelled, when it is in an object that is `null`, such as `Party.Organization` for a person, or when the data model
  lacks the target field. A source field without a value is no problem.
- Set `allowOverwrite` in each file. Without it, the file can get the value of another file.
- Prefill runs once, when the app creates the data. The data type needs `"autoCreate": true` or something else that
  creates it. A change to the file does not reach existing instances.
- `QueryParameters` works only in a stateless app. The `InstantiationButton` sends the values on, with `mapping` in v8
  and `queryParameters` in v9. In v9, it sends an empty field as `""`. The app cannot start the form if the target is a
  number, and cannot open it if an expression compares `""` with a number. If the field can be empty, make the target a
  text, and set `""` to `null` in `DataCreation` of an `IInstantiationProcessor`.
- For data from another system, lists and computed values, use `IInstantiationProcessor` in C#.

## Docs

- v8: [source fields](https://docs.altinn.studio/nb/altinn-studio/v8/reference/data/prefill/),
  [query parameters](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/prefill/query-params/),
  [C#](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/prefill/custom/)
- v9: [source fields](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/data/prefill/reference/sources/),
  [query parameters](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/data/prefill/how-to/query-params/),
  [everything else](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/data/prefill/)
