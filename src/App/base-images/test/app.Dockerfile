# The v9 app template's Dockerfile on the base images, which the smoke test builds the template with.
FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS build
WORKDIR /App

COPY /App/App.csproj .
RUN dotnet restore App.csproj

COPY /App .

RUN dotnet publish App.csproj --configuration Release --output /app_output

FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final
EXPOSE 5005
WORKDIR /App
COPY --from=build /app_output .

ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
