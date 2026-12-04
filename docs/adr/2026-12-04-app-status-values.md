# Each release of an app carries its status, and an undeploy sets the status to Withdrawn

- Status: Proposed
- Deciders: Team
- Date: 04.12.2026

## Result

- Designer commits the status to `applicationmetadata.json` in the app repository when it builds the app, like the
  other properties it publishes to Resource Registry. Each release carries its status, and a deploy sends that
  status to Storage and Resource Registry (S2).
- Designer also copies the status onto the release in its database when it builds, so that the list of releases can
  show it without reading `applicationmetadata.json` in each release. Deploys still read the status from the release
  itself.
- When it builds an app, Designer accepts `UnderDevelopment` and `Completed` (B1).
- A release without a status gets `Completed` in production and `UnderDevelopment` in the other environments (N1).
- When an undeploy succeeds, Designer sets `Withdrawn` (U1).
- Designer does not set `Deprecated` for now.

## Problem context

Storage and Resource Registry keep a status for each app in each environment. With it, Altinn can tell from the
metadata alone whether an app is active. The values come from `AppStatus` in Storage
([altinn-storage#1133](https://github.com/Altinn/altinn-storage/pull/1133)), which takes them from the EU's
controlled vocabulary for the status of a public service ([ADMS](http://purl.org/adms/status/)):

- `UnderDevelopment`: the service is being planned, designed or implemented.
- `Completed`: the service is fully active and available for use.
- `Deprecated`: the service is marked as obsolete, usually in favor of a newer variation.
- `Withdrawn`: the service has been retired, or the service owner no longer provides it.

An app serves its `applicationmetadata.json` from its own image, through its own metadata endpoint. When it deploys
an app, Designer sends this file to Storage, and publishes a service resource to Resource Registry from properties in
it, such as the description and the access settings
([`AltinnAppServiceResourceService.cs`](../../src/Designer/backend/src/Designer/Services/Implementation/Validation/AltinnAppServiceResourceService.cs)).
An app developer edits those properties in Designer, and they are kept in the app repository.

When an undeploy succeeds, Designer updates the status in Storage and Resource Registry, unless the app was deployed
to the environment again after the undeploy was requested
([#20853](https://github.com/Altinn/altinn-studio/pull/20853)).

Access management, in the Altinn inbox, shows a resource as expired, and leaves it out of the single-rights search,
when its status is `Deprecated`. It uses `Deprecated` for Altinn 2 services that newer services on Altinn 3 or other
platforms have replaced.

This ADR decides where Designer keeps the status, which values it sets, and when.

## Decision drivers

- D1: The status says what happened to the app, in the meaning the vocabulary gives it, so that every system that
  reads it draws the same conclusion.
- D2: After an undeploy, the inbox does not show the app as an active service.
- D3: An app developer can choose the status of a release, but cannot set a status that only Designer should set.
- D4: Apps built before this change, which have no status, get a sensible one when they are deployed.
- D5: The app knows its own status. Its metadata endpoint returns the same status as Storage and Resource Registry.
- D6: Nice to have: The choice does not need data to be changed later.

## Alternatives considered

Where Designer keeps the status:

- S1: In the Designer database. Designer stores the status with the deployment, and sends it to Storage and Resource
  Registry when it deploys the app.
- S2: In `applicationmetadata.json` in the app repository. Designer commits the status when it builds the app, and
  sends it to Storage and Resource Registry when it deploys the release.

What Designer sets when an app is undeployed:

- U1: `Withdrawn`.
- U2: `Deprecated`.
- U3: Designer leaves the status as it was.

Which statuses an app developer can choose when building:

- B1: `UnderDevelopment` and `Completed`.
- B2: All four values.

The status of a release that has none:

- N1: `Completed` in production and `UnderDevelopment` in the other environments.
- N2: No status. Designer leaves the status in Storage and Resource Registry as it was.

## Pros and cons

### S1: In the Designer database

- Good, because the app developer can set or change the status when deploying, without building a new release.
- Bad, because the app does not know its own status. Its metadata endpoint serves `applicationmetadata.json` from
  the image, without the status that Storage and Resource Registry have (D5).
- Bad, because the status is kept apart from the other properties Designer publishes to Resource Registry, which the
  app repository holds.

### S2: In applicationmetadata.json, committed when building

- Good, because the app serves the same status as Storage and Resource Registry (D5).
- Good, because the status is kept like the other properties Designer publishes to Resource Registry.
- Good, because each release carries the status it was built with, so deploying a release, an older one included,
  gives the environment that release's status.
- Bad, because changing only the status takes a new release.
- Bad, because the build adds a commit to the branch, which a developer's working copy in Designer gets on the next
  pull.

### U1: Withdrawn

- Good, because an undeployed app is no longer provided in that environment, which is what `Withdrawn` means (D1).
- Good, because a later deploy sets the status from the release again, so the status follows the app back.
- Bad, because access management treats only `Deprecated` as expired today (D2).
  [altinn-access-management-frontend#2707](https://github.com/Altinn/altinn-access-management-frontend/pull/2707)
  makes it treat `Withdrawn` the same. Until that is merged, an undeployed app shows as active in the inbox.

### U2: Deprecated

- Good, because access management already shows `Deprecated` resources as expired (D2).
- Bad, because `Deprecated` says a newer variation replaces the app. After an undeploy there often is none, and the
  app is not available at all (D1).
- Bad, because every app undeployed in the meantime would keep `Deprecated` if we switched to `Withdrawn` later
  (D6).

### U3: Designer leaves the status as it was

- Good, because it needs no change in Designer.
- Bad, because an undeployed app keeps `Completed`, and the inbox shows it as active (D1, D2).

### B1: UnderDevelopment and Completed

- Good, because these describe an app that is deployed, which is what a release becomes (D1).
- Good, because only an undeploy withdraws an app (D3). Designer rejects other values when building, and ignores a
  hand-written one on deploy.

### B2: All four values

- Bad, because an app developer could mark an app as withdrawn while it runs, and Designer would deploy it with that
  status (D1, D3).

### N1: Completed in production, UnderDevelopment elsewhere

- Good, because most apps in production are in use, and most apps in the test environments are not finished (D4).
- Bad, because the default can be wrong for a given app until its developer builds a release with a status.

### N2: No status

- Good, because Designer does not guess.
- Bad, because an app that was undeployed and then deployed again with an old release would keep `Withdrawn` (D1,
  D4).

## Deprecated in the future

We might let an app developer set `Deprecated` when the app is still available, but will be withdrawn or replaced
later. Before we do:

- Decide where they set it. A build sets the status for the release, so they would have to build a new release only
  to deprecate the app.
- Agree with access management on what it shows. Today it treats `Deprecated` as expired, and leaves the resource
  out of the single-rights search, which would hide an app that is still available.
