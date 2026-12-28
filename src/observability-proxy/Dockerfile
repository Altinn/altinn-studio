# The same Ubuntu as the final image, so that the native AOT binary links against the C library it runs with.
FROM mcr.microsoft.com/dotnet/sdk:11.0.101-resolute@sha256:2a660309f71c98a08ed4f643fa97af262918c1ceb692121c05b08ad9b5e36e01 AS build

# Install native AOT build prerequisites
RUN apt-get update && apt-get install -y clang zlib1g-dev && rm -rf /var/lib/apt/lists/*

WORKDIR /src

COPY Directory.Build.props ./
COPY Directory.Packages.props ./
COPY .editorconfig ./
COPY global.json ./
COPY .csharpierignore ./
COPY .csharpierrc.yaml ./
COPY src/Altinn.Studio.Observability.Proxy/Altinn.Studio.Observability.Proxy.csproj src/Altinn.Studio.Observability.Proxy/
# Warnings fail builds and tests, not image builds. Publish raises warnings of its own, which must not block an image.
RUN dotnet restore src/Altinn.Studio.Observability.Proxy/Altinn.Studio.Observability.Proxy.csproj /p:TreatWarningsAsErrors=false

COPY src/Altinn.Studio.Observability.Proxy/ src/Altinn.Studio.Observability.Proxy/
RUN dotnet publish src/Altinn.Studio.Observability.Proxy/Altinn.Studio.Observability.Proxy.csproj \
    -c Release \
    -o /app/out \
    --no-restore \
    /p:CSharpier_Bypass=true \
    /p:TreatWarningsAsErrors=false

FROM mcr.microsoft.com/dotnet/runtime-deps:11.0.1-resolute-chiseled@sha256:35afbb04b2c3bef1648e794eec329de7124c1bc492fcfd3e600dbd704e5e8f90 AS final
WORKDIR /app

# 8080 serves traffic and 9090 only /metrics: ObservabilityProxy:Port and
# ObservabilityProxy:MetricsPort, on which the proxy listens itself.
EXPOSE 8080 9090

COPY --from=build /app/out .

USER $APP_UID
ENTRYPOINT ["./Altinn.Studio.Observability.Proxy"]
