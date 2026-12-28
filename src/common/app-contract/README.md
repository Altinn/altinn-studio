# App contract

The contract between an app and the runtime it runs in: what the runtime gives each deploy, and what an app can ask
for in `deployment/app.yaml`.

[app-contract.json](app-contract.json) has what is read before a release's runtime version is known. Each file in
[runtime-versions](runtime-versions) has what the runtime gives a deploy of that version: what every app gets, and in
its own section what is there for the forms app library, which apps of other kinds can leave alone. A released
version's file only gains entries, since a change that breaks apps makes a new version.

The domain model reads the files, but loads none: a host passes them in.

- A .NET host embeds the files by importing [app-contract.props](app-contract.props), and passes them to the
  [model in Altinn.Studio.Common](../dotnet/Altinn.Studio.Common/src/Domain/App). The model refuses what it doesn't
  know, so its tests check the files. It reads `deployment/app.yaml` too.
- A Go host passes the files from the module in this folder to the [model in the common module](../go/domain/app).

Designer accepts a release when it creates it, and writes the record of `deployment/app.yaml` on the release's image as
JSON. The deploy reads the record from there, so neither it nor the runtime reads the file. Image labels use
reverse domain order, as `studio.altinn.maskinporten.scopes` does, where Kubernetes keys use `altinn.studio/`.

The deploy renders with the renderer the last release ring has, which refuses what it doesn't know. A change that makes
Designer write something new reaches the last ring's renderer before Designer writes it.

[testdata/app-yaml](testdata/app-yaml) is the specification of `deployment/app.yaml`. A valid file has beside it the
record that Designer writes, and the settings each environment gets when the file sets environments. An invalid file
lists its problems in `# expect:` lines. The .NET tests read every file, and the Go tests read every record, so the two
models can't drift apart.

[testdata/app-secrets](testdata/app-secrets) is the specification of the app secrets file, which the runtime operator
writes from the service owner's vault. Each case has the vault's secrets, the app's `secrets` setting, the file, the
configuration a .NET app reads from it, and the listed names the vault does not have. The operator's tests write the
file, and a .NET test reads it with the JSON configuration provider. The configuration is what the Key Vault
configuration provider gives for the secrets the case selects, so the keys convert as the provider converts them. It
is not what a v8 app reads: a v8 app loads every enabled secret in the vault under its whole name, so its own
`<app>--Key` is `<app>:Key` there, and `Key` here.

The provisioned secrets list the files the forms app library hosts, which it reads by name and never as configuration.
The runtime writes the settings of each service it provisions for an app beside them, such as `postgresql.json` for a
database, and the library reads every other JSON file there as configuration (`provisionedServices`). A new service
needs no change to the contract, the chart or the library.

The runtime mounts the provisioned secrets as the platform writes them, so a file can appear after the app has started.
An app that needs a file reports not ready on its readiness path (`health.readiness`) until the file is there, and the
runtime sends it no traffic until then. Its startup and liveness paths don't wait for files: the runtime would give up
on the app or restart it, and a restart brings no file. The forms app library waits for the files it hosts, in a
deployed app.
