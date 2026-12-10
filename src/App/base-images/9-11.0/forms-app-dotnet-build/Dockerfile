# The build stage of a forms app's image: Microsoft's .NET SDK image on the Ubuntu release of the last stage.
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d

# Builds on our infrastructure send no usage data to Microsoft.
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1

# This image's immutable tag, the tag apps name and when its source was committed. The names are in
# src/common/app-contract.
ARG BASE_IMAGE
ARG BASE_IMAGE_LINE
ARG BASE_IMAGE_REVISION
LABEL studio.altinn.forms-app.base-image=${BASE_IMAGE} \
      studio.altinn.forms-app.base-image.line=${BASE_IMAGE_LINE} \
      studio.altinn.forms-app.base-image.revision=${BASE_IMAGE_REVISION}
