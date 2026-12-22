---
name: studio-integrations
description: "How an Altinn app talks to other systems: Maskinporten, external APIs over HttpClient, Correspondence, email and SMS notifications, Altinn Events, eFormidling, Fiks Arkiv, and system users and API scopes for callers."
---

Read the docs page for the integration first. These parts are easy to get wrong:

## Maskinporten

- `IMaskinportenClient` is built in. Add it to a client in `Program.cs` with
  `services.AddHttpClient<MyClient>().UseMaskinportenAuthorization("<scope>")`, or `UseMaskinportenAltinnAuthorization`
  for an Altinn API. In v8 before 8.7, the first is `UseMaskinportenAuthorisation`.
- The user adds each scope to the app in Studio. Tell them which ones.
- v9: a `MaskinportenSettings` section has no effect, and `ConfigureMaskinportenClient` does not build. The app has only
  the client that Studio makes.
- v8: when Studio makes the client, do not write `MaskinportenSettings` yourself.

## Messages and notifications

- Correspondence: use `ICorrespondenceClient` with `CorrespondenceAuthenticationMethod.Default()`, and the scope
  `altinn:correspondence.write`. v8 needs 8.12.2, the scopes `altinn:serviceowner/instances.read` and
  `altinn:serviceowner/instances.write` too, and `write` for your organization in the policy of the resource. Do not use
  `CorrespondenceAuthorisation`, which is on the v8 page.
- Email and SMS: use `INotificationOrderClient`, in v8 from 8.11.0, and not `IEmailNotificationClient` or
  `ISmsNotificationClient`. In v8, set `RequestedSendTime` to `DateTime.UtcNow.AddMinutes(1)`.
- Send last in the code, after all that can fail, with an idempotency key that is the same when the code runs again. In
  a v9 hook, use `context.StepId`. `ICorrespondenceClient` in v8 has no such key, so a second run sends a second
  message.

## Events

A v9 app can publish events but not receive them. Do the work in a service task.

## eFormidling and Fiks Arkiv

- Use a service task. v8 also has an older setup, with `eFormidling` in `applicationmetadata.json`. Do not use both.
- v8: put a feedback task after the service task, which waits for the answer. v9: the service task waits itself.
- v8: eFormidling needs the scopes `altinn:serviceowner/instances.read` and `altinn:serviceowner/instances.write`.
- The platform sets `AppSettings:EFormidlingSender`. In TT02 and production, the sending fails with another number.
- Fiks Arkiv in v8 needs two gateways with a flow for `reject`. The one after the service task is for a sending that
  fails, and the user needs `reject` in the service task. The one after the feedback task is for a refusal from the
  archive, and the service owner needs `reject` in the feedback task. Without `ErrorHandling` and `SuccessHandling` in
  `FiksArkivSettings`, the instance stays in the feedback task.
- Fiks Arkiv in v9 needs one gateway with a flow for `reject`, right after the service task, or the app does not start.

## Systems that call the app

A system user needs an access package in the policy, and no change in the app's code. v8 needs 8.6.0. Adding `apiScopes`
to `applicationmetadata.json` locks out each system whose token lacks the scope.

## Docs

- v8: [Maskinporten](https://docs.altinn.studio/nb/altinn-studio/v8/guides/integration/maskinporten/),
  [Correspondence](https://docs.altinn.studio/nb/altinn-studio/v8/guides/integration/correspondence/maskinporten/),
  [email](https://docs.altinn.studio/nb/altinn-studio/v8/reference/logic/notifications/email/),
  [external APIs](https://docs.altinn.studio/nb/altinn-studio/v8/reference/data/external-api/),
  [eFormidling](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/eformidling/service-task/),
  [Fiks Arkiv](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/fiks-arkiv/)
- v9: [Maskinporten](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/maskinporten/),
  [Correspondence](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/correspondence/maskinporten/),
  [email](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/notifications/email/),
  [external APIs](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/external-api/),
  [events](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/integration/events/),
  [eFormidling](https://docs.altinn.studio/nb/altinn-studio/v9/receive-data/eformidling/),
  [Fiks Arkiv](https://docs.altinn.studio/nb/altinn-studio/v9/receive-data/fiks-arkiv/)
