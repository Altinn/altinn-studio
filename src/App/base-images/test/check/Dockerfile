ARG BUILD_IMAGE
ARG RUNTIME_IMAGE

FROM ${BUILD_IMAGE} AS build
ARG TARGET_FRAMEWORK
WORKDIR /check
COPY Check.csproj .
RUN dotnet restore Check.csproj -p:TargetFramework=${TARGET_FRAMEWORK}
COPY Program.cs .
RUN dotnet publish Check.csproj --no-restore -p:TargetFramework=${TARGET_FRAMEWORK} --configuration Release --output /check_output

FROM ${RUNTIME_IMAGE}
WORKDIR /check
COPY --from=build /check_output .
ENTRYPOINT ["dotnet", "Check.dll"]
