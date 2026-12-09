# The stand-in on the Dockerfile the v9 app previews have: Microsoft's Alpine image, and the user dotnet, which
# the image names rather than numbers.
FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build
WORKDIR /App

COPY /App/App.csproj .
RUN dotnet restore App.csproj

COPY /App .

RUN dotnet publish App.csproj --configuration Release --output /app_output

FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine AS final
EXPOSE 5005
WORKDIR /App
COPY --from=build /app_output .
# The app listens on the port in appsettings.json. The base image sets ASPNETCORE_HTTP_PORTS to 8080, and Kestrel
# warns at every start that it overrides it, so both variables are cleared.
ENV ASPNETCORE_URLS= ASPNETCORE_HTTP_PORTS=

# setup the user and group
# busybox doesn't include longopts, so the options are roughly
# -g --gid
# -u --uid
# -G --group
# -D --disable-password
# -s --shell
RUN addgroup -g 3000 dotnet && adduser -u 1000 -G dotnet -D -s /bin/false dotnet

# Add globalization timezone support
RUN apk add --no-cache icu-libs icu-data-full tzdata
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

USER dotnet
RUN mkdir /tmp/logtelemetry

ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
