# The app identifies a workflow-engine callback before the app's own middleware runs

- Status: Proposed
- Deciders: Team
- Date: 14.12.2026

## Result

A2 and A5: The app library authenticates a workflow-engine callback at the start of the request pipeline, before any
middleware the app adds. `AuthenticationContext` does not keep an identity that it worked out before authentication ran.

## Problem context

In v9 the workflow engine calls back to the app to run instantiation and process steps, such as
`IInstantiationProcessor.DataCreation`. The callback carries a token that the app minted, which names the actor the work
is for. The `WorkflowEngineCallback` scheme validates the token, and `AuthenticationContext` then maps the request to
`Authenticated.App` with the actor in `OnBehalfOf`.

Two things decide that a request is a callback, and both need the request to have reached the endpoint:

- The default scheme forwards to the callback scheme only when the matched endpoint asks for it
  (`IsCallbackRequest(context.GetEndpoint())` in
  [`ServiceCollectionExtensions.cs`](../../src/App/backend/src/Altinn.App.Api/Extensions/ServiceCollectionExtensions.cs)).
  The endpoint is known only after `UseRouting`.
- `AuthenticationContext.Current` treats the request as a callback only when `HttpContext.User` comes from the callback
  scheme ([`AuthenticationContext.cs`](../../src/App/backend/src/Altinn.App.Core/Features/Auth/AuthenticationContext.cs)).
  That is true only after `UseAuthentication`.

An app adds its own middleware in `Program.cs`, before `UseAltinnAppCommonConfiguration`. That method runs
`UseRouting`, `UseAuthentication` and then `UseEndpoints`
([`WebApplicationBuilderExtensions.cs`](../../src/App/backend/src/Altinn.App.Api/Extensions/WebApplicationBuilderExtensions.cs)),
so an app has no place to add middleware after authentication. Middleware that asks who the request is for therefore
runs before the app knows the request is a callback. For example, `IAltinnPartyClient` gets its token through
`AuthenticationContext`:

- In LocalTest, `AuthenticationContext` reads the callback token as an old LocalTest user token and throws
  `Missing user ID claim for user token`. Instantiation fails with 500.
- Elsewhere, it reads the request as not authenticated and keeps `Authenticated.None` in `HttpContext.Items`. Code
  later in the same callback then gets `None` instead of `Authenticated.App`. This follows from reading the code. It has
  not been run.

In v8 the same middleware worked, because instantiation ran in the user's own request and `AuthenticationContext` read
the user's token wherever in the pipeline it was asked.

In app-test's run of 147 production apps upgraded to v9, two apps failed this way: `nokut/hyu-endring` and
`nokut/hyu-utdanning-fullmakt`. Their own logging middleware looks up the party on every request. Of the 738
production apps upgraded to v9, 14 add middleware before `UseAltinnAppCommonConfiguration`, and 4 of those look up the
user or party in it.

## Decision drivers

- D1: Middleware that worked in v8 keeps working in v9 without changes to the app.
- D2: The app treats a request as a callback only after it has validated the callback token. An unvalidated token never
  decides who a request acts for.
- D3: `AuthenticationContext` never keeps an identity that is wrong for the rest of the request.
- D4: Where the app puts its middleware in `Program.cs` does not change who a request acts for.
- D5: Nice to have: No new public API for apps to learn.

## Alternatives considered

- A1: `AuthenticationContext` recognizes a callback by its path, `/{org}/{app}/instances/{partyId}/{instanceGuid}/workflow-engine-callbacks/{commandKey}`,
  and validates the token itself when it is asked before routing.
- A2: The app library adds a middleware at the start of the pipeline, through an `IStartupFilter` registered by
  `AddAltinnAppServices`. For a request on the callback path, it authenticates with the callback scheme and sets
  `HttpContext.User`, so everything after it, the app's middleware included, sees the callback principal.
- A3: `UseAltinnAppCommonConfiguration` takes the app's middleware and adds it after `UseAuthentication`. The v9 upgrade
  moves the app's `app.Use…()` calls there.
- A4: The app library leaves the pipeline as it is. The docs and the v9 upgrade tell app developers to skip callback
  requests in middleware that needs the user.
- A5: `AuthenticationContext` does not keep its result in `HttpContext.Items` when authentication has not run yet for
  the request, and works it out again when it is next asked.

## Pros and cons

### A1: `AuthenticationContext` recognizes a callback by its path

- Good, because it fulfills D1 and D4: middleware anywhere in the pipeline gets `Authenticated.App`.
- Bad, because `AuthenticationContext.Current` is synchronous, and validating the token is asynchronous. It would have
  to block on the validation.
- Bad, because the token validation would live in two places: the callback scheme and `AuthenticationContext`. D2 then
  depends on keeping them the same.

### A2: An `IStartupFilter` authenticates callbacks at the start of the pipeline

- Good, because it fulfills D1 and D4: the app's middleware already sees the callback principal, whatever its order.
- Good, because it fulfills D2: it validates with the callback scheme the endpoint uses today.
- Good, because it fulfills D5: apps change nothing.
- Bad, because route values are not known before routing. The middleware reads `instanceGuid` and `commandKey` from the
  path, which the callback scheme now takes from the route. The path template then exists in two places.
- Bad, because `UseAuthentication` authenticates the request a second time later. The result is the same, so this costs
  one more token validation per callback.

### A3: `UseAltinnAppCommonConfiguration` takes the app's middleware

- Good, because it gives apps a supported place for middleware that needs the user, also outside callbacks.
- Bad, because it does not fulfill D1: an app works only after it moves its middleware, by hand or through the upgrade.
- Bad, because it does not fulfill D5: it adds a public API.
- Bad, because it does not fulfill D4 for middleware an app keeps before it.

### A4: Apps skip callback requests

- Good, because it changes nothing in the app library.
- Bad, because it does not fulfill D1 or D4: every app with such middleware must change, and nothing stops a new one from
  failing the same way.
- Bad, because it does not fulfill D3: `Authenticated.None` is still kept for the rest of a callback outside LocalTest.

### A5: `AuthenticationContext` does not keep an identity worked out before authentication

- Good, because it fulfills D3 on its own: a callback gets `Authenticated.App` once authentication has run, whatever
  middleware asked before.
- Bad, because on its own it does not fulfill D1: middleware before authentication still gets the wrong identity, or an
  exception in LocalTest.
- Good, because it costs little and also protects against other code that asks too early, so it fits with A2.
