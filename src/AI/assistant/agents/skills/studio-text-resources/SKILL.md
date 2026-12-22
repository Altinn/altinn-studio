---
name: studio-text-resources
description: "Texts in the resource files in App/config/texts/, such as resource.nb.json: text keys and the files that use them, variables from the data model and other sources, translations, adding a language and the language selector."
---

- Every `App/config/texts/resource.<lang>.json` has every key. The app shows a missing key as the key itself, and does
  not use another language.
- Read a component's key from its layout. Never work it out from the component's ID. Name new keys as the app does.
- Before you rename or remove a key, search `App/` for it, also in C#.
- Without `defaultValue`, the app shows the `key` of the variable when the field is empty.
- In a repeating group, `key` is `personer[{0}].navn`.
- For a language other than `nb`, `nn` and `en`, add `language.full_name.<lang>` to every file.

## Docs

[Texts (v8)](https://docs.altinn.studio/nb/altinn-studio/v8/reference/ux/texts/),
[texts (v9)](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/look-and-feel/tekster/)
