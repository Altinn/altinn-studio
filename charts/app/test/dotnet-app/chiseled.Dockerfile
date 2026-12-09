# The stand-in on the image Microsoft publishes for .NET apps without a shell: Ubuntu Chiseled with ICU and tzdata.
# Its user is app, uid 1654, and the last stage can run nothing.
FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build
WORKDIR /App

COPY /App/App.csproj .
RUN dotnet restore App.csproj

COPY /App .

RUN dotnet publish App.csproj --configuration Release --output /app_output

FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra AS final
EXPOSE 5005
WORKDIR /App
COPY --from=build /app_output .
# The base image sets ASPNETCORE_HTTP_PORTS to 8080, and Kestrel warns at every start that the port in appsettings.json
# overrides it.
ENV ASPNETCORE_HTTP_PORTS=

ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
