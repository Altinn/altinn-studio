# Storage

Storage stores the instances of apps, with their data elements and instance events, and each app's metadata and texts.
Apps and other Altinn services read and write them through its API.

Storage runs in the [platform cluster](../../../docs/infrastructure/environments.md#platform-cluster) and is moving to
DIS Core. [altinn-storage](../../../docs/repositories.md#platform) still deploys Storage to the platform cluster, and
[deploy-dis-core-storage.yaml](../../../.github/workflows/deploy-dis-core-storage.yaml) deploys this copy to DIS Core.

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
