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

The app libraries, codelists and fileanalyzers publish to nuget.org through trusted publishing, which only works from
the `libraries` environment. studioctl signs its Windows files with Digdir's code-signing identity, which only works
from the `code-signing` environment. Pull request runs cannot use these environments, so their release workflows run
on push:

- A push that changes the changelog releases its latest version, unless that version has a GitHub release, draft or
  published.
- If a release fails, delete its draft and rerun the failed run. A new run would build the branch as it is now.
- Finish a failed prerelease before you create its release branch. The releaser stops publishing a line's prereleases
  once the branch exists.
- A studioctl release waits for a reviewer of the `code-signing` environment to approve its signing job. To check
  that signing works without releasing, run the workflow by hand on `main` with dry run.
  Only the CLI, installer script, server executable and our own assemblies go to the signing service.
  Bundled third-party libraries keep their original signatures or remain unsigned.

## Pull request builds of the app libraries

The label `publish/app-experimental` on a pull request publishes the app libraries of its head commit to nuget.org as
experimental packages, such as `Altinn.App.Api.Experimental`, so that an app can try the pull request in a real
environment. The commit's `publish/app-experimental` status links to the packages when they are published.

- An app references `Altinn.App.Api.Experimental` and `Altinn.App.Core.Experimental`, and
  `Altinn.App.Clients.Fiks.Experimental` if it uses Fiks, at that version, in place of the packages without the suffix.
- [PackageVersioning.props](../src/App/PackageVersioning.props) names the version after the pull request and the
  commit. Designer gives experimental packages of the v9 libraries runtime version 9, also before the first v9 release.
- Only a person with the maintain or admin role can ask, since agents have write. That keeps out agents and labels
  added by mistake, not a user with write access who sets the status from a workflow of their own.
  [A workflow from `main`](../.github/workflows/app-experimental-request.yaml) records the request as a pending status
  on the commit and removes the label, so adding it again asks again.
- [The pull request's own run](../.github/workflows/app-experimental-packages.yaml) packs the packages, so its branch
  needs that workflow. Its workflow files are the pull request's to change, so
  [the publishing workflow](../.github/workflows/publish-app-experimental.yaml), from `main` in the `libraries`
  environment, publishes only a commit with a pending request, and lets NuGet read the packages' IDs and version first.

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

## The app template

Designer copies `src/App/template/v<major>` into every new app, so new apps start on the Altinn.App version the
template names. When a maintainer publishes an `app/v*` release,
[app-template-update.yaml](../.github/workflows/app-template-update.yaml) opens a draft pull request that moves the
template of that major version to it, assigns them and asks them for review.

- The workflow opens the pull request with its own token, so no checks run until you mark it ready for review.
- If a check fails, the release needs a change in the template. Push the fix to the pull request's branch.
- While the pull request is open, the next release adds a commit to it.
- The template stays on a stable release rather than move to a prerelease.

To catch up by hand, run the workflow with the version.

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
