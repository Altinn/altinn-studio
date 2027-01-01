# Related repositories

New code goes in this repository. The repositories below are owned by other teams, are legacy, or are still moving
into it, so read a repository's own README and recent history before you change it.

## Studio and apps

| Repository                                                                                    | What it is                                                                                                                                                                                                                                  |
| --------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| [altinn-studio-docs](https://github.com/Altinn/altinn-studio-docs)                            | The source of [docs.altinn.studio](https://docs.altinn.studio), for service owners, app developers and other Altinn products                                                                                                                |
| [altinn-studio-charts](https://github.com/Altinn/altinn-studio-charts)                        | Where the app chart was released up to 3.13.0. It now lives in [charts/app](../charts/app/README.md)                                                                                                                                        |
| [als/actions](https://altinn.studio/repos/als/actions)                                        | The Gitea Actions that service owners deploy apps with. They call [Designer's API](../src/Designer/backend/README.md#api-consumers)                                                                                                         |
| [altinn-studio-infra](https://dev.azure.com/brreg/altinn-studio-ops/_git/altinn-studio-infra) | Infrastructure for the Studio clusters, in Azure DevOps                                                                                                                                                                                     |
| [altinn-dashboards-grafana](https://github.com/Altinn/altinn-dashboards-grafana)              | Grafana dashboards, alerts and datasources as code, shared by Altinn's products. Studio's are in `products/studio/`, except its datasources, which the platform team reviews. The rest belongs to the platform team and other product teams |
| [altinn-cdn](https://github.com/Altinn/altinn-cdn)                                            | Files on the Altinn CDN, such as the [service owner registry](https://github.com/Altinn/altinn-cdn/blob/master/orgs/altinn-orgs.json)                                                                                                       |
| [app-lib-dotnet](https://github.com/Altinn/app-lib-dotnet)                                    | The app backend libraries for v8 apps                                                                                                                                                                                                       |
| [app-frontend-react](https://github.com/Altinn/app-frontend-react)                            | The app frontend for v8 apps                                                                                                                                                                                                                |
| [app-localtest](https://github.com/Altinn/app-localtest)                                      | The old home of [localtest](../src/Runtime/localtest/README.md)                                                                                                                                                                             |
| [fileanalyzers-lib-dotnet](https://github.com/Altinn/fileanalyzers-lib-dotnet)                | The old home of [fileanalyzers](../src/App/fileanalyzers/README.md)                                                                                                                                                                         |
| [codelists-lib-dotnet](https://github.com/Altinn/codelists-lib-dotnet)                        | The old home of [codelists](../src/App/codelists/README.md)                                                                                                                                                                                 |
| [digdir-agents](https://github.com/digdir/digdir-agents)                                      | `agentctl` and the base image that the [Agents](../agents/README.md) build on                                                                                                                                                               |

app-lib-dotnet, app-frontend-react, app-localtest, fileanalyzers-lib-dotnet and codelists-lib-dotnet are no longer
synced into this repository, and will be archived eventually. Changes for v9 apps go here, and a fix that both v8 and
v9 need is made in both places.

## Platform

[altinn-platform](https://github.com/Altinn/altinn-platform) belongs to the platform team, who run DIS Core, DIS Edge
and adminservices. It documents the DIS operators and their resources, and configures who may publish to those
clusters. [Environments](infrastructure/environments.md) describes how we use them.

The platform services that apps call each have their own repository:
[altinn-file-scan](https://github.com/Altinn/altinn-file-scan),
[altinn-auth](https://github.com/Altinn/altinn-auth) for authentication, authorization and access management,
[altinn-register](https://github.com/Altinn/altinn-register),
[altinn-profile](https://github.com/Altinn/altinn-profile),
[altinn-notifications](https://github.com/Altinn/altinn-notifications),
[altinn-correspondence](https://github.com/Altinn/altinn-correspondence)
and [altinn-events](https://github.com/Altinn/altinn-events).

[altinn-storage](https://github.com/Altinn/altinn-storage) is the old home of
[Storage](../src/platform/storage/README.md). Its workflows still deploy Storage to the platform cluster and publish
the `Altinn.Platform.Storage.Interface` package. A change here is only deployed to DIS Core.

[altinn-receipt](https://github.com/Altinn/altinn-receipt) is the old home of
[Receipt](../src/platform/receipt/README.md). Its workflows still build and deploy Receipt, so a change here reaches
no environment until the workflows move to this repository.

[altinn-decision-log](https://github.com/Altinn/altinn-decision-log) records architecture and design decisions
across Altinn's teams and products. Decisions for this repository are in [docs/adr/](adr/).
