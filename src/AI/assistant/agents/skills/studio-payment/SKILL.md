---
name: studio-payment
description: "Set up payment in an Altinn app end to end: the payment task's paymentConfig and data types, pay, confirm and reject in the process and policy, IOrderDetailsCalculator, Nets Easy settings and secret key, and the Payment components."
---

Follow the payment guide for the app's version. These parts are easy to get wrong:

- Each payment task needs two data types of its own. A task that shares the payment data type finds the old payment and
  refuses to start a new one.
- The payment data type has `"allowedContentTypes": ["application/json"]` and `"allowedContributors": ["app:owned"]`.
  The receipt data type allows `application/pdf` and has no `appLogic`.
- The task lists `pay`, `confirm` and `reject`. A gateway after it sends `reject` back to the data task.
- In the payment task, the one who pays needs `read`, `write`, `pay`, `confirm` and `reject`, and the service owner
  needs `confirm`. The rule that Studio adds has no `write` and no subject, so it permits everyone. Ask who may pay.
- The payment task has a UI folder with a page with the `Payment` component.
- Register an `IOrderDetailsCalculator`. The app calls it several times, so it only computes the order from the data.
  `PaymentProcessorId` is `Nets Easy`.
- Without a `NetsPaymentSettings` section in `appsettings.json`, the payment fails with "Payment processor with ID 'Nets
  Easy' not found". The real `SecretApiKey` goes in Azure Key Vault, as the studio-app-settings skill says.

## Docs

- v8: [guide](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/payment/),
  [order](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/payment/backend-manual/calculate-payment/),
  [pages](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/payment/backend-manual/configure-layouts/),
  [Nets Easy](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/payment/backend-manual/configure-secrets/)
- v9: [guide](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/process/payment/),
  [order](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/process/payment/backend-manual/calculate-payment/),
  [pages](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/process/payment/backend-manual/configure-layouts/),
  [Nets Easy](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/process/payment/backend-manual/configure-secrets/)
