FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine@sha256:92a0af16d2c12d44bcbac29e985153764654e7242a42f3627cb5e03aa0a71a73 AS build

WORKDIR /src

COPY common/dotnet/Altinn.Studio.Common ./common/dotnet/Altinn.Studio.Common
COPY common/app-contract/app-contract.props common/app-contract/app-contract.json ./common/app-contract/
COPY common/app-contract/runtime-versions ./common/app-contract/runtime-versions
COPY common/dotnet/Altinn.Studio.Common.Telemetry ./common/dotnet/Altinn.Studio.Common.Telemetry
COPY cli/.editorconfig cli/Directory.Build.props cli/Directory.Packages.props ./cli/
COPY cli/common/dotnet/Directory.Build.props ./cli/common/dotnet/
COPY cli/common/dotnet/Altinn.Studio.AppDist ./cli/common/dotnet/Altinn.Studio.AppDist
COPY Designer/backend ./Designer/backend

RUN dotnet tool install --version 11.0.1 --global dotnet-ef
ENV PATH="$PATH:/root/.dotnet/tools"

ENV StudioOidcLoginSettings__FetchClientIdAndSecretFromRootEnvFile=false
ENV StudioOidcLoginSettings__ClientId=dummyRequired
ENV StudioOidcLoginSettings__ClientSecret=dummyRequired

RUN dotnet restore Designer/backend/src/Designer/Designer.csproj && \
    dotnet build Designer/backend/src/Designer/Designer.csproj --no-restore /p:RunAnalyzers=false && \
    dotnet ef migrations script --project Designer/backend/src/Designer/Designer.csproj --no-build --idempotent -o /app/migrations.sql

FROM alpine:3.25.1@sha256:deacde40308b959536d03736c06b3d40e090189155a25fe244ec5c606cf9dc2e AS final
COPY --from=build /app/migrations.sql migrations.sql
RUN apk --no-cache add postgresql-client

ENTRYPOINT ["sh", "-c", "psql -h $PGHOST -p $PGPORT -U $PGUSER -d $PGDATABASE -f migrations.sql"]
