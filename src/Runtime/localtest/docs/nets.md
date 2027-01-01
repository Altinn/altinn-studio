# Nets Easy

Localtest fakes Nets Easy (Nexi Checkout), the payment provider of the app libraries' Nets payment processor, so an
app with a payment task can be paid locally without a Nets account. studioctl points the app's `NetsPaymentSettings`
at Localtest unless the shell sets `NetsPaymentSettings__BaseUrl`, as
[Running against Nets' test environment](#running-against-nets-test-environment) describes.

## What the fake covers

- The Payment API calls the processor makes: create, retrieve and terminate a payment. They are at Localtest's root,
  `/v1/payments`, because the processor's client calls create and retrieve with an absolute path that drops the path
  of its base URL. Any non-empty secret key is accepted.
- A hosted payment page at `/nets/hostedpaymentpage`, where the payer pays or cancels. Paying charges the full amount
  and sends the browser to the app's `returnUrl`, and cancelling sends it to the `cancelUrl`, as Nets does. A
  cancelled payment can still be paid, and a payment the app has terminated cannot.
- The webhooks the app registers: Localtest posts the event to the registered URL with the registered value as the
  `Authorization` header, after it has answered the payer. App-lib registers `payment.checkout.completed` on its own
  address, which is Localtest, so the webhook reaches the app the way the browser does.

The app libraries register the webhook when the app has a `PaymentsCallback` app code, and sign it with that code.
studioctl provisions a development code for every local run.

Localtest repeats the checks of a create request that the app depends on, such as an amount that is the sum of the
order items. Like the other emulations, it must never refuse a request Nets accepts. It does not emulate other
payment methods, refunds, subscriptions or the embedded checkout.

## Seeing what an app sent

`/nets/payments` lists the payments since Localtest started, with the request the app sent and each webhook delivery
with the status code the app answered. Webhook secrets are hidden. Localtest keeps payments in memory, so a restart
forgets them, and an instance waiting on a payment from before the restart must start the payment again.

## Running against Nets' test environment

To try an app against Nets' own test environment from a local run, with Nets' test card page instead of the fake's:

- Set `NetsPaymentSettings__BaseUrl=https://test.api.dibspayment.eu/` in the shell that runs `studioctl app run`.
  studioctl then leaves out all of the fake: its settings and the development `PaymentsCallback` code.
- Store the service owner's Nets test key as the .NET user secret `NetsPaymentSettings:SecretApiKey` in the app's
  project. Never commit it.
- Keep the app's own `TermsUrl` in `NetsPaymentSettings`.

Without the callback code the app registers no webhook, as Nets requires an HTTPS address it can reach, and a local
app has neither. The process then moves on when the payer comes back to the app. Test the webhook itself against the
fake, or in TT02 against Nets' test environment. A local run against Nets' production environment is not supported.
