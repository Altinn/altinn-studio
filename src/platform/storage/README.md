# Storage

Storage stores the instances of apps, with their data elements and instance events, and each app's metadata and texts.
Apps and other Altinn services read and write them through its API.

Storage runs in the [platform cluster](../../../docs/infrastructure/environments.md#platform-cluster).
[altinn-storage](../../../docs/repositories.md#platform) still builds and deploys it.

## DIS Core

Storage is moving to [DIS Core](../../../docs/infrastructure/environments.md#dis-core), and
[`infra/core`](infra/core) holds its manifests there.
[`deploy-dis-core-storage.yaml`](../../../.github/workflows/deploy-dis-core-storage.yaml) builds the image from this
folder, publishes the manifests as `studio-storage/syncroot` and deploys them to at22 only, where the move is tested
first. A change to Storage on `main` reaches at22 in DIS Core that way, and no other environment.

Nothing calls Storage in DIS Core yet. [DIS Core's proxies](https://github.com/Altinn/altinn-platform-dis-proxies)
send all calls to Storage in the platform cluster until their route for `altinn-storage` gives this one a weight.
The callers they let through also have to be in the [Linkerd policy](infra/core/base/linkerd-policies.yaml) here.

The pod starts when Storage's [Key Vault](infra/core/base/vault.yaml) in DIS Core has the two
[secrets](infra/core/base/secrets.yaml) it uses. The members of the Entra group in the environment's overlay write
them:

- `storage-settings` is a JSON object with a property for each environment variable, such as
  `"PostgreSqlSettings__ConnectionString"`. It holds the settings that are secret or that tie Storage to an
  environment's data, such as the connection strings, the storage accounts and the platform Key Vault in
  `kvSetting__SecretUri`. The other settings are in the [Deployment](infra/core/base/storage.yaml), and win over the
  same setting in the secret. Restart the Deployment after a change to the secret.
- `storage-access-token-credentials` is the PFX file Storage signs platform access tokens with, Base64-encoded.

Storage signs in to Azure as its [ApplicationIdentity](infra/core/base/identity.yaml), which DIS creates on the first
deployment. The platform Key Vault, the storage accounts and PostgreSQL each have to grant that identity access, and
PostgreSQL and the storage accounts have to let DIS Core's network in.

Storage in DIS Core and in the platform cluster can use the same database. The one in the platform cluster then
migrates it and runs the cleanup jobs. Storage in DIS Core neither queues nor sends changes to Dialogporten
(`WolverineSettings__EnableSending`), which is how the platform cluster is set up in at22 too. In an environment where
the platform cluster sends them, Storage in DIS Core has to as well, or the changes made through it are left out.

## Getting Started

These instructions will get you a copy of the storage component up and running on your machine for development and testing purposes.

### Prerequisites

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Newest [Git](https://git-scm.com/downloads)
- A code editor - we like [Visual Studio Code](https://code.visualstudio.com/download)
  - Also install [recommended extensions](https://code.visualstudio.com/docs/editor/extension-marketplace#_workspace-recommended-extensions) (e.g. [C#](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csharp))
- Infrastructure
  - [Podman](https://podman.io/) or another container tool such as Docker Desktop
  - [PostgreSQL](https://www.postgresql.org/download/)
  - [pgAdmin](https://www.pgadmin.org/download/)
  - Automatically setup using `docker compose up -d`

### Manually setting up PostgreSQL

Ensure that both PostgreSQL and pgAdmin have been installed and start pgAdmin.
If you installed prerequisite infrastructure through `docker compose`, you can skip to the next section.

In pgAdmin

- Create database _storagedb_
- Create the following users with password: _Password_ (see privileges in parentheses)
  - platform_storage_admin (superuser, canlogin)
  - platform_storage (canlogin)
- Create schema _storage_ in storagedb with owner _platform_storage_admin_

A more detailed description of the database setup is available in [our developer handbook](https://docs.altinn.studio/en/community/contributing/handbook/postgres/)

### Setting up PostgreSQL with docker compose

Comment out the marked lines in Dockerfile and docker-compose.yml and run the services in docker-compose.

### Run tests

The tests start their own PostgreSQL and Azurite containers through [Testcontainers](https://dotnet.testcontainers.org/), so they only need a running Docker or Podman. Every test run starts from an empty database, and the containers are removed when the run ends. Azurite serves HTTPS, as Azure Storage does, with a certificate the tests create for the run and trust. They don't use the containers from `docker compose`.

With Podman, Testcontainers needs the Podman socket in `DOCKER_HOST`:

- Linux (rootless): run `systemctl --user enable --now podman.socket` and `export DOCKER_HOST=unix://$XDG_RUNTIME_DIR/podman/podman.sock`.
- macOS: Podman runs in a virtual machine. Run `podman machine start` and `export DOCKER_HOST=unix://$(podman machine inspect --format '{{.ConnectionInfo.PodmanSocket.Path}}')`.

If Testcontainers' cleanup container (Ryuk) can't run on your setup, `export TESTCONTAINERS_RYUK_DISABLED=true` and remove leftover containers yourself.

You can run the tests by executing the following command.

```bash
dotnet test Altinn.Platform.Storage.slnx
```

### Running the application in a docker container

- Start Altinn Storage docker container run the command

Using podman:

```cmd
podman compose up -d --build
```

Using docker:

```cmd
docker compose up -d --build
```

- To stop the container running Altinn Storage run the command

Using podman:

```cmd
podman compose stop
```

Using docker:

```cmd
docker compose stop
```

### Running the application with .NET

The Storage components can be run locally when developing/debugging. Follow the install steps above if this has not already been done.

- Navigate to _src/Storage_, and build and run the code from there, or run the solution using you selected code editor

  ```cmd
  cd src/Storage
  dotnet run
  ```

The storage solution is now available locally at http://localhost:5010/.
To access swagger use http://localhost:5010/swagger.
