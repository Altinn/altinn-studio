# The Dockerfile Studio builds a forms app with when the app has none, in the deploy build. It copies the repository,
# so that what the app's project uses outside App, such as other projects and build files, is there.
FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS build
WORKDIR /src

COPY . .

RUN dotnet publish App/App.csproj --configuration Release --output /app_output

FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final
EXPOSE 5005
WORKDIR /App
COPY --from=build /app_output .

ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
