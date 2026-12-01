# Preview

The preview service shows an app the way the app developer is building it in Designer. It serves content from the
app's repository, including the app's own scripts. That content must not run on Studio's domain, where it could act
as the user in Designer and Gitea, so the service runs on a domain of its own.

## How it works

- Designer starts a session on the service's internal port, for the developer who is logged in to Studio. The
  service answers with a URL on the public port: `/{sessionId}/{org}/{app}/`. Designer's page shows that URL in a
  frame.
- On the internal port, Designer can also create an instance at a task in the developer's session, and read and
  replace the form data of an instance there. The developer edits the form data in Studio, as for fields the app's
  code fills in.
- The session ID in the URL is the only thing that identifies the session. Preview sets no cookies, because the
  preview domain's cookies would be third-party cookies in Studio's page, and Safari blocks those.
- A session reads one developer's working copy of one app. The service reads the working copies from the share that
  Designer writes them to, so preview shows changes the developer has not pushed.
- A session ends soon after its last request, and a while after it started however often it is used, as
  [SessionLifetime](src/Altinn.Studio.Preview/Sessions/SessionLifetime.cs) sets. The session ID is in URLs and
  logs, so it must not stay valid long.

## v9 apps

Preview serves a v9 app as the app backend serves it, with a mock of the backend's API over the working copy.

- Each of the app frontend's routes gets the page that starts the frontend. The frontend comes from Studio's app
  frontend distributions (`/designer/app-dist/`), in the version of the app library the app references, as a real app
  gets it from that package.
- The frontend builds every URL from `/{window.org}/{window.app}`. The page sets `window.org` to `{sessionId}/{org}`,
  so every request from the frontend carries the session ID, and published versions of the frontend work unchanged.
- The user is a mock person who may do everything. The instances the app creates, and their form data, are the
  session's state, which Redis keeps in the same key as the session, so they end together.
- The person acts for one of their parties, as Studio chooses when it starts the session. The page selects that party,
  and the instances the frontend and the editors create belong to it.
- The person may act for themself, an organization, its subunit and a bankruptcy estate, as a real user may act for
  themself and the parties they represent, so every app lets one of them start it. The party types the app allows hold
  as in an app: the frontend gets them, and preview refuses to create an instance for a party the app doesn't allow.
  For such a party, Studio shows the app's start page instead of an instance, so the frontend shows what it shows that
  party in a running app.
- A new form data element gets the prefill in `models/{dataType}.prefill.json` from the person's profile and from the
  register data about the party, as in an app: the national register's for the person, the organization register's
  for the organization.
- Preview follows the process without evaluating its gateways, and moves past service tasks, as the process engine
  runs them without the user.
- The mock follows the latest v9 prerelease. Its tests run an app from the [v9 template](../../App/template/v9)
  through the frontend's requests, and compare the answers with the app API's description, which the app backend's
  tests keep up to date. The [workflow](../../../.github/workflows/core-preview-build-test.yaml) runs them when either
  changes, so a change to what a v9 app has or gets fails there until preview follows it.

## v8 apps

Preview serves a v8 app's own page, `App/views/Home/Index.cshtml`, which loads the app frontend the page names. The
mock user, the instances and the process are the same as for a v9 app.

- Preview never runs the page as Razor, since that would run code from the repository in the service. It writes the
  org and the app where the page has `@ViewBag.Org` and `@ViewBag.App`, and leaves any other Razor as text.
- The page's own script takes `window.org` and `window.app` from the first two segments of the path, which in preview
  are the session ID and the org. Preview adds a [script](src/Altinn.Studio.Preview/AppApi/V8IndexPage.cs) that runs
  first and sets both so that the page can't change them. The frontend's requests then carry the session ID, as a v9
  app's do.
- The frontend keeps its routes in the URL's fragment, so only the app's root serves the page.
- The frontend reads the app's files one request at a time, where the v9 frontend gets them with the page and the
  form. It decides which of the backend's features to use from the app library version in the application metadata,
  so preview names the version the app references.
- A code list that the app makes in code is empty, since preview doesn't run the app.

## Security rules

- Only Designer reaches the internal port, because it starts a session for whichever developer the caller names.
  The [NetworkPolicy](infra/kustomize/base/networkpolicy.yaml) allows only Designer's pods, and the endpoints answer
  on their own port only.
- A session reads its own working copy and nothing else. [AppFolder](src/Altinn.Studio.Preview/Files/AppFolder.cs)
  is the only code that opens files, and the build fails on the .NET APIs that open files by path anywhere else
  ([BannedSymbols.txt](src/Altinn.Studio.Preview/BannedSymbols.txt)). It holds the working copy's directory open
  and opens each path from it with Linux's `openat2`, so the kernel refuses a path that leaves the working copy or
  passes through a symbolic link, even one that appears while preview reads. `AppFolder` also refuses `.git`.
- These rules are in preview's own code. The process can read every working copy on the share, so code running in
  it could too.
- Preview can't change a working copy, because the share is mounted read-only.
- The service keeps its sessions in a Redis of its own, so it has no access to Designer's. Whoever can write a session
  there can read any working copy, so only preview's pods reach it and it requires a password.
  [SessionId](src/Altinn.Studio.Preview/Sessions/SessionId.cs) says why Redis keeps a hash of each ID.
- The service's spans record `/{sessionId}` in place of a session ID.
- Preview responses let only the Studio origin show them in a frame.
- The NetworkPolicy also limits what the service reaches to its Redis, the telemetry collector and DNS, in case
  content from a repository ever gets code running in it.

## Development

The service runs in Designer's [local stack](../../Designer/development/README.md), on <http://preview.localhost>.

The service opens files with Linux system calls, so it and its tests run on Linux only, such as in a container or
WSL. From this directory:

```bash
dotnet csharpier check .
dotnet build
dotnet test
```

The session lifetime tests run against a real Redis when `PREVIEW_TEST_REDIS` names one, and are skipped otherwise:

```bash
docker run -d --rm --name preview-test-redis -p 6390:6379 docker.io/library/redis:alpine
PREVIEW_TEST_REDIS=localhost:6390 dotnet test
```

## Deployment

The service and its Redis run in the Studio clusters, from the manifests in [infra/kustomize](infra/kustomize).
The [deploy workflow](../../../.github/workflows/deploy-studio-preview.yaml) builds the image and pushes the
manifests as an OCI artifact with a tag for each environment. The
[syncroot entry](../../../infra/studio/syncroot/base/altinn-preview.yaml) deploys the environment's overlay, which
sets preview's host and the Studio origin in the `altinn-preview-environment` ConfigMap.

Preview's host is on a domain of its own, so it has a certificate of its own, which the platform keeps in the same Key
Vault as Studio's:

- The [ExternalSecret](../../../infra/studio/ssl-cert/base/preview-ssl-cert-external-secret.yaml) copies it into
  the cluster as `preview-ssl-key-secret`. The load balancer reloads it when it changes, as it does Studio's.
- [altinn-studio-infra](https://dev.azure.com/brreg/altinn-studio-ops/_git/altinn-studio-infra) passes the names of
  its Key Vault secrets to the syncroot, as `PREVIEW_TLS_CERT_SECRET_NAME_CRT` and `PREVIEW_TLS_CERT_SECRET_NAME_KEY`.
  It must pass them in every environment before the syncroot uses them, since Flux applies nothing from the syncroot
  while a variable is missing.
- The load balancer serves preview's host only in the environments its chart names in `previewHosts`, since only
  those mount the certificate. A host's DNS record points at its environment's load balancer.

External Secrets generates the Redis password in the cluster, since nothing outside it needs the password. Redis and
preview read it only when they start, so the [ExternalSecret](infra/kustomize/base/externalsecret.yaml) creates the
Secret once and never changes it. To change the password, delete the `altinn-preview-redis` Secret, then restart Redis
and preview.

The load balancer forwards preview's host to the service through its
[route](../../load-balancer/preview/preview.conf.template), in the clusters and the local stack alike.
