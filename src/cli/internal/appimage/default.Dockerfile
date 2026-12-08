# The Dockerfile Studio builds a forms app with when the app has none: the deploy build and studioctl use it.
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
