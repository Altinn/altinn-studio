---
name: studio-text-resources
description: "Texts in the resource files in App/config/texts/, such as resource.nb.json: text keys and the files that use them, variables from the data model and other sources, translations, adding a language and the language selector."
---

```json
{
  "id": "kvittering.intro",
  "value": "Du sender inn for {0}.",
  "variables": [{ "key": "virksomhet.navn", "dataSource": "dataModel.soknad", "defaultValue": "" }]
}
```

- Every `App/config/texts/resource.<lang>.json` has every key. The app shows a missing key as the key itself, and does
  not use another language.
- Read a component's key from its layout. Never work it out from the component's ID. Name new keys as the app does.
- Before you rename or remove a key, search `App/` for it, also in C#.
- `dataSource` is `dataModel.<data type ID>`, not the C# class name. Repeat `variables` in each language.
- Without `defaultValue`, the app shows the `key` of the variable when the field is empty.
- In a repeating group, `key` is `personer[{0}].navn`.

## Add a language

1. Make `resource.<lang>.json` with all keys. `<lang>` is a code of two letters, and the same as `language` in the file.
2. Add the language to `title` in `applicationmetadata.json`, and `appName` to the new file.
3. For a language other than `nb`, `nn` and `en`, add `language.full_name.<lang>` to every file.
4. Set `"showLanguageSelector": true` in `uiSettings` in `App/ui/layout-sets.json` in v8, and at the top level of
   `App/ui/Settings.json` in v9.

## Docs

[Texts (v8)](https://docs.altinn.studio/nb/altinn-studio/v8/reference/ux/texts/),
[texts (v9)](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/look-and-feel/tekster/)
