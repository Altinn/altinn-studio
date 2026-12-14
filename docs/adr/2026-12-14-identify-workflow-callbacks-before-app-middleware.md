# Authenticate workflow-engine callbacks before the app's own middleware

- Status: Proposed
- Deciders: Team
- Date: 14.12.2026

## Result

A2 and A5: The app backend authenticates a workflow-engine callback first in the request pipeline, before the app's
own middleware. `AuthenticationContext` does not keep an identity it worked out before authentication ran.

## Problem context

An app's own middleware cannot tell that a request is a workflow-engine callback. If the middleware asks who the request
is for, the app gets the wrong answer.

In v9 the workflow engine calls the app back to run instantiation and process steps. The app recognizes a callback in
two places, and both run after the app's middleware:

- The authentication scheme picks the callback scheme from the endpoint, which is known after `UseRouting`
  ([`ServiceCollectionExtensions.cs`](../../src/App/backend/src/Altinn.App.Api/Extensions/ServiceCollectionExtensions.cs)).
- `AuthenticationContext` sees a callback when `HttpContext.User` comes from the callback scheme, which is set by
  `UseAuthentication`
  ([`AuthenticationContext.cs`](../../src/App/backend/src/Altinn.App.Core/Features/Auth/AuthenticationContext.cs)).

An app adds its middleware before `UseAltinnAppCommonConfiguration`, which runs routing, authentication and the
endpoints together
([`WebApplicationBuilderExtensions.cs`](../../src/App/backend/src/Altinn.App.Api/Extensions/WebApplicationBuilderExtensions.cs)).
An app has no place for middleware after authentication.

When such middleware looks up the user or party, for example through `IAltinnPartyClient`:

- In LocalTest, `AuthenticationContext` reads the callback token as a user token without a user ID and throws.
  Instantiation fails with 500.
- Elsewhere, `AuthenticationContext` keeps `Authenticated.None` for the rest of the callback. Code that asks later gets
  `None`, not `Authenticated.App`. We found this by reading the code and have not run it.

In v8 the same middleware worked, because instantiation ran in the user's own request.

Two of 147 production apps that app-test ran on v9 failed this way: `nokut/hyu-endring` and
`nokut/hyu-utdanning-fullmakt`. Of the 738 production apps upgraded to v9, 14 add middleware before
`UseAltinnAppCommonConfiguration`, and 4 look up the user or party in it.

## Decision drivers

- D1: Middleware that worked in v8 works in v9 without changes, wherever the app puts it.
- D2: Only a validated callback token decides who a request acts for.
- D3: `AuthenticationContext` never keeps an identity that is wrong for the rest of the request.
- D4: Nice to have: Apps get no new API to learn.

## Alternatives considered

- A1: `AuthenticationContext` recognizes a callback by its URL path and validates the token itself.
- A2: The app backend adds middleware first in the pipeline with an `IStartupFilter`. On the callback path, it
  authenticates with the callback scheme and sets `HttpContext.User`.
- A3: `UseAltinnAppCommonConfiguration` takes the app's middleware and adds it after authentication. The v9 upgrade moves
  the app's middleware there.
- A4: Nothing changes in the app backend. The docs tell app developers to skip callbacks in middleware that needs the
  user.
- A5: `AuthenticationContext` does not keep its result when authentication has not run yet, and works it out again
  later.

## Pros and cons

### A1: `AuthenticationContext` recognizes a callback by its path

- Good, because it fulfills D1.
- Bad, because `AuthenticationContext.Current` is synchronous and token validation is asynchronous, so it must block.
- Bad, because the token is validated in two places, which must stay the same to fulfill D2.

### A2: An `IStartupFilter` authenticates callbacks first

- Good, because it fulfills D1 and D4: the app's middleware sees the callback principal and apps change nothing.
- Good, because it fulfills D2: it uses the same callback scheme as the endpoint.
- Bad, because it reads the instance and command from the URL path before routing. The path template then exists in two
  places.
- Bad, because `UseAuthentication` validates the token a second time.

### A3: `UseAltinnAppCommonConfiguration` takes the app's middleware

- Good, because apps get a supported place for middleware that needs the user, also outside callbacks.
- Bad, because it does not fulfill D1: apps must move their middleware.
- Bad, because it does not fulfill D4: it adds an API.

### A4: Apps skip callbacks

- Good, because the app backend does not change.
- Bad, because it does not fulfill D1: every app with such middleware must change, and new apps can fail the same way.
- Bad, because it does not fulfill D3.

### A5: `AuthenticationContext` does not keep an early identity

- Good, because it fulfills D3 and costs little. It also protects against other code that asks too early.
- Bad, because it does not fulfill D1 alone: middleware still gets the wrong identity. It needs A2.
