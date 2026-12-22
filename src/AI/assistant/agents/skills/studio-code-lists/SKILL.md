---
name: studio-code-lists
description: "Options and code lists for Dropdown, RadioButtons, Checkboxes and other selection components: optionsId, files in App/options, Altinn.Codelists, organization library code lists, options from a repeating group, and custom providers."
---

| The options are | Source |
| --- | --- |
| Few, and used by one component | `options` on the component |
| Fixed, and used by several components | `App/options/<optionsId>.json` |
| A public list, such as counties or countries | The package `Altinn.Codelists` |
| In the organization's library in Studio | `"optionsId": "lib**<org>**<code list ID>**<version>"` |
| The rows of a repeating group | `source` on the component |
| Computed, or from another system | A provider in C#. The studio-app-lib skill has the interfaces. |

- A file is an array of `{ "value": "ja", "label": "<text key>" }`. Add each label in every language. The file name is
  the `optionsId`, in the same case.
- Give each list an ID of its own. When a file and a provider have the same ID, the app does not always use the same
  one.
- Options with personal data need `"secure": true` on the component and an `IInstanceAppOptionsProvider`. Everyone can
  read other options without logging in.
- `lib**` needs no file and no code. The version is a number or `_latest`. It works in v8 from `Altinn.App.Api` 8.10.0,
  and in v9 although the v9 page does not say so.
- `Altinn.Codelists`: use version 8.0.3 in v8, and 9.0.0-preview.2 or later in v9. Version 9 does not work in v8.
  Register it with `services.AddAltinnCodelists();`, and copy the IDs from the page of shared code lists.
- `List` is not a selection component. It uses `dataListId`.

## Docs

- v8: [code lists](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/options/),
  [shared code lists](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/options/sources/shared/),
  [repeating groups](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/options/sources/from-data-model/),
  [providers](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/options/sources/dynamic/)
- v9: [code lists](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/look-and-feel/options/),
  [shared code lists](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/look-and-feel/options/sources/shared/),
  [repeating groups](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/look-and-feel/options/sources/from-data-model/),
  [providers](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/look-and-feel/options/sources/dynamic/)
