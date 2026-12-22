---
name: studio-data-model
description: "Data models under App/models: the JSON schema that the C# class and XSD are generated from, the data type and classRef in applicationmetadata.json, binding paths, naming rules and the constraints Studio supports."
---

`App/models/<data type ID>.schema.json` is the source. Studio generates the C# class and the XSD from it.

- If you have a tool that generates them with Studio, change only the schema, and call the tool after every change.
  Otherwise change the three files together, in the form that the existing files have. In C#, a `date` is a `string`:
  with `DateOnly`, an app on .NET 8 stores an empty date. Put nothing in the C# class that the schema does not describe,
  because the next generation replaces the file. The exception is each class that a list holds. Without this, the app
  cannot save a new row:

  ```csharp
  [XmlAttribute("altinnRowId")]
  [JsonPropertyName("altinnRowId")]
  [System.Text.Json.Serialization.JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
  [Newtonsoft.Json.JsonIgnore]
  public Guid AltinnRowId { get; set; }

  public bool ShouldSerializeAltinnRowId() => AltinnRowId != default;
  ```

- The three files have the data type's ID as their name. `classRef` is `Altinn.App.Models.<Class>.<Class>`. Two models
  cannot have the same class name.
- Bind a new data type to its task. Also make it the default data type of the task's UI folder if the pages bind to it.
  In v8, set `"enablePdfCreation": false` on it.
- v9: the app and its C# code can change the data only in the tasks in `taskIds`.
- Do not change `@xsdRootElement`, or the app can no longer read the data of existing instances.
- When you rename or move a field, search `App/` for the old path.

## The schema

- A property name has letters, digits, `_` and `-`, starts with a letter, and is not a C# keyword.
- Use `enum`, `minLength`, `maxLength`, `pattern`, `format`, `minimum`, `maximum`, `exclusiveMinimum`,
  `exclusiveMaximum`, `multipleOf`, `minItems` and `maxItems`. Studio ignores other keywords on a field, and cannot
  generate from others on an object, such as `if`.
- Leave new fields out of `required` in the schema, and set `required` on the component. The form ignores the schema's
  `required`, but the backend refuses an empty number, boolean or date-time that has it, also when the field is hidden.

## Bindings

- A path has the property names of the schema: `person.fornavn`.
- To bind to another model than the task's default, write `{ "dataType": "<data type ID>", "field": "<path>" }`.

## Docs

[Data modeling (v8)](https://docs.altinn.studio/nb/altinn-studio/v8/reference/data/data-modeling/),
[data modeling (v9)](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/data/data-modeling/),
[bindings (v9)](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/data/data-model-bindings/)
