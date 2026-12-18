# studioctl

`studioctl` is the CLI for local development of Altinn Studio apps. It clones an app from Studio, starts the local
environment the app runs against, and runs the app. It installs with `studioctl-server`, a .NET process that commands
start when they need it, and the resources for [localtest](../Runtime/localtest/README.md).

App developers install and use it as
[docs.altinn.studio](https://docs.altinn.studio/en/altinn-studio/v8/guides/development/local-dev/) describes.
`studioctl --help` lists the commands. The App backend and App frontend test workflows run their test apps through the
[setup-studioctl action](../../.github/actions/setup-studioctl/action.yaml).

## Which images the environment runs

`studioctl env up` runs the newest localtest build from `main`, and the pdf3 and workflow engine builds that tt02 runs.
It checks for newer builds each time it starts the environment, and starts with the images already on the machine
when it cannot reach the registry. [images.go](internal/config/images.go) pins the other images and names the
variable that overrides each one, such as `STUDIOCTL_IMAGE_WORKFLOW_ENGINE`.

`studioctl env status` shows the build each container runs. Quote it in a bug report, since the tags that follow tt02
move with each deployment.

## Another port than 8000

`studioctl env up --port <port>` serves the environment on another host port, 1024 or above, when 8000 is taken.
studioctl records the port, so `run`, `app env` and `env status` use it, until `env down` or `env reset` forgets it.

studioctl supplies the configuration of the containers it starts, so a change to that configuration must keep working
with the previous studioctl release. [Runtime's README](../Runtime/README.md#images-the-local-environment-runs) has
the rule.

## Development

`make user-install` installs studioctl, `studioctl-server` and the localtest resources from source, the same way the
install scripts do. `make dev-install` installs them into `build/dev-home` instead, and `make dev-run CMD="env up"`
runs that installation.

- `make dev-install` publishes `studioctl-server` in Release configuration, which can raise warnings that `make test`
  does not. Before you push .NET changes, run `make test` and `make dev-install`.
- `studioctl-server` builds with the Sonar and CA analyzers as errors, so a mutation such as `if (false)` or
  `x || true` fails to compile instead of failing a test. Mutate to a live expression: compare against a value that
  never occurs, or add an impossible condition.
- A Debug build formats the C# with CSharpier, and a Release build, such as `make dev-install`, fails on
  unformatted files instead. Stage and commit after a Debug build, so the commit holds the formatted text.
- On macOS, `make dev-run` in a deeply nested checkout, such as a worktree, fails with `connect: invalid argument`,
  because the socket path for `studioctl-server` is too long. Set `STUDIOCTL_SOCKET_DIR` to a short directory.
- The top level of `internal/cmd` parses commands, orchestrates and renders output. The work lives in its subpackages
  and the rest of `internal`.
- Output states facts in a line: what is configured or wrong, and the command that changes it. It gives no advice
  prose, and no paths to files that studioctl manages.
- The [studioctl skill](../../agents/_skills/studioctl/SKILL.md) ships with studioctl, for the app
  developers who use it. Update it in the pull request that changes studioctl's flags, output or behavior.
  studioctl also ships the `studio-*` skills that `shippedSkillDirs` in [cmd/dev/main.go](cmd/dev/main.go) lists.
  They are the Studio Assistant's skills too, and describe the app, not studioctl.
- The .NET libraries in [common](common/README.md) belong to `studioctl.slnx`, so `make test` tests them.
- [Releasing](../../docs/releasing.md) says how to create the release pull request. Merging it runs
  [release-studioctl.yaml](../../.github/workflows/release-studioctl.yaml).

## The setup a run gets

`studioctl run` and `app env` give an app the setup a deploy of it gets: the variables of a v8 app, or a runtime
version's runtime directory and startup values. studioctl-server decides it from the working copy with the model
Designer accepts releases with (`src/common/dotnet/Altinn.Studio.Common`), so a developer meets a release Studio would
refuse before releasing it. Only a runtime version that is not clear stops the run, since the app then has no setup.
`--runtime-version N` names the runtime version of the app's libraries, for an app whose files don't show it, such as
one that references the libraries' projects or a floating version from a local feed. studioctl-server decides with it
too, and refuses a version the files contradict. The v9 libraries name their own runtime version when `dotnet run` or
an IDE starts the app and they ask `app env` for its setup.

## Run against local builds

`STUDIOCTL_INTERNAL_DEV=true studioctl env up`, run inside the altinn-studio checkout, builds the localtest, pdf3 and
workflow engine images from the checkout instead of pulling releases. CI sets the same variable, so a local run tests
the app against the services the way CI does. `env up --dev-workflow-engine` routes the workflow engine to a process
on the host.

`studioctl run --dev-frontend` points the app at the App frontend's `yarn start` dev server on port 8080. Run
`studioctl env hosts add` first, since the app loads the frontend from `app-frontend.local.altinn.cloud`.
`app env --dev-frontend` prints the same environment for an IDE.

## App upgrades

See [How studioctl upgrades an app](UPGRADES.md) for what the command does to an app and what its answer means.
