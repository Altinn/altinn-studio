---
name: studio-policy
description: "Authorization policy of an Altinn app (App/config/authorization/policy.xml): who gets which rights, access packages, roles, service owner rights, actions each process task needs. Use before reading or changing the policy."
---

## Write a rule

Copy a rule that is already in `App/config/authorization/policy.xml`, and change its values. Keep its match functions,
categories and the placeholders `[ORG]`, `[APP]` and `[org]`. Do not copy match functions from the docs. With an unknown
function, every request is denied.

- **Subject**, one `AllOf` for each: `urn:altinn:accesspackage` with a package code, `urn:altinn:rolecode` with a role
  code, or `urn:altinn:org` with `[org]` for the service owner.
- **Resource**: add `urn:altinn:task` with a task ID to the `AllOf` with `[ORG]` and `[APP]`, and the rule applies only
  in that task. `urn:altinn:end-event` with the ID of the end event makes it apply after the process ends. Without
  either, the rule always applies.
- **Rule**: a new `RuleId`, before `<xacml:ObligationExpressions>`. Write only `Permit` rules, without conditions and
  XML comments. Studio's policy editor drops conditions and comments, and saves a `Deny` rule as `Permit`. The reason
  for a rule goes in its `<xacml:Description>`.

## Choose the subject

- Use an access package for a service for organizations, chosen from what the service is about. Use a role, such as
  `dagl`, only when the service is for that role, and `priv` for a person who acts for themselves.
- Look up each code. Never write one from memory. Without a tool for this, read the
  [packages](https://platform.altinn.no/accessmanagement/api/v1/meta/info/accesspackages/export) or the
  [roles](https://platform.altinn.no/accessmanagement/api/v1/meta/info/roles/). The code is the last part of the `urn`.
  For a role with a `legacyUrn`, it is the last part of that instead: `dagl`, not `daglig-leder`.
  `isResourcePolicyAvailable` must be `true`.
- Altinn 2 roles, such as `utinn`, `regna` and `a0239`, stop giving access at the end of 2026. Suggest access packages
  that fit what the service is about, and let the user confirm them.
- A system user matches access packages, never roles.
- Give only the rights that the user asked for. If the process needs more, say so and ask.

## Rights that the process needs

To move on from a task, the user needs one of these actions in that task:

| Task type | Action |
| --- | --- |
| `data`, `feedback`, `pdf`, `subformPdf`, `eFormidling`, `fiksArkiv` | `write` |
| `confirmation` | `confirm` |
| `signing` | `sign` or `write` |
| `payment` | `confirm`, and `pay` or `write`. `reject` to go back. |
| The app's own type | An action with the name of the type, also for an `IServiceTask` in v8. For an `IServiceTask` in v9: `write` |

- v9: a button with an action of its own, such as `approve`, needs that action and one from the table. `reject` alone is
  enough.
- v8: rules that name tasks must also give the user `read` and `write` in the service tasks that follow, such as the PDF
  task. In v9, the user needs `write` there only to start a failed task again.
- `instantiate` must be in a rule without a task.
- To read an instance after the process ends, the user needs `read` in a rule without a task or with the end event.
- Keep the service owner's rule. v9 needs `read` and `write` for the service owner in a rule without a task, `complete`
  when the app confirms the instance, and `delete` with `autoDeleteOnProcessEnd`. In v8, the user who ends the process
  needs that `delete`.
- Studio adds a rule without a subject for each payment task. It permits everyone. Ask who may pay, add them and
  `[org]`, and keep the `RuleId`. Without `confirm` for `[org]`, a payment is not submitted when the user closes the
  browser after paying.

## Docs

[Example rules (v8)](https://docs.altinn.studio/nb/altinn-studio/v8/reference/configuration/authorization/rules/),
[example rules (v9)](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/authorization/rules/),
[access packages](https://docs.altinn.studio/nb/authorization/what-do-you-get/accesspackages/)
