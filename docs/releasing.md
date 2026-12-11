# Releasing

How to release a component that publishes versioned releases, such as studioctl or the app libraries. A release is a
pull request that promotes the `[Unreleased]` section of the component's `CHANGELOG.md` to a version. The
[releaser](../src/tools/releaser/README.md) creates that pull request. When it merges, the component's
`release-<component>.yaml` workflow runs the releaser, which builds the artifacts, tags the commit and creates a draft
GitHub release for a maintainer to publish.

Run the commands below from `src/tools/releaser`.

## Branches

- `main` carries prereleases, `vX.Y.Z-preview.N`.
- `release/<component>/vX.Y` carries stable and patch releases, `vX.Y.Z`.

Tags are named `<component>/vX.Y.Z`.

The studioctl release workflow runs for a merged pull request with the `release/studioctl` label. A pull request from
a fork cannot publish a release, so after it merges, run the release workflow by hand on the branch it merged into.

The app libraries, codelists and fileanalyzers publish to nuget.org through trusted publishing, which only works from
the `libraries` environment. Pull request runs cannot use that environment, so their release workflows run on push:

- A push that changes the changelog releases its latest version, unless that version has a GitHub release, draft or
  published.
- If a release fails, delete its draft and rerun the failed run. A new run would build the branch as it is now.
- Finish a failed prerelease before you create its release branch. The releaser stops publishing a line's prereleases
  once the branch exists.

## Pull request builds of the app libraries

The label `publish/app-experimental` on a pull request publishes the app libraries of its head commit to nuget.org as
experimental packages, such as `Altinn.App.Api.Experimental`, so that an app can try the pull request in a real
environment before a release. Three workflows do it:

- [app-experimental-request.yaml](../.github/workflows/app-experimental-request.yaml) runs from `main`, checks that
  whoever added the label has write access, records the request as a pending `publish/app-experimental` status on the
  commit, and removes the label. Adding the label again asks again.
- [app-experimental-packages.yaml](../.github/workflows/app-experimental-packages.yaml) packs them in the pull
  request's own run, without secrets.
- [publish-app-experimental.yaml](../.github/workflows/publish-app-experimental.yaml) runs from `main` once that run
  ends. It publishes only a commit with a pending request, settles the status and comments the outcome on the pull
  request.

- An app tries them by referencing `Altinn.App.Api.Experimental` and `Altinn.App.Core.Experimental`, and
  `Altinn.App.Clients.Fiks.Experimental` if it uses Fiks, at that version, in place of the packages without the suffix.
- The version names the pull request and the commit, and sorts between the last app release before the commit and
  the next release. Designer gives experimental packages of the v9 libraries runtime version 9 from any prerelease,
  also one before the first v9 release that the contract names.
  [app-pull-request-version.mjs](../.github/scripts/app-pull-request-version.mjs) names it.
- The pull request needs the packing workflow on its branch, since its own run packs.
- The pull request's workflow files decide when its run starts and what it uploads, so the publishing workflow trusts
  only the request on the commit, which a fork cannot make. It runs none of the pull request's code, names the version
  itself, and lets NuGet read the packages' IDs and versions before it pushes them. It runs from `main`, which the
  `libraries` environment accepts, and nuget.org's trusted publishing policy for it allows only
  `Altinn.App.*.Experimental`.

## Prereleases

1. Merge pull requests with entries under `[Unreleased]` in the component's `CHANGELOG.md`.
2. Run `go run . prepare -component <component> -kind prerelease`. `prepare` takes the next prerelease version from
   the changelog on `main`, and labels the pull request. To start the next release line while the current one is
   being stabilized, add `-line vX.Y`.
3. Approve and merge the pull request.

## Stable releases

### Stabilization

1. Run `go run . prepare -component <component> -kind stabilization`. `prepare` takes the version from the current
   prerelease line on `main`, combines the changelog sections of the line's prereleases, and opens the pull request
   against `release/<component>/vX.Y`. It creates that branch from `main` when it is missing, which requires write
   access. A contributor without it asks a maintainer to create the branch, then runs the command again.
2. Merge the pull request.

### Patches

1. Backport fixes from `main`. `go run . backport -component <component> -commit <sha> -line vX.Y` opens a pull
   request against `release/<component>/vX.Y`. Merge it.
2. Run `go run . prepare -component <component> -kind patch -line vX.Y`.
3. Merge the pull request.

### First release of a component

`prepare` infers the next version from the released sections of the changelog, so it cannot infer the first one. Pass
it for the first release only, such as `-version 9.0.0-preview.1`.

## Running it locally

- `workflow` creates tags and releases only in CI, where `CI=true`. Run it locally with `-dry-run`.
- Dry runs need only Git. Creating pull requests needs an authenticated `gh`.
- The releaser reads release state and base branches from a local remote that points to `Altinn/altinn-studio`, and
  pushes new release branches there. It pushes the branches for release and backport pull requests to your push
  remote, as Git configures it. Remote names do not matter. Set `remote.pushDefault` when several remotes make the
  push remote ambiguous.

## The weekly Altinn Studio release

Altinn Studio itself has no changelog. Every Friday, [release.yaml](../.github/workflows/release.yaml) creates a
GitHub release named `vYYYY.N`, with notes that GitHub generates from the merged pull requests. Run it by hand to create
a draft.
